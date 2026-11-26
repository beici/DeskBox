using System.Text;
using System.Text.Json;
using DeskBox.Features.Clipboard;
using DeskBox.Models;
using DeskBox.Platform;
using DeskBox.Services;
using Xunit;

namespace DeskBox.Tests;

public sealed class ClipboardCommitBoundaryRegressionTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task SensitiveMigration_WhenPrimaryIsLocked_PreservesBothMetadataGenerationsAndLegacySpill()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        string secret = new string('s', 2400) + "-legacy-private-spill";
        string oldSpill = await fixture.WritePayloadAsync("legacy.txt", secret);
        var original = SensitiveLegacyDocument(oldSpill);
        await WriteRawDocumentAsync(store.StorePath, original);
        string backupPath = ResilientJsonStore.GetBackupPath(store.StorePath);
        File.Copy(store.StorePath, backupPath);
        byte[] primaryBefore = await File.ReadAllBytesAsync(store.StorePath);
        byte[] backupBefore = await File.ReadAllBytesAsync(backupPath);

        using (LockForReading(store.StorePath))
        {
            ClipboardStoreDocument migrated = await store.LoadAsync();
            ClipboardHistoryItem item = Assert.Single(migrated.Items);
            Assert.NotEqual(oldSpill, item.TextPayloadFileName);
            Assert.Equal(secret, await store.ReadPayloadTextAsync(item.TextPayloadFileName));
            Assert.Equal(primaryBefore, await File.ReadAllBytesAsync(store.StorePath));
            Assert.Equal(backupBefore, await File.ReadAllBytesAsync(backupPath));
            Assert.Equal(secret, await File.ReadAllTextAsync(Path.Combine(store.PayloadDirectory, oldSpill)));
        }
    }

    [Fact]
    public async Task SensitiveMigration_WhenBackupRetirementFails_PreservesItsPayloadUntilRetrySucceeds()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        string secret = new string('s', 2400) + "-retained-backup-spill";
        string oldSpill = await fixture.WritePayloadAsync("legacy.txt", secret);
        await WriteRawDocumentAsync(store.StorePath, SensitiveLegacyDocument(oldSpill));
        string backupPath = ResilientJsonStore.GetBackupPath(store.StorePath);
        File.Copy(store.StorePath, backupPath);
        byte[] backupBefore = await File.ReadAllBytesAsync(backupPath);
        ClipboardStoreDocument migrated;

        using (LockForReading(backupPath))
        {
            migrated = await store.LoadAsync();
            Assert.DoesNotContain("legacy.txt", await File.ReadAllTextAsync(store.StorePath), StringComparison.Ordinal);
            Assert.Equal(backupBefore, await File.ReadAllBytesAsync(backupPath));
            Assert.True(File.Exists(Path.Combine(store.PayloadDirectory, oldSpill)));
            Assert.Null(await store.PrepareCommittedArtifactCleanupAsync(migrated));
        }

        await store.SaveAsync(migrated);
        Assert.False(File.Exists(backupPath));
        ClipboardStore.ArtifactReferences? committed = await store.PrepareCommittedArtifactCleanupAsync(migrated);
        Assert.NotNull(committed);
        store.CleanupCommittedArtifacts(committed!);
        Assert.False(File.Exists(Path.Combine(store.PayloadDirectory, oldSpill)));
        Assert.Equal(secret, await store.ReadPayloadTextAsync(Assert.Single(migrated.Items).TextPayloadFileName));
    }

    [Fact]
    public async Task LegacyImageMigration_WhenMetadataCommitFails_KeepsOriginalMediaAndMetadata()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        string oldHash = ClipboardContentHashing.ComputeImageContentHash(OnePixelPng);
        string oldLeaf = ClipboardContentHashing.MediaFileNameFromContentHash(oldHash);
        await fixture.WriteMediaAsync(oldLeaf);
        await WriteRawDocumentAsync(store.StorePath, ImageDocument(oldHash, oldLeaf));
        byte[] original = await File.ReadAllBytesAsync(store.StorePath);

        using (LockForReading(store.StorePath))
        {
            ClipboardStoreDocument migrated = await store.LoadAsync();
            ClipboardHistoryItem item = Assert.Single(migrated.Items);
            Assert.NotEqual(oldLeaf, item.ImageFileName);
            Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, oldLeaf)));
            Assert.True(File.Exists(Path.Combine(store.ThumbnailDirectory, oldLeaf)));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, item.ImageFileName!)));
        }
    }

    [Fact]
    public async Task LegacyImageMigration_AfterCommit_ReclaimsOldNamesAndPreservesUnknownCaptureFiles()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        string oldHash = ClipboardContentHashing.ComputeImageContentHash(OnePixelPng);
        string oldLeaf = ClipboardContentHashing.MediaFileNameFromContentHash(oldHash);
        await fixture.WriteMediaAsync(oldLeaf);
        await fixture.WriteMediaAsync("unindexed-capture.png");
        await WriteRawDocumentAsync(store.StorePath, ImageDocument(oldHash, oldLeaf));

        ClipboardStoreDocument migrated = await store.LoadAsync();
        ClipboardHistoryItem item = Assert.Single(migrated.Items);
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, oldLeaf)));
        Assert.False(File.Exists(Path.Combine(store.ThumbnailDirectory, oldLeaf)));
        Assert.True(File.Exists(Path.Combine(store.ImageDirectory, item.ImageFileName!)));
        Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "unindexed-capture.png")));
        Assert.True(File.Exists(Path.Combine(store.ThumbnailDirectory, "unindexed-capture.png")));
        Assert.Equal(
            await File.ReadAllBytesAsync(store.StorePath),
            await File.ReadAllBytesAsync(ResilientJsonStore.GetBackupPath(store.StorePath)));
    }

    [Fact]
    public async Task TextEdit_WhenSaveFails_KeepsCommittedSpillUntilSuccessfulFlush()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        var doc = new ClipboardStoreDocument
        {
            Items = [new ClipboardHistoryItem
            {
                Id = "edit", Kind = ClipboardItemKind.Text, ContentHash = "txt:h1:seed",
                TextContent = new string('a', 2400), Summary = "old text"
            }]
        };
        await store.SaveAsync(doc);
        string oldSpill = Assert.Single(doc.Items).TextPayloadFileName!;
        byte[] original = await File.ReadAllBytesAsync(store.StorePath);
        using var service = fixture.CreateService();
        await service.GetItemsAsync();
        ClipboardHistoryItem edited;

        using (LockForReading(store.StorePath))
        {
            edited = (await service.UpdateItemTextAsync("edit", new string('b', 2400)))!;
            Assert.NotNull(edited);
            await Assert.ThrowsAnyAsync<IOException>(() => service.FlushAsync());
            Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
            Assert.True(File.Exists(Path.Combine(store.PayloadDirectory, oldSpill)));
            Assert.True(File.Exists(Path.Combine(store.PayloadDirectory, edited.TextPayloadFileName!)));
        }

        await service.FlushAsync();
        Assert.False(File.Exists(Path.Combine(store.PayloadDirectory, oldSpill)));
        Assert.Equal(new string('b', 2400), await store.ReadPayloadTextAsync(edited.TextPayloadFileName));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task HistoryRemoval_WhenSaveFails_PreservesAllCommittedArtifactsUntilRetry(int operation)
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await fixture.WriteMediaAsync("item.png");
        string payload = await fixture.WritePayloadAsync("item.txt", "committed body");
        Directory.CreateDirectory(store.DroppedDirectory);
        string dropped = Path.Combine(store.DroppedDirectory, "item.bin");
        await File.WriteAllTextAsync(dropped, "committed dropped file");
        ClipboardStoreDocument doc = ImageDocument("img:h1:seed", "item.png");
        doc.Items[0].TextPayloadFileName = payload;
        doc.Items[0].FilePaths = [dropped];
        await store.SaveAsync(doc);
        byte[] original = await File.ReadAllBytesAsync(store.StorePath);
        using var service = fixture.CreateService();
        await service.GetItemsAsync();

        using (LockForReading(store.StorePath))
        {
            await Assert.ThrowsAnyAsync<IOException>(async () =>
            {
                switch (operation)
                {
                    case 0: await service.DeleteItemAsync("image"); break;
                    case 1: await service.DeleteItemsBatchAsync(["image"]); break;
                    case 2: await service.ClearUnpinnedAsync(); break;
                    default: await service.ClearAllAsync(); break;
                }
            });
            Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "item.png")));
            Assert.True(File.Exists(Path.Combine(store.ThumbnailDirectory, "item.png")));
            Assert.True(File.Exists(Path.Combine(store.PayloadDirectory, payload)));
            Assert.True(File.Exists(dropped));
        }

        await service.FlushAsync();
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, "item.png")));
        Assert.False(File.Exists(Path.Combine(store.ThumbnailDirectory, "item.png")));
        Assert.False(File.Exists(Path.Combine(store.PayloadDirectory, payload)));
        Assert.False(File.Exists(dropped));
        Assert.Empty((await store.LoadAsync()).Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiskRemoval_WhenSaveFails_PreservesCommittedPayloadUntilRetry(bool clearAll)
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await fixture.WriteMediaAsync("item.png");
        await store.SaveAsync(ImageDocument("img:h1:seed", "item.png"));
        byte[] original = await File.ReadAllBytesAsync(store.StorePath);

        using (LockForReading(store.StorePath))
        {
            await Assert.ThrowsAnyAsync<IOException>(async () =>
            {
                if (clearAll) await ClipboardStore.ClearDiskAllAsync(store.RootDirectory);
                else await ClipboardStore.ClearDiskUnpinnedAsync(store.RootDirectory);
            });
            Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "item.png")));
        }

        int removed = clearAll
            ? await ClipboardStore.ClearDiskAllAsync(store.RootDirectory)
            : await ClipboardStore.ClearDiskUnpinnedAsync(store.RootDirectory);
        Assert.Equal(1, removed);
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, "item.png")));
        Assert.False(File.Exists(Path.Combine(store.ThumbnailDirectory, "item.png")));
    }

    [Fact]
    public async Task RetentionPruning_WhenSaveFails_PreservesExpiredMediaUntilSuccessfulFlush()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await fixture.WriteMediaAsync("expired.png");
        ClipboardStoreDocument doc = ImageDocument("img:h1:seed", "expired.png");
        doc.Items[0].UpdatedAtUtcTicks = DateTime.UtcNow.AddDays(-10).Ticks;
        await store.SaveAsync(doc);
        var settings = new SettingsService(Path.Combine(store.RootDirectory, "settings.json"));
        settings.Settings.Clipboard.ClipboardRetentionDays = 1;
        using var service = new ClipboardHistoryService(store, settings);

        using (LockForReading(store.StorePath))
        {
            Assert.Empty(await service.GetItemsAsync());
            await Assert.ThrowsAnyAsync<IOException>(() => service.FlushAsync());
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "expired.png")));
            Assert.Single((await ReadRawDocumentAsync(store.StorePath)).Items);
        }

        await service.FlushAsync();
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, "expired.png")));
        Assert.Empty((await ReadRawDocumentAsync(store.StorePath)).Items);
    }

    [Fact]
    public async Task BackupAdvancement_WhenLocked_KeepsRecoverablePayloadAndAllowsLaterCleanup()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await fixture.WriteMediaAsync("old.png");
        await fixture.WriteMediaAsync("unreferenced.png");
        await store.SaveAsync(ImageDocument("img:h1:seed", "old.png"));
        var empty = new ClipboardStoreDocument();
        await store.SaveAsync(empty);
        string backupPath = ResilientJsonStore.GetBackupPath(store.StorePath);
        byte[] oldBackup = await File.ReadAllBytesAsync(backupPath);

        using (LockForReading(backupPath))
        {
            Assert.Null(await store.PrepareCommittedArtifactCleanupAsync(empty));
            Assert.Empty((await ReadRawDocumentAsync(store.StorePath)).Items);
            Assert.Equal(oldBackup, await File.ReadAllBytesAsync(backupPath));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "old.png")));
            Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "unreferenced.png")));
        }

        ClipboardStore.ArtifactReferences? committed = await store.PrepareCommittedArtifactCleanupAsync(empty);
        Assert.NotNull(committed);
        store.CleanupCommittedArtifacts(committed!);
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, "old.png")));
        Assert.False(File.Exists(Path.Combine(store.ImageDirectory, "unreferenced.png")));
        Assert.Empty((await ReadRawDocumentAsync(backupPath)).Items);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"version\":2,\"items\":[]}")]
    public async Task Cleanup_WithUnknownBackupGeneration_DefersWithoutReplacingIt(string backupJson)
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await fixture.WriteMediaAsync("old.png");
        var empty = new ClipboardStoreDocument();
        await store.SaveAsync(empty);
        string backupPath = ResilientJsonStore.GetBackupPath(store.StorePath);
        await File.WriteAllTextAsync(backupPath, backupJson);

        Assert.Null(await store.PrepareCommittedArtifactCleanupAsync(empty));
        Assert.Equal(backupJson, await File.ReadAllTextAsync(backupPath));
        Assert.True(File.Exists(Path.Combine(store.ImageDirectory, "old.png")));
    }

    [Fact]
    public async Task Cleanup_PreservesLeasedMediaTempBetweenFlushAndRename()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        using var service = fixture.CreateService();
        Directory.CreateDirectory(store.ImageDirectory);
        string leaf = "capture.png";
        string pending = Path.Combine(store.ImageDirectory, $"{leaf}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(pending, OnePixelPng);
        service.AcquireInFlightMediaLease(leaf);

        try
        {
            await service.ClearUnpinnedAsync();
            Assert.True(File.Exists(pending));
        }
        finally
        {
            service.ReleaseInFlightMediaLease(leaf);
        }

        await service.ClearUnpinnedAsync();
        Assert.False(File.Exists(pending));
    }

    [Fact]
    public async Task ConcurrentDroppedStaging_DefersCleanupUntilBothBatchesExitEvenWhenTheyFail()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        using var service = fixture.CreateService();
        string source = Path.Combine(store.RootDirectory, "source.txt");
        await File.WriteAllTextAsync(source, "dropped body");
        using var first = new PausedDroppedFiles(new(source, "first.txt", ForceManagedCopy: true));
        using var second = new PausedDroppedFiles(new(source, "second.txt", ForceManagedCopy: true));
        Task<int> firstImport = service.ImportDroppedFilesAsync(first);
        Task<int> secondImport = service.ImportDroppedFilesAsync(second);

        try
        {
            await Task.WhenAll(first.Staged.Task, second.Staged.Task).WaitAsync(TimeSpan.FromSeconds(10));
            string[] stagedFiles = Directory.GetFiles(store.DroppedDirectory, "*.txt", SearchOption.AllDirectories);
            Assert.Equal(2, stagedFiles.Length);
            await service.ClearUnpinnedAsync();
            Assert.All(stagedFiles, path => Assert.True(File.Exists(path)));

            first.Resume.Set();
            await Assert.ThrowsAsync<IOException>(() => firstImport);
            await service.ClearUnpinnedAsync();
            Assert.All(stagedFiles, path => Assert.True(File.Exists(path)));

            second.Resume.Set();
            await Assert.ThrowsAsync<IOException>(() => secondImport);
            await service.FlushAsync();
            Assert.All(stagedFiles, path => Assert.False(File.Exists(path)));
        }
        finally
        {
            first.Resume.Set();
            second.Resume.Set();
            try { await Task.WhenAll(firstImport, secondImport); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task PrivateMetadataWriter_WhenSerializationFails_LeavesPrimaryAndBackupUntouched()
    {
        using var fixture = new StoreFixture();
        ClipboardStore store = fixture.Store;
        await store.SaveAsync(new ClipboardStoreDocument());
        string backupPath = ResilientJsonStore.GetBackupPath(store.StorePath);
        File.Copy(store.StorePath, backupPath);
        byte[] primary = await File.ReadAllBytesAsync(store.StorePath);
        byte[] backup = await File.ReadAllBytesAsync(backupPath);

        await Assert.ThrowsAsync<IOException>(() => ClipboardStorageFileOps.WriteMetadataAtomicallyAsync(
            store.StorePath, async stream =>
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes("partial metadata"));
                throw new IOException("injected serialization failure");
            }));

        Assert.Equal(primary, await File.ReadAllBytesAsync(store.StorePath));
        Assert.Equal(backup, await File.ReadAllBytesAsync(backupPath));
        Assert.Empty(Directory.EnumerateFiles(store.RootDirectory, "*.tmp"));
    }

    private static ClipboardStoreDocument SensitiveLegacyDocument(string payload) => new()
    {
        Items = [new ClipboardHistoryItem
        {
            Id = "sensitive", Kind = ClipboardItemKind.Text, ContentHash = "txt:h1:seed",
            TextPayloadFileName = payload, Summary = "private", IsSensitive = true
        }]
    };

    private static ClipboardStoreDocument ImageDocument(string hash, string leaf) => new()
    {
        Items = [new ClipboardHistoryItem
        {
            Id = "image", Kind = ClipboardItemKind.Image, ContentHash = hash,
            ImageFileName = leaf, ThumbnailFileName = leaf, Summary = "1 × 1"
        }]
    };

    private static FileStream LockForReading(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static async Task WriteRawDocumentAsync(string path, ClipboardStoreDocument document)
    {
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(
            document, ClipboardJsonContext.Default.ClipboardStoreDocument));
    }

    private static async Task<ClipboardStoreDocument> ReadRawDocumentAsync(string path) =>
        JsonSerializer.Deserialize(await File.ReadAllTextAsync(path), ClipboardJsonContext.Default.ClipboardStoreDocument)!;

    private sealed class PausedDroppedFiles(DroppedFilePath item) : IReadOnlyList<DroppedFilePath>, IDisposable
    {
        internal TaskCompletionSource Staged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEventSlim Resume { get; } = new();
        public int Count => 1;
        public DroppedFilePath this[int index] => index == 0 ? item : throw new IndexOutOfRangeException();

        public IEnumerator<DroppedFilePath> GetEnumerator()
        {
            yield return item;
            Staged.TrySetResult();
            if (!Resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Staging was not resumed.");
            throw new IOException("injected failure after durable staging");
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public void Dispose() => Resume.Dispose();
    }

    private sealed class StoreFixture : IDisposable
    {
        internal ClipboardStore Store { get; } = new(Path.Combine(
            Path.GetTempPath(), "DeskBox.Tests", "ClipboardCommitBoundary", Guid.NewGuid().ToString("N")));

        internal ClipboardHistoryService CreateService() => new(
            Store, new SettingsService(Path.Combine(Store.RootDirectory, "settings.json")));

        internal async Task<string> WritePayloadAsync(string leaf, string content)
        {
            Directory.CreateDirectory(Store.PayloadDirectory);
            await File.WriteAllTextAsync(Path.Combine(Store.PayloadDirectory, leaf), content);
            return leaf;
        }

        internal async Task WriteMediaAsync(string leaf)
        {
            Directory.CreateDirectory(Store.ImageDirectory);
            Directory.CreateDirectory(Store.ThumbnailDirectory);
            await File.WriteAllBytesAsync(Path.Combine(Store.ImageDirectory, leaf), OnePixelPng);
            await File.WriteAllBytesAsync(Path.Combine(Store.ThumbnailDirectory, leaf), OnePixelPng);
        }

        public void Dispose()
        {
            if (Directory.Exists(Store.RootDirectory)) Directory.Delete(Store.RootDirectory, recursive: true);
        }
    }
}
