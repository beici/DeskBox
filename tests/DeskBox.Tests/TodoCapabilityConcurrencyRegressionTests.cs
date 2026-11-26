using DeskBox.Models;
using DeskBox.Services;
using DeskBox.Services.CustomWidgetCapabilities;

namespace DeskBox.Tests;

public sealed class TodoCapabilityConcurrencyRegressionTests : IDisposable
{
    private const string WidgetId = "capability-concurrency";
    private const string TargetId = "target";
    private const string ReminderId = "reminder-survivor";
    private static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset ReminderMark = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), $"deskbox-todo-capability-{Guid.NewGuid():N}");
    private readonly string _root;
    private readonly string? _previousTestRoot;
    private readonly List<string> _refreshed = [];
    private readonly TodoWidgetStore _store;

    public TodoCapabilityConcurrencyRegressionTests()
    {
        _root = Path.Combine(_tempRoot, "data", "widgets");
        Directory.CreateDirectory(_root);
        _previousTestRoot = DeskBoxDataPathService.TestRootOverride;
        DeskBoxDataPathService.TestRootOverride = _tempRoot;
        DeviceIdentity.DataRootOverride = _tempRoot;
        _store = new TodoWidgetStore(_root, WidgetId);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("toggle")]
    [InlineData("remove")]
    [InlineData("priority")]
    [InlineData("update")]
    [InlineData("clear")]
    [InlineData("rollover")]
    public async Task HeadlessMutation_AndQueuedReminder_PreserveBothCommittedChanges(string action)
    {
        await SeedAsync(action);

        Assert.Equal(1, await RunWithQueuedReminderAsync(action));

        TodoWidgetData committed = await _store.LoadAsync();
        TodoItem reminder = committed.Items.Single(item => item.Id == ReminderId);
        Assert.Equal(ReminderMark, reminder.ReminderLastNotifiedAt);
        Assert.Equal(reminder.DueDate, reminder.ReminderDismissedForDueDate);
        Assert.Equal(ReminderMark.AddMinutes(5), reminder.SnoozedUntil);
        Assert.Equal(WidgetId, Assert.Single(_refreshed));
        AssertActionCommitted(action, committed);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("clear")]
    [InlineData("rollover")]
    [InlineData("remove")]
    public async Task FailedCommit_DoesNotRefreshOrPublishTheDraft_AndReleasesMutationLock(string action)
    {
        await SeedAsync(action);
        string bucket = Directory.CreateDirectory(Path.Combine(_store.AttachmentDirectory, TargetId)).FullName;
        string managedPath = Path.Combine(bucket, "keep-on-failure.txt");
        await File.WriteAllTextAsync(managedPath, "not reclaimable before the index commits");
        await _store.MutateAsync(data =>
        {
            data.Items.Single(item => item.Id == TargetId).Attachments = [ManagedAttachment(managedPath)];
            return true;
        });
        byte[] original = await File.ReadAllBytesAsync(_store.StorePath);

        using (new FileStream(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(0, await RunActionAsync(action));
            Assert.Empty(_refreshed);
            Assert.Equal(original, await File.ReadAllBytesAsync(_store.StorePath));
            Assert.True(File.Exists(managedPath));
        }

        Assert.Equal(1, await RunActionAsync(action));
        Assert.Equal(WidgetId, Assert.Single(_refreshed));
        AssertActionCommitted(action, await _store.LoadAsync());
    }

    [Theory]
    [InlineData("toggle")]
    [InlineData("remove")]
    [InlineData("priority")]
    [InlineData("update")]
    [InlineData("clear")]
    [InlineData("rollover")]
    public async Task NoMatchingTarget_DoesNotWriteOrRefresh(string action)
    {
        await _store.SaveAsync(new TodoWidgetData
        {
            Items = [new TodoItem { Id = ReminderId, Text = "future pending task", DueDate = LocalDueDate(5), HasDueTime = false }]
        });
        byte[] original = await File.ReadAllBytesAsync(_store.StorePath);

        Assert.Equal(0, await RunActionAsync(action));

        Assert.Equal(original, await File.ReadAllBytesAsync(_store.StorePath));
        Assert.Empty(_refreshed);
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("clear")]
    public async Task AttachmentSweep_PreservesReferencesCommittedByTheQueuedWriter(string action)
    {
        await SeedAsync(action);
        string bucket = Directory.CreateDirectory(Path.Combine(_store.AttachmentDirectory, TargetId)).FullName;
        string managedPath = Path.Combine(bucket, "shared.txt");
        await File.WriteAllTextAsync(managedPath, "still owned by another committed task");
        File.SetLastWriteTimeUtc(managedPath, DateTime.UtcNow.AddHours(-1));
        await _store.MutateAsync(data =>
        {
            data.Items.Single(item => item.Id == TargetId).Attachments = [ManagedAttachment(managedPath)];
            return true;
        });

        Assert.Equal(1, await RunWithQueuedReminderAsync(action, data =>
        {
            data.Items.Single(item => item.Id == ReminderId).Attachments = [ManagedAttachment(managedPath)];
        }));

        TodoWidgetData committed = await _store.LoadAsync();
        Assert.True(committed.Items.Single(item => item.Id == TargetId).IsDeleted);
        TodoAttachment owner = Assert.Single(committed.Items.Single(item => item.Id == ReminderId).Attachments);
        Assert.Equal(managedPath, owner.FilePath);
        Assert.True(File.Exists(managedPath));
        Assert.Equal("still owned by another committed task", await File.ReadAllTextAsync(managedPath));
    }

    [Fact]
    public async Task ToggleRecurringTask_PreservesGeneratedOccurrenceAndUndoTombstoneSemantics()
    {
        await SeedAsync("toggle");
        await _store.MutateAsync(data =>
        {
            TodoItem target = data.Items.Single(item => item.Id == TargetId);
            target.Recurrence = new TodoRecurrence { Mode = TodoRecurrenceMode.Daily };
            target.Notes = "recurring notes";
            return true;
        });

        Assert.Equal(1, await RunActionAsync("toggle"));
        TodoWidgetData completed = await _store.LoadAsync();
        TodoItem source = completed.Items.Single(item => item.Id == TargetId);
        Assert.True(source.IsCompleted);
        Assert.NotNull(source.CompletedAt);
        TodoItem generated = completed.Items.Single(item => item.Id == source.GeneratedNextItemId);
        Assert.True(generated.IsGeneratedOccurrence);
        Assert.Equal(source.RecurrenceSeriesId, generated.RecurrenceSeriesId);
        Assert.Equal(source.Notes, generated.Notes);

        Assert.Equal(1, await RunActionAsync("toggle"));
        TodoWidgetData undone = await _store.LoadAsync();
        TodoItem restored = undone.Items.Single(item => item.Id == TargetId);
        Assert.False(restored.IsCompleted);
        Assert.Null(restored.CompletedAt);
        Assert.Null(restored.GeneratedNextItemId);
        Assert.True(undone.Items.Single(item => item.Id == generated.Id).IsDeleted);
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("clear")]
    [InlineData("priority")]
    [InlineData("update")]
    public async Task CompletedRecurringTask_StillPropagatesToItsDeferredOccurrence(string action)
    {
        await SeedAsync(action);
        await _store.MutateAsync(data =>
        {
            TodoItem target = data.Items.Single(item => item.Id == TargetId);
            target.IsCompleted = true;
            target.Recurrence = new TodoRecurrence { Mode = TodoRecurrenceMode.Daily };
            target.GeneratedNextItemId = "deferred";
            data.Items.Add(new TodoItem
            {
                Id = "deferred", Text = target.Text, DueDate = LocalDueDate(3),
                HasDueTime = false, IsGeneratedOccurrence = true, SortOrder = 2,
                Recurrence = target.Recurrence.Clone()
            });
            return true;
        });

        Assert.Equal(1, await RunActionAsync(action));

        TodoWidgetData committed = await _store.LoadAsync();
        TodoItem deferred = committed.Items.Single(item => item.Id == "deferred");
        if (action is "remove" or "clear")
        {
            Assert.True(deferred.IsDeleted);
            Assert.Empty(deferred.Attachments);
        }
        else
        {
            Assert.Equal(action == "priority" ? "medium" : "high", TodoCapabilityMutations.ResolvePriorityString(deferred));
        }
    }

    [Fact]
    public async Task SingleItemMutation_SkipsAnEarlierCandidateWithoutTheRequestedItem()
    {
        var earlier = new TodoWidgetStore(_root, "earlier-candidate");
        await earlier.SaveAsync(new TodoWidgetData
        {
            Items = [new TodoItem { Id = "unrelated", Text = "leave unchanged" }]
        });
        await SeedAsync("update");
        byte[] originalEarlier = await File.ReadAllBytesAsync(earlier.StorePath);

        Assert.True(await TodoCapabilityMutations.UpdateAsync(
            null, TargetId, "updated title", null, null, _root,
            (_, _) => [("earlier-candidate", "Earlier"), (WidgetId, "Tasks")], NotifyAsync));

        Assert.Equal(originalEarlier, await File.ReadAllBytesAsync(earlier.StorePath));
        Assert.Equal("updated title", (await _store.LoadAsync()).Items.Single(item => item.Id == TargetId).Text);
        Assert.Equal(WidgetId, Assert.Single(_refreshed));
    }

    private async Task SeedAsync(string action)
    {
        await _store.SaveAsync(new TodoWidgetData
        {
            Items =
            [
                new TodoItem
                {
                    Id = TargetId, Text = "original title", DueDate = LocalDueDate(-2),
                    HasDueTime = false, IsCompleted = action == "clear", SortOrder = 0,
                    SnoozedUntil = ReminderMark, SnoozeLastNotifiedAt = ReminderMark
                },
                new TodoItem
                {
                    Id = ReminderId, Text = "independent reminder", DueDate = LocalDueDate(5),
                    HasDueTime = false, SortOrder = 1
                }
            ]
        });
    }

    private async Task<int> RunWithQueuedReminderAsync(string action, Action<TodoWidgetData>? extraReminderMutation = null)
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> blocker = _store.WithCommittedSnapshotAsync(async _ =>
        {
            entered.TrySetResult(true);
            await release.Task;
            return true;
        });
        Task<int>? custom = null;
        Task<TodoWidgetData>? reminder = null;
        try
        {
            await entered.Task.WaitAsync(QueueTimeout);
            // Both calls reach the held path gate before it is released. This
            // fixture relies on the runtime's current async-waiter ordering;
            // SemaphoreSlim's public contract does not promise FIFO. Under
            // that ordering a split Custom Load/Save overwrites the reminder.
            custom = RunActionAsync(action);
            reminder = new TodoWidgetStore(_root, WidgetId).MutateAsync(data =>
            {
                TodoItem item = data.Items.Single(entry => entry.Id == ReminderId);
                item.ReminderLastNotifiedAt = ReminderMark;
                item.ReminderDismissedForDueDate = item.DueDate;
                item.SnoozedUntil = ReminderMark.AddMinutes(5);
                extraReminderMutation?.Invoke(data);
                return true;
            });
            Assert.False(custom.IsCompleted);
            Assert.False(reminder.IsCompleted);
        }
        finally
        {
            release.TrySetResult(true);
            await blocker.WaitAsync(QueueTimeout);
            if (custom is not null) await custom.WaitAsync(QueueTimeout);
            if (reminder is not null) await reminder.WaitAsync(QueueTimeout);
        }

        return await custom!;
    }

    private async Task<int> RunActionAsync(string action) => action switch
    {
        "add" => await TodoCapabilityMutations.AddAsync(null, "added title", null, "high", _root, ResolveCandidates, NotifyAsync) ? 1 : 0,
        "toggle" => await TodoCapabilityMutations.ToggleAsync(null, TargetId, _root, ResolveCandidates, NotifyAsync) ? 1 : 0,
        "remove" => await TodoCapabilityMutations.RemoveAsync(null, TargetId, _root, ResolveCandidates, NotifyAsync) ? 1 : 0,
        "priority" => await TodoCapabilityMutations.CyclePriorityAsync(null, TargetId, _root, ResolveCandidates, NotifyAsync) ? 1 : 0,
        "update" => await TodoCapabilityMutations.UpdateAsync(null, TargetId, "updated title", null, "high", _root, ResolveCandidates, NotifyAsync) ? 1 : 0,
        "clear" => await TodoCapabilityMutations.ClearCompletedAsync(null, null, _root, ResolveCandidates, NotifyAsync),
        "rollover" => await TodoCapabilityMutations.RolloverOverdueAsync(null, "today", _root, ResolveCandidates, NotifyAsync),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static void AssertActionCommitted(string action, TodoWidgetData data)
    {
        TodoItem target = data.Items.Single(item => item.Id == TargetId);
        switch (action)
        {
            case "add":
                TodoItem added = Assert.Single(data.Items, item => item.Text == "added title");
                Assert.Equal(0, added.SortOrder);
                Assert.Equal(1, target.SortOrder);
                Assert.Equal("high", TodoCapabilityMutations.ResolvePriorityString(added));
                break;
            case "toggle":
                Assert.True(target.IsCompleted);
                Assert.NotNull(target.CompletedAt);
                Assert.Null(target.SnoozedUntil);
                Assert.Null(target.SnoozeLastNotifiedAt);
                break;
            case "remove":
            case "clear":
                Assert.True(target.IsDeleted);
                Assert.Empty(target.Attachments);
                break;
            case "priority":
                Assert.Equal("medium", TodoCapabilityMutations.ResolvePriorityString(target));
                break;
            case "update":
                Assert.Equal("updated title", target.Text);
                Assert.Equal("high", TodoCapabilityMutations.ResolvePriorityString(target));
                break;
            case "rollover":
                Assert.Equal(LocalDueDate(0), target.DueDate);
                Assert.False(target.HasDueTime);
                Assert.Null(target.SnoozedUntil);
                Assert.Null(target.SnoozeLastNotifiedAt);
                break;
        }
    }

    private static List<(string Id, string ListName)> ResolveCandidates(SettingsService? _, string __) => [(WidgetId, "Tasks")];

    private Task NotifyAsync(string widgetId)
    {
        _refreshed.Add(widgetId);
        return Task.CompletedTask;
    }

    private static DateTimeOffset LocalDueDate(int daysFromToday)
    {
        DateTime midnight = DateTime.Today.AddDays(daysFromToday);
        return new DateTimeOffset(midnight, TimeZoneInfo.Local.GetUtcOffset(midnight));
    }

    private static TodoAttachment ManagedAttachment(string path) => new()
    {
        FilePath = path, DisplayName = Path.GetFileName(path), StorageMode = TodoAttachment.ManagedStorageMode
    };

    public void Dispose()
    {
        DeviceIdentity.DataRootOverride = null;
        DeskBoxDataPathService.TestRootOverride = _previousTestRoot;
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
    }
}
