using System.Text.Json;
using DeskBox.Models;
using DeskBox.Services;
using DeskBox.ViewModels;

namespace DeskBox.Tests;

[Collection(nameof(TodoAttachmentCommitBoundaryCollection))]
public sealed class TodoAttachmentCommitBoundaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DeskBox.Tests", Guid.NewGuid().ToString("N"));
    private readonly TodoWidgetStore _store;
    private readonly List<string> _recycled = [];

    public TodoAttachmentCommitBoundaryTests()
    {
        _store = new TodoWidgetStore(Path.Combine(_root, "widgets"), "todo-commit");
    }

    [Fact]
    public async Task DeleteAttachment_FailedSaveKeepsDurableFileUntilSuccessfulRetry()
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        (TodoItemViewModel item, TodoAttachmentViewModel attachment) = await AddManagedItemAsync(viewModel);
        string originalJson = await File.ReadAllTextAsync(_store.StorePath);

        using (var locked = LockPrimaryForFailedWrites())
        {
            Assert.False(await viewModel.DeleteAttachmentAsync(item.Id, attachment.Id, RecycleAsync));
            Assert.Empty(item.Attachments);
            Assert.True(File.Exists(attachment.FilePath));
            Assert.Empty(_recycled);
            Assert.Equal(originalJson, await File.ReadAllTextAsync(_store.StorePath));
            Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        }

        Assert.True(await viewModel.SaveAsync());
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(attachment.FilePath));
        Assert.Empty(Assert.Single((await _store.LoadAsync()).Items).Attachments);
    }

    [Theory]
    [InlineData("one")]
    [InlineData("selected")]
    [InlineData("completed")]
    [InlineData("all")]
    [InlineData("external")]
    [InlineData("external-completed")]
    public async Task FailedDelete_ThenDismissUndoStillProtectsTheDiskIndex(string operation)
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        (TodoItemViewModel item, TodoAttachmentViewModel attachment) = await AddManagedItemAsync(viewModel);
        if (operation.Contains("completed", StringComparison.Ordinal))
        {
            item.IsCompleted = true;
            Assert.True(await viewModel.SaveAsync());
        }

        using (var locked = LockPrimaryForFailedWrites())
        {
            switch (operation)
            {
                case "one": Assert.True(await viewModel.DeleteItemAsync(item.Id)); break;
                case "selected": Assert.Equal(1, await viewModel.DeleteItemsAsync([item.Id])); break;
                case "completed": Assert.Equal(1, await viewModel.ClearCompletedAsync()); break;
                case "all": Assert.Equal(1, await viewModel.ClearAllAsync()); break;
                case "external": Assert.True(await viewModel.RemoveExternalItemAsync(item.Id)); break;
                case "external-completed": Assert.Equal(1, await viewModel.ClearCompletedExternalAsync(null)); break;
            }

            await viewModel.DismissUndoAsync();
            Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
            Assert.True(File.Exists(attachment.FilePath));
            Assert.Empty(_recycled);
        }

        Assert.True(await viewModel.SaveAsync());
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(attachment.FilePath));
        Assert.True(Assert.Single((await _store.LoadAsync()).Items).IsDeleted);
    }

    [Fact]
    public async Task SuccessfulDelete_ProtectsUndoUntilDismissedThenRecycles()
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        (TodoItemViewModel item, TodoAttachmentViewModel attachment) = await AddManagedItemAsync(viewModel);

        Assert.True(await viewModel.DeleteItemAsync(item.Id));
        Assert.True(File.Exists(attachment.FilePath));
        Assert.Empty(_recycled);
        await viewModel.DismissUndoAsync();
        Assert.False(File.Exists(attachment.FilePath));
        Assert.Equal(Path.GetFullPath(attachment.FilePath), Assert.Single(_recycled));
    }

    [Fact]
    public async Task SharedManagedAttachment_IsRecycledOnlyAfterTheFinalReferenceCommits()
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        (TodoItemViewModel owner, TodoAttachmentViewModel attachment) = await AddManagedItemAsync(viewModel);
        TodoItemViewModel sharedOwner = (await viewModel.AddItemAsync("shared owner"))!;
        TodoAttachment shared = attachment.Attachment.Clone();
        shared.Id = Guid.NewGuid().ToString("N");
        sharedOwner.Item.Attachments.Add(shared);
        sharedOwner.Attachments.Add(new TodoAttachmentViewModel(shared));
        Assert.True(await viewModel.SaveAsync());

        Assert.True(await viewModel.DeleteAttachmentAsync(owner.Id, attachment.Id, RecycleAsync));
        Assert.True(File.Exists(shared.FilePath));
        Assert.Empty(_recycled);
        Assert.True(await viewModel.DeleteAttachmentAsync(sharedOwner.Id, shared.Id, RecycleAsync));
        Assert.False(File.Exists(shared.FilePath));
        Assert.Single(_recycled);
    }

    [Fact]
    public async Task Sweep_ProtectsReferencesCommittedByAnotherWriterOutsideTheViewModel()
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        string managed = await WriteManagedFileAsync("external-owner");
        var externalStore = new TodoWidgetStore(Path.Combine(_root, "widgets"), "todo-commit");
        await externalStore.SaveAsync(new TodoWidgetData
        {
            Items = [new TodoItem { Id = "external-owner", Text = "external", Attachments = [ManagedAttachment(managed)] }]
        });

        Assert.Empty(viewModel.Items);
        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task Sweep_PreservesLegacyTombstoneReferencesUntilAWriteStripsThem()
    {
        string managed = await WriteManagedFileAsync("legacy-deleted-owner");
        var legacyData = new TodoWidgetData
        {
            Items =
            [
                new TodoItem
                {
                    Id = "legacy-deleted-owner", Text = "legacy deleted task", IsDeleted = true,
                    Attachments = [ManagedAttachment(managed)]
                }
            ]
        };
        await File.WriteAllTextAsync(_store.StorePath, JsonSerializer.Serialize(legacyData, TodoJsonContext.Default.StoreData));
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();

        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(await viewModel.SaveAsync());
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(managed));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("corrupt")]
    [InlineData("older-valid")]
    public async Task Initialize_AfterIndexRecoveryKeepsPrimaryOnlyAttachmentUntilACompleteSave(string backupKind)
    {
        string managed = await PrepareIndexRecoveryAsync(backupKind);

        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        Assert.Empty(viewModel.Items);
        Assert.Equal(
            backupKind == "older-valid" ? ResilientJsonLoadSource.Backup : ResilientJsonLoadSource.DefaultAfterFailure,
            _store.LastLoadSource);
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);

        // Repeated loads and a second instance must inherit the recovery
        // verdict even though quarantine/restoration changed the primary.
        await _store.LoadAsync();
        var reopenedStore = new TodoWidgetStore(Path.Combine(_root, "widgets"), "todo-commit");
        using TodoWidgetViewModel reopened = CreateViewModel(store: reopenedStore);
        await reopened.InitializeAsync();
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
        if (File.Exists(_store.StorePath))
        {
            using var locked = LockPrimaryForFailedWrites();
            Assert.False(await reopened.SaveAsync());
            Assert.Equal(0, await reopened.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
            Assert.True(File.Exists(managed));
        }

        // Idle cache reclamation may release the payload, but must retain
        // the path's deny verdict. A restored primary now parses normally.
        TodoWidgetStore.ClearSnapshotCache();
        await reopenedStore.LoadAsync();
        Assert.Equal(0, await reopened.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);

        Assert.True(await reopened.SaveAsync());
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(managed));
        Assert.Equal(Path.GetFullPath(managed), Assert.Single(_recycled));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("corrupt")]
    [InlineData("older-valid")]
    public async Task Initialize_CopiedRecoveryStateKeepsCleanupDeniedUnderAFreshStoreKey(string backupKind)
    {
        string originalManaged = await PrepareIndexRecoveryAsync(backupKind);
        using (TodoWidgetViewModel original = CreateViewModel())
        {
            await original.InitializeAsync();
            Assert.True(File.Exists(originalManaged));
            Assert.True(File.Exists(_store.RecoveryMarkerPath));
            Assert.Empty(_recycled);
        }

        // Copy only durable state to a path that has never had a store or
        // cache entry. This models a fresh process without cache reflection
        // or starting another process. The old primary's unique attachment
        // remains present beside the recovered, incomplete index.
        var freshStore = new TodoWidgetStore(Path.Combine(_root, "widgets"), "fresh-recovery");
        CopyDurableRecoveryState(_store, freshStore);
        string freshManaged = await WriteManagedFileAsync("newest-primary-owner", freshStore);
        using TodoWidgetViewModel reopened = CreateViewModel(store: freshStore);
        await reopened.InitializeAsync();

        Assert.Equal(
            backupKind == "older-valid" ? ResilientJsonLoadSource.Primary : ResilientJsonLoadSource.DefaultMissing,
            freshStore.LastLoadSource);
        Assert.Equal(0, await reopened.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(freshManaged));
        Assert.True(File.Exists(freshStore.RecoveryMarkerPath));
        Assert.Empty(_recycled);

        Assert.True(await reopened.SaveAsync());
        Assert.False(File.Exists(freshStore.RecoveryMarkerPath));
        Assert.Equal(1, await reopened.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(freshManaged));
        Assert.True(File.Exists(originalManaged));
        Assert.Equal(Path.GetFullPath(freshManaged), Assert.Single(_recycled));
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("backup")]
    [InlineData("restore")]
    public async Task RecoveryMarkerWriteFailure_PreservesEveryIndexBeforeRecovery(string recoveryStage)
    {
        (string? primary, string backup) = await PrepareRecoveryStageAsync(recoveryStage);
        string managed = await WriteManagedFileAsync("unrecovered-owner");
        Directory.CreateDirectory(_store.RecoveryMarkerPath);
        using TodoWidgetViewModel viewModel = CreateViewModel();

        Exception? failure = await Record.ExceptionAsync(viewModel.InitializeAsync);
        Assert.True(failure is IOException or UnauthorizedAccessException);
        await AssertRecoveryFilesUnchangedAsync(primary, backup);
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("backup")]
    [InlineData("restore")]
    public async Task RecoveryCallbackFailure_EscapesTolerantCatchesWithoutChangingEvidence(string recoveryStage)
    {
        (string? primary, string backup) = await PrepareRecoveryStageAsync(recoveryStage);
        var expected = new InvalidOperationException("Recovery authorization failed.");
        int callbackCount = 0;
        InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ResilientJsonStore.LoadWithResultAsync(
                _store.StorePath,
                json => JsonSerializer.Deserialize(json, TodoJsonContext.Default.StoreData)
                    ?? throw new JsonException("Missing Todo document."),
                static () => new TodoWidgetData(),
                nameof(TodoAttachmentCommitBoundaryTests),
                beforeRecoveryAsync: () =>
                {
                    callbackCount++;
                    return Task.FromException(expected);
                }));

        Assert.Same(expected, actual);
        Assert.Equal(1, callbackCount);
        await AssertRecoveryFilesUnchangedAsync(primary, backup);
    }

    [Fact]
    public async Task CompleteSave_WhenMarkerCannotBeDeletedKeepsCleanupDeniedUntilAnotherSave()
    {
        string managed = await PrepareIndexRecoveryAsync("older-valid");
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        Assert.True(File.Exists(_store.RecoveryMarkerPath));

        using (var lockedMarker = new FileStream(
            _store.RecoveryMarkerPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Saving acknowledges the durable data write; it does not imply
            // that the independent destructive-cleanup gate was authorized.
            TodoItemViewModel added = (await viewModel.AddItemAsync("saved while marker is locked"))!;
            Assert.True(await viewModel.SaveAsync());
            TodoWidgetData durable = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(_store.StorePath), TodoJsonContext.Default.StoreData)!;
            Assert.Equal(added.Id, Assert.Single(durable.Items).Id);
            Assert.True(File.Exists(_store.RecoveryMarkerPath));
            Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
            Assert.True(File.Exists(managed));
            Assert.Empty(_recycled);
        }

        Assert.True(await viewModel.SaveAsync());
        Assert.False(File.Exists(_store.RecoveryMarkerPath));
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.False(File.Exists(managed));
        Assert.Equal(Path.GetFullPath(managed), Assert.Single(_recycled));
    }

    [Fact]
    public async Task CachedPrimary_WhenMarkerPathIsADirectoryNeverAuthorizesCleanup()
    {
        await _store.SaveAsync(new TodoWidgetData());
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        string managed = await WriteManagedFileAsync("orphan-with-marker");
        Directory.CreateDirectory(_store.RecoveryMarkerPath);

        await _store.LoadReadOnlySnapshotAsync();
        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);

        // Removing a marker externally cannot override the cached denial.
        Directory.Delete(_store.RecoveryMarkerPath);
        await _store.LoadReadOnlySnapshotAsync();
        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(await viewModel.SaveAsync());
        Assert.Equal(1, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("backup")]
    public async Task Sweep_DirectoryAtAnIndexPathIsNeverAcceptedAsAMissingStore(string indexKind)
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        string managed = await WriteManagedFileAsync("directory-index-owner");
        Directory.CreateDirectory(indexKind == "primary"
            ? _store.StorePath
            : ResilientJsonStore.GetBackupPath(_store.StorePath));

        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
    }

    [Theory]
    [InlineData("{\"version\":4,\"items\":[")]
    [InlineData("null")]
    [InlineData("{\"version\":999,\"items\":[]}")]
    public async Task Sweep_UnreadableOrFuturePrimaryNeverAuthorizesDeletion(string json)
    {
        await _store.SaveAsync(new TodoWidgetData());
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        string managed = await WriteManagedFileAsync("unreadable-owner");
        await File.WriteAllTextAsync(_store.StorePath, json);

        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(managed));
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task Sweep_HoldsTheSharedWriterGateThroughTheLastRecycle()
    {
        await _store.SaveAsync(new TodoWidgetData());
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> DelayedRecycleAsync(string path)
        {
            entered.TrySetResult(true);
            await release.Task;
            return await RecycleAsync(path);
        }

        using TodoWidgetViewModel viewModel = CreateViewModel(DelayedRecycleAsync);
        await viewModel.InitializeAsync();
        await WriteManagedFileAsync("orphan");
        Task<int> sweep = viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var externalStore = new TodoWidgetStore(Path.Combine(_root, "widgets"), "todo-commit");
        Task save = externalStore.SaveAsync(new TodoWidgetData
        {
            Items = [new TodoItem { Id = "next", Text = "next committed version" }]
        });
        try
        {
            Assert.False(save.IsCompleted);
        }
        finally
        {
            release.TrySetResult(true);
        }

        Assert.Equal(1, await sweep);
        await save;
        Assert.Equal("next", Assert.Single((await _store.LoadAsync()).Items).Id);
    }

    [Fact]
    public async Task QueuedSave_OwnsItsAttachmentSnapshotWhileTheVisibleDraftChanges()
    {
        using TodoWidgetViewModel viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        (TodoItemViewModel item, TodoAttachmentViewModel attachment) = await AddManagedItemAsync(viewModel);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> blocker = _store.WithCommittedSnapshotAsync(async _ =>
        {
            entered.TrySetResult(true);
            await release.Task;
            return true;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<bool> save = viewModel.SaveAsync();
        try
        {
            item.Item.Attachments.Clear();
            item.Attachments.Clear();
        }
        finally
        {
            release.TrySetResult(true);
        }

        await blocker;
        Assert.True(await save);
        TodoItem persisted = Assert.Single((await _store.LoadAsync()).Items);
        Assert.Equal(attachment.FilePath, Assert.Single(persisted.Attachments).FilePath);
        Assert.Equal(0, await viewModel.ReclaimUnreferencedAttachmentsAsync(startupSweep: true));
        Assert.True(File.Exists(attachment.FilePath));
    }

    private TodoWidgetViewModel CreateViewModel(
        Func<string, Task<bool>>? recycle = null,
        TodoWidgetStore? store = null) =>
        new(store ?? _store, TestServices.CreateLocalizationService(),
            new WidgetConfig { Id = "todo-commit", WidgetKind = WidgetKind.Todo },
            recycleAttachmentFileAsync: recycle ?? RecycleAsync);

    private async Task<(TodoItemViewModel Item, TodoAttachmentViewModel Attachment)> AddManagedItemAsync(
        TodoWidgetViewModel viewModel)
    {
        TodoItemViewModel item = (await viewModel.AddItemAsync("task with managed attachment"))!;
        string source = Path.Combine(_root, $"source-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(source, "attachment payload");
        TodoAttachmentViewModel attachment = (await viewModel.AddAttachmentPathAsync(
            item.Id, source, copyToManagedStorageOverride: true))!;
        return (item, attachment);
    }

    private FileStream LockPrimaryForFailedWrites() =>
        new(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read);

    private async Task<string> PrepareIndexRecoveryAsync(string backupKind)
    {
        string managed = await WriteManagedFileAsync("newest-primary-owner");
        if (backupKind != "none")
        {
            // This older version does not know the newest primary's unique
            // attachment. Restoring it cannot authorize deleting that file.
            await _store.SaveAsync(new TodoWidgetData());
        }
        await _store.SaveAsync(new TodoWidgetData
        {
            Items =
            [
                new TodoItem
                {
                    Id = "newest-primary-owner", Text = "newer committed task",
                    Attachments = [ManagedAttachment(managed)]
                }
            ]
        });
        string backupPath = ResilientJsonStore.GetBackupPath(_store.StorePath);
        if (backupKind == "none")
        {
            Assert.False(File.Exists(backupPath));
        }
        else if (backupKind == "corrupt")
        {
            await File.WriteAllTextAsync(backupPath, "{ broken backup");
        }
        await File.WriteAllTextAsync(_store.StorePath, "{ broken newest primary");
        return managed;
    }

    private async Task<(string? Primary, string Backup)> PrepareRecoveryStageAsync(string recoveryStage)
    {
        string? primary = recoveryStage == "primary" ? "{ broken primary" : null;
        string backup = recoveryStage == "backup"
            ? "{ broken backup"
            : JsonSerializer.Serialize(new TodoWidgetData(), TodoJsonContext.Default.StoreData);
        if (primary is not null)
        {
            await File.WriteAllTextAsync(_store.StorePath, primary);
        }
        await File.WriteAllTextAsync(ResilientJsonStore.GetBackupPath(_store.StorePath), backup);
        return (primary, backup);
    }

    private async Task AssertRecoveryFilesUnchangedAsync(string? primary, string backup)
    {
        Assert.Equal(primary is not null, File.Exists(_store.StorePath));
        if (primary is not null)
        {
            Assert.Equal(primary, await File.ReadAllTextAsync(_store.StorePath));
        }
        Assert.Equal(backup, await File.ReadAllTextAsync(ResilientJsonStore.GetBackupPath(_store.StorePath)));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(_store.StorePath)!, "*.corrupt-*"));
    }

    private static void CopyDurableRecoveryState(TodoWidgetStore source, TodoWidgetStore target)
    {
        foreach ((string sourcePath, string targetPath) in new[]
        {
            (source.StorePath, target.StorePath),
            (ResilientJsonStore.GetBackupPath(source.StorePath), ResilientJsonStore.GetBackupPath(target.StorePath)),
            (source.RecoveryMarkerPath, target.RecoveryMarkerPath)
        })
        {
            if (File.Exists(sourcePath)) File.Copy(sourcePath, targetPath);
        }
    }

    private async Task<string> WriteManagedFileAsync(string ownerId, TodoWidgetStore? store = null)
    {
        string folder = Directory.CreateDirectory(Path.Combine((store ?? _store).AttachmentDirectory, ownerId)).FullName;
        string path = Path.Combine(folder, "payload.txt");
        await File.WriteAllTextAsync(path, "managed payload");
        return path;
    }

    private static TodoAttachment ManagedAttachment(string filePath) =>
        new() { FilePath = filePath, DisplayName = Path.GetFileName(filePath), StorageMode = TodoAttachment.ManagedStorageMode };

    private Task<bool> RecycleAsync(string path)
    {
        _recycled.Add(Path.GetFullPath(path));
        File.Delete(path);
        return Task.FromResult(true);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

// Cache-clear coverage changes process-wide state. Run this collection apart
// from snapshot-identity assertions in the other Todo cache regression suite.
[CollectionDefinition(nameof(TodoAttachmentCommitBoundaryCollection), DisableParallelization = true)]
public sealed class TodoAttachmentCommitBoundaryCollection
{
}
