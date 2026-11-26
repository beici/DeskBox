using System.Collections.Concurrent;
using DeskBox.Helpers;
using DeskBox.Models;
using DeskBox.ViewModels;
using DeskBox.Contracts;
using Microsoft.UI.Dispatching;

namespace DeskBox.Services;

public sealed record TodoReminderNotification(
    string Title,
    string Message,
    int Count,
    string? WidgetId = null,
    string? ItemId = null,
    bool HasTodayDueItem = false);

public sealed class TodoReminderService : IDisposable, ITodoReminderSession
{
    internal static readonly TimeSpan MinimumWakeupDelay = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaximumWakeupDelay = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan MissedReminderGrace = TimeSpan.FromMinutes(1);

    private readonly SettingsService _settingsService;
    private readonly LocalizationService _localizationService;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly Func<TodoReminderNotification, Task<bool>> _notify;
    private readonly Func<string, TodoWidgetStore> _storeFactory;
    private readonly Func<DateTimeOffset> _clock;

    // Deep review R15 (F5 audit): the reminder service and the widget VM are
    // two uncoordinated full-file writers of todo.json — a notification-side
    // mutation racing a live VM save silently rolled the other's change back.
    // When the widget is materialized, route reminder mutations through its
    // single-writer VM instead of the store.
    private readonly Func<string, TodoWidgetViewModel?>? _tryGetLiveViewModel;
    // DEF-110: cleared on the UI thread (Start/Refresh) and written from
    // store mutate callbacks that resume on thread-pool threads
    // (TodoWidgetStore.MutateAsync awaits its gate with
    // ConfigureAwait(false)) — a plain HashSet would race.
    private readonly ConcurrentDictionary<string, byte> _sessionNotifiedKeys = new(StringComparer.Ordinal);

    // Reminders whose toast WAS shown this session but whose consumption
    // marks could not be persisted. They must never be re-shown in this
    // session even though Start/Refresh clear _sessionNotifiedKeys when the
    // feature is toggled — the persisted marks are the only durable gate,
    // and they are missing for exactly these keys.
    private readonly ConcurrentDictionary<string, byte> _shownWithoutPersistKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Raised on the UI thread after this service persists a change to a
    /// todo store (DEF-043). Open todo widgets listen and merge the change
    /// into their in-memory state, so the next user-driven save cannot
    /// overwrite the reminder bookkeeping with a stale snapshot.
    /// </summary>
    public event Action<string, TodoItem?, TodoItem?>? TodoStoreChanged;


    private int _wakeupSchedulePending;

    private DispatcherQueueTimer? _timer;
    private bool _isChecking;
    private bool _disposed;
    private readonly CancellationTokenSource _lifetime = new();
    private Task _initialCheck = Task.CompletedTask;
    private Task<int> _activeCheck = Task.FromResult(0);

    private enum ReminderTriggerKind
    {
        Due,
        Snooze
    }

    public TodoReminderService(
        SettingsService settingsService,
        LocalizationService localizationService,
        DispatcherQueue dispatcherQueue,
        Func<TodoReminderNotification, Task<bool>> notify,
        Func<string, TodoWidgetViewModel?>? tryGetLiveViewModel = null)
        : this(
            settingsService,
            localizationService,
            dispatcherQueue,
            notify,
            widgetId => new TodoWidgetStore(widgetId),
            () => DateTimeOffset.Now,
            tryGetLiveViewModel)
    {
    }

    internal TodoReminderService(
        SettingsService settingsService,
        LocalizationService localizationService,
        DispatcherQueue? dispatcherQueue,
        Func<TodoReminderNotification, Task<bool>> notify,
        Func<string, TodoWidgetStore> storeFactory,
        Func<DateTimeOffset> clock,
        Func<string, TodoWidgetViewModel?>? tryGetLiveViewModel = null)
    {
        _settingsService = settingsService;
        _localizationService = localizationService;
        _dispatcherQueue = dispatcherQueue;
        _notify = notify;
        _storeFactory = storeFactory;
        _clock = clock;
        _tryGetLiveViewModel = tryGetLiveViewModel;
        TodoWidgetStore.StoreChanged += OnTodoStoreChanged;
    }

    public void Start()
    {
        if (_disposed || _dispatcherQueue is null || _timer is not null)
        {
            return;
        }

        if (!ShouldBeRunning())
        {
            return;
        }

        // Clear notified keys from any previous session so that reminders
        // that were already shown before the app restarted can fire again.
        ResetSessionClaimedKeys();

        _timer = _dispatcherQueue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += Timer_Tick;

        _initialCheck = RunDelayedInitialCheckAsync(_lifetime.Token);
    }

    /// <summary>
    /// Called when settings change. Starts or stops the timer based on whether
    /// the Todo widget and reminder feature are enabled.
    /// </summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        if (ShouldBeRunning())
        {
            if (_timer is null && _dispatcherQueue is not null)
            {
                // Clear notified keys when the timer is being (re)started
                // after being stopped — old keys from a previous active
                // period are no longer relevant.
                ResetSessionClaimedKeys();
                _timer = _dispatcherQueue.CreateTimer();
                _timer.IsRepeating = false;
                _timer.Tick += Timer_Tick;
            }

            RequestWakeupReschedule();
        }
        else if (_timer is not null)
        {
            _timer.Tick -= Timer_Tick;
            _timer.Stop();
            _timer = null;
            // Clear notified keys when the feature is disabled so they
            // don't accumulate indefinitely while inactive.
            ResetSessionClaimedKeys();
        }
    }

    private bool ShouldBeRunning()
    {
        var settings = _settingsService.Settings;
        if (!settings.TodoReminderEnabled)
        {
            return false;
        }

        return FeatureWidgetSettings.IsEnabled(settings, WidgetKind.Todo) ||
               HasHeadlessDefaultTodoStore();
    }

    private bool HasHeadlessDefaultTodoStore()
    {
        try
        {
            string storePath = _storeFactory(CustomWidgetHostSnapshotService.FallbackTodoWidgetId).StorePath;
            return CustomWidgetHostSnapshotService.HasStoreFileAtPath(storePath);
        }
        catch
        {
            return false;
        }
    }

    private List<WidgetConfig> GetActiveReminderWidgets(AppSettings settings)
    {
        if (FeatureWidgetSettings.IsEnabled(settings, WidgetKind.Todo))
        {
            var configured = settings.WidgetLayout.Widgets
                .Where(widget =>
                    widget.WidgetKind == WidgetKind.Todo &&
                    !widget.IsDisabled &&
                    !settings.WidgetLayout.DeletedWidgetIds.Contains(widget.Id))
                .ToList();
            if (configured.Count > 0)
            {
                return configured;
            }
        }

        if (HasHeadlessDefaultTodoStore())
        {
            return
            [
                new WidgetConfig
                {
                    Id = CustomWidgetHostSnapshotService.FallbackTodoWidgetId,
                    Name = _localizationService.T("Todo.Title"),
                    WidgetKind = WidgetKind.Todo
                }
            ];
        }

        return [];
    }

    public Task<int> CheckNowAsync(DateTimeOffset now)
    {
        if (_disposed || _isChecking)
        {
            return Task.FromResult(0);
        }

        return _activeCheck = CheckCoreAsync(now);
    }

    private async Task<int> CheckCoreAsync(DateTimeOffset now)
    {
        _isChecking = true;
        List<TodoReminderCandidate> candidates = [];
        bool notificationDisplayed = false;
        try
        {
            var settings = _settingsService.Settings;
            if (!settings.TodoReminderEnabled) return 0;
            int defaultOffsetMinutes = SettingsService.NormalizeTodoReminderOffsetMinutes(
                settings.TodoDefaultReminderOffsetMinutes);
            bool allDayRemindersEnabled = settings.Todo.TodoAllDayReminderEnabled;
            int allDayReminderTimeMinutes = SettingsService.NormalizeTodoAllDayReminderTimeMinutes(
                settings.Todo.TodoAllDayReminderTimeMinutes);
            var widgets = GetActiveReminderWidgets(settings);
            if (widgets.Count == 0)
            {
                StopWakeupTimerOnUiThread();
                return 0;
            }

            DateTimeOffset? earliestNextWakeup = null;
            foreach (var widget in widgets)
            {
                if (_disposed || !ShouldBeRunning()) return 0;
                DateTimeOffset? widgetNextWakeup = await CollectWidgetCandidatesAsync(
                    widget, now, defaultOffsetMinutes, allDayRemindersEnabled,
                    allDayReminderTimeMinutes, candidates);
                if (widgetNextWakeup is { } wakeupAt &&
                    (earliestNextWakeup is null || wakeupAt < earliestNextWakeup.Value))
                {
                    earliestNextWakeup = wakeupAt;
                }
            }
            if (!_disposed && ShouldBeRunning()) ApplyNextWakeupSchedule(now, earliestNextWakeup);
            if (candidates.Count == 0 || _disposed || !ShouldBeRunning()) return 0;

            // Persist consumption only after the notification surface confirms display.
            // Keep the UI context: live widget mutations must use its single writer.
            notificationDisplayed = await _notify(BuildNotification(candidates));
            if (!notificationDisplayed)
            {
                App.Log($"[TodoReminder] Notification could not be shown for {candidates.Count} item(s); retrying.");
                ApplyNextWakeupSchedule(now, now + MinimumWakeupDelay);
                return candidates.Count;
            }
            await PersistDisplayedRemindersAsync(candidates, now);
            return candidates.Count;
        }
        catch (Exception ex)
        {
            if (notificationDisplayed)
            {
                foreach (var candidate in candidates) _shownWithoutPersistKeys.TryAdd(candidate.ReminderKey, 0);
            }
            else if (!_disposed && ShouldBeRunning())
            {
                ApplyNextWakeupSchedule(now, now + MinimumWakeupDelay);
            }
            App.Log($"[TodoReminder] Check failed: {ex}");
            return 0;
        }
        finally
        {
            if (!notificationDisplayed) ReleaseCandidateKeys(candidates);
            _isChecking = false;
        }
    }

    private void ReleaseCandidateKeys(IReadOnlyList<TodoReminderCandidate> candidates)
    {
        foreach (var candidate in candidates)
        {
            _sessionNotifiedKeys.TryRemove(candidate.ReminderKey, out _);
        }
    }

    /// <summary>
    /// The Start/Refresh key reset for a (re)started scan cycle. The
    /// shown-without-persist keys deliberately survive: those toasts were
    /// on screen while their consumption marks are not on disk, so clearing
    /// them too would replay an already-shown notification.
    /// </summary>
    internal void ResetSessionClaimedKeys()
    {
        _sessionNotifiedKeys.Clear();
    }

    private IReadOnlySet<string> GetClaimedReminderKeys() =>
        new HashSet<string>(_sessionNotifiedKeys.Keys.Concat(_shownWithoutPersistKeys.Keys), StringComparer.Ordinal);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TodoWidgetStore.StoreChanged -= OnTodoStoreChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_timer is not null)
        {
            _timer.Tick -= Timer_Tick;
            _timer.Stop();
            _timer = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await Task.WhenAll(_initialCheck, _activeCheck);
    }

    internal static bool ShouldNotify(TodoItem item, DateTimeOffset now, TimeSpan reminderOffset)
    {
        return ShouldNotifyDue(item, now, reminderOffset);
    }

    internal static bool ShouldNotify(
        TodoItem item,
        DateTimeOffset now,
        int defaultOffsetMinutes,
        bool allDayRemindersEnabled = true,
        int allDayReminderTimeMinutes = TodoOptionKinds.DefaultAllDayReminderTimeMinutes)
    {
        return TryGetReminderTrigger(
            item,
            now,
            defaultOffsetMinutes,
            allDayRemindersEnabled,
            allDayReminderTimeMinutes,
            out _,
            out _);
    }

    public async Task<bool> SnoozeAsync(string? widgetId, string? itemId, TimeSpan snoozeFor)
    {
        if (_disposed ||
            string.IsNullOrWhiteSpace(widgetId) ||
            string.IsNullOrWhiteSpace(itemId) ||
            snoozeFor <= TimeSpan.Zero)
        {
            return false;
        }

        return await SnoozeUntilAsync(widgetId, itemId, _clock().Add(snoozeFor));
    }

    public async Task<bool> SnoozeUntilAsync(string? widgetId, string? itemId, DateTimeOffset snoozedUntil)
    {
        if (_disposed ||
            string.IsNullOrWhiteSpace(widgetId) ||
            string.IsNullOrWhiteSpace(itemId) ||
            snoozedUntil <= _clock())
        {
            return false;
        }

        try
        {
            if (!TryGetTodoReminderWidget(widgetId, requireReminderEnabled: true, out WidgetConfig? widget))
            {
                return false;
            }

            // Single-writer routing (see CompleteAsync).
            if (_tryGetLiveViewModel?.Invoke(widget.Id) is { } liveViewModel)
            {
                bool routed = await liveViewModel.SnoozeReminderUntilAsync(
                    itemId,
                    snoozedUntil,
                    _clock(),
                    rejectReminderOff: true);
                if (routed)
                {
                    App.Log($"[TodoReminder] Snoozed via live VM widget={widgetId} item={itemId} until={snoozedUntil:O}");
                }

                return routed;
            }

            var store = _storeFactory(widget.Id);
            TodoItem? changedItem = null;
            _ = await store.MutateAsync(current =>
            {
                var item = current.Items.FirstOrDefault(entry =>
                    string.Equals(entry.Id, itemId, StringComparison.Ordinal));
                if (item is null ||
                    item.IsCompleted || item.IsDeleted ||
                    item.DueDate is null ||
                    TodoReminderOptions.IsReminderOff(item.ReminderOffsetMinutes))
                {
                    return false;
                }

                item.SnoozedUntil = snoozedUntil;
                item.SnoozeLastNotifiedAt = null;
                item.ReminderDismissedForDueDate = item.DueDate;
                item.UpdatedAt = _clock().ToUniversalTime();
                changedItem = item;
                return true;
            }).ConfigureAwait(false);

            if (changedItem is null)
            {
                return false;
            }

            App.Log($"[TodoReminder] Snoozed widget={widgetId} item={itemId} until={changedItem.SnoozedUntil:O}");
            PublishStoreChanged(widget.Id, changedItem, insertedItem: null);
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"[TodoReminder] Snooze failed: {ex}");
            return false;
        }
    }

    public async Task<bool> CompleteAsync(string? widgetId, string? itemId)
    {
        if (_disposed ||
            string.IsNullOrWhiteSpace(widgetId) ||
            string.IsNullOrWhiteSpace(itemId))
        {
            return false;
        }

        try
        {
            if (!TryGetTodoReminderWidget(widgetId, requireReminderEnabled: false, out WidgetConfig? widget))
            {
                return false;
            }

            // Single-writer routing (deep review R15, F5): when the widget
            // VM is live, its in-memory graph is the freshest state and its
            // save pipeline is the only writer — mutate through it so a
            // concurrent VM save cannot roll this completion back.
            if (_tryGetLiveViewModel?.Invoke(widget.Id) is { } liveViewModel)
            {
                bool routed = await liveViewModel.SetCompletedAsync(itemId, isCompleted: true);
                if (routed)
                {
                    App.Log($"[TodoReminder] Completed via live VM widget={widgetId} item={itemId}");
                }

                return routed;
            }

            var store = _storeFactory(widget.Id);
            TodoItem? completedItem = null;
            TodoItem? insertedNext = null;
            DateTimeOffset now = _clock().ToUniversalTime();
            _ = await store.MutateAsync(current =>
            {
                int itemIndex = current.Items.FindIndex(item =>
                    string.Equals(item.Id, itemId, StringComparison.Ordinal));
                if (itemIndex < 0)
                {
                    return false;
                }

                var item = current.Items[itemIndex];
                if (item.IsCompleted || item.IsDeleted)
                {
                    return false;
                }

                if (item.Recurrence is not null)
                {
                    item.RecurrenceSeriesId ??= Guid.NewGuid().ToString("N");
                }

                item.IsCompleted = true;
                item.CompletedAt = now;
                item.UpdatedAt = now;
                item.GeneratedNextItemId = null;
                item.SnoozedUntil = null;
                item.SnoozeLastNotifiedAt = null;

                if (TodoRecurrenceService.TryCreateNextOccurrence(item, now, out TodoItem? nextItem) &&
                    nextItem is not null)
                {
                    item.GeneratedNextItemId = nextItem.Id;
                    current.Items.Insert(Math.Clamp(itemIndex + 1, 0, current.Items.Count), nextItem);
                    insertedNext = nextItem;
                }

                completedItem = item;
                return true;
            }).ConfigureAwait(false);

            if (completedItem is null)
            {
                // The item may have been completed by an open widget in the
                // meantime; the store now reflects whichever write landed
                // first and there is nothing left to do.
                return await itemExists(store, itemId).ConfigureAwait(false);
            }

            App.Log($"[TodoReminder] Completed from notification widget={widgetId} item={itemId}");
            PublishStoreChanged(widget.Id, completedItem, insertedNext);
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"[TodoReminder] Complete failed: {ex}");
            return false;
        }

        static async Task<bool> itemExists(TodoWidgetStore store, string itemId)
        {
            var data = await store.LoadAsync().ConfigureAwait(false);
            return data.Items.Any(entry =>
                string.Equals(entry.Id, itemId, StringComparison.Ordinal) && entry.IsCompleted);
        }
    }

    private async Task RunDelayedInitialCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(StartupDelay, cancellationToken);
            await CheckNowAsync(_clock());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            App.Log($"[TodoReminder] Initial check failed: {ex}");
        }
    }

    private bool TryGetTodoReminderWidget(
        string widgetId,
        bool requireReminderEnabled,
        out WidgetConfig widget)
    {
        widget = null!;
        var settings = _settingsService.Settings;
        if (requireReminderEnabled && !settings.TodoReminderEnabled)
        {
            return false;
        }

        var match = GetActiveReminderWidgets(settings).FirstOrDefault(entry =>
            string.Equals(entry.Id, widgetId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return false;
        }

        widget = match;
        return true;
    }

    private async void Timer_Tick(DispatcherQueueTimer sender, object args)
    {
        await CheckNowAsync(_clock());
    }

    private void OnTodoStoreChanged(string storePath, string widgetId)
    {
        if (_disposed || _dispatcherQueue is null)
        {
            return;
        }

        if (_timer is null && ShouldBeRunning())
        {
            if (_dispatcherQueue.HasThreadAccess)
            {
                Refresh();
            }
            else
            {
                _dispatcherQueue.TryEnqueue(Refresh);
            }

            return;
        }

        RequestWakeupReschedule();
    }

    private void RequestWakeupReschedule()
    {
        if (_disposed || _dispatcherQueue is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _wakeupSchedulePending, 1) != 0)
        {
            return;
        }

        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            Interlocked.Exchange(ref _wakeupSchedulePending, 0);
            if (_disposed || !ShouldBeRunning())
            {
                StopWakeupTimerOnUiThread();
                return;
            }

            await RefreshWakeupScheduleOnlyAsync(_clock());
        }))
        {
            Interlocked.Exchange(ref _wakeupSchedulePending, 0);
        }
    }

    private async Task RefreshWakeupScheduleOnlyAsync(DateTimeOffset now)
    {
        if (_disposed || _isChecking || !ShouldBeRunning())
        {
            return;
        }

        try
        {
            var settings = _settingsService.Settings;
            int defaultOffsetMinutes = SettingsService.NormalizeTodoReminderOffsetMinutes(
                settings.Todo.TodoDefaultReminderOffsetMinutes);
            bool allDayRemindersEnabled = settings.Todo.TodoAllDayReminderEnabled;
            int allDayReminderTimeMinutes = SettingsService.NormalizeTodoAllDayReminderTimeMinutes(
                settings.Todo.TodoAllDayReminderTimeMinutes);
            var widgets = GetActiveReminderWidgets(settings);

            DateTimeOffset? earliestNextWakeup = null;
            foreach (WidgetConfig widget in widgets)
            {
                if (_disposed || !ShouldBeRunning())
                {
                    return;
                }

                IEnumerable<TodoItem> items;
                if (_tryGetLiveViewModel?.Invoke(widget.Id) is { IsInitialized: true, IsDisposed: false } liveViewModel)
                {
                    items = liveViewModel.Items.Select(vm => vm.Item);
                }
                else
                {
                    TodoWidgetData snapshot = await _storeFactory(widget.Id).LoadReadOnlySnapshotAsync();
                    items = snapshot.Items;
                }

                DateTimeOffset? widgetWakeup = FindEarliestNextWakeup(
                    widget.Id,
                    items,
                    now,
                    defaultOffsetMinutes,
                    GetClaimedReminderKeys(),
                    allDayRemindersEnabled,
                    allDayReminderTimeMinutes);
                if (widgetWakeup is { } wakeupAt &&
                    (earliestNextWakeup is null || wakeupAt < earliestNextWakeup.Value))
                {
                    earliestNextWakeup = wakeupAt;
                }
            }

            if (!_disposed && ShouldBeRunning())
            {
                ApplyNextWakeupSchedule(now, earliestNextWakeup);
            }
        }
        catch (Exception ex)
        {
            App.Log($"[TodoReminder] Wakeup schedule refresh failed: {ex.Message}");
        }
    }

    private void ApplyNextWakeupSchedule(DateTimeOffset now, DateTimeOffset? nextWakeupAt)
    {
        if (_dispatcherQueue is null || _timer is null)
        {
            return;
        }

        void UpdateTimer()
        {
            if (_disposed || _timer is null || !ShouldBeRunning())
            {
                _timer?.Stop();
                return;
            }

            TimeSpan? delay = ComputeClampedWakeupDelay(now, nextWakeupAt);
            if (delay is null)
            {
                _timer.Stop();
                return;
            }

            _timer.Stop();
            _timer.Interval = delay.Value;
            _timer.Start();
        }

        if (_dispatcherQueue.HasThreadAccess)
        {
            UpdateTimer();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(UpdateTimer);
        }
    }

    private void StopWakeupTimerOnUiThread()
    {
        if (_dispatcherQueue is null || _timer is null)
        {
            return;
        }

        if (_dispatcherQueue.HasThreadAccess)
        {
            _timer.Stop();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => _timer?.Stop());
        }
    }

    internal static TimeSpan? ComputeClampedWakeupDelay(DateTimeOffset now, DateTimeOffset? nextWakeupAt)
    {
        if (nextWakeupAt is not { } target)
        {
            return null;
        }

        TimeSpan rawDelay = target - now;
        if (rawDelay <= MinimumWakeupDelay)
        {
            return MinimumWakeupDelay;
        }

        return rawDelay > MaximumWakeupDelay
            ? MaximumWakeupDelay
            : rawDelay;
    }

    internal static DateTimeOffset? FindEarliestNextWakeup(
        string widgetId,
        IEnumerable<TodoItem> items,
        DateTimeOffset now,
        int defaultOffsetMinutes,
        IReadOnlySet<string>? notifiedKeys = null,
        bool allDayRemindersEnabled = true,
        int allDayReminderTimeMinutes = TodoOptionKinds.DefaultAllDayReminderTimeMinutes)
    {
        int normalizedDefaultOffset = SettingsService.NormalizeTodoReminderOffsetMinutes(defaultOffsetMinutes);
        int normalizedAllDayMinutes = SettingsService.NormalizeTodoAllDayReminderTimeMinutes(allDayReminderTimeMinutes);
        DateTimeOffset? earliest = null;
        foreach (TodoItem item in items)
        {
            if (!TryGetItemNextWakeup(
                    widgetId,
                    item,
                    now,
                    normalizedDefaultOffset,
                    allDayRemindersEnabled,
                    normalizedAllDayMinutes,
                    notifiedKeys,
                    out DateTimeOffset wakeupAt))
            {
                continue;
            }

            if (item.DueDate is { } itemDueDate &&
                TodoRecurrenceService.IsDeferredOccurrence(item, now.ToLocalTime().Date))
            {
                DateTimeOffset unlockAt = ComputeAllDayReminderAt(
                    itemDueDate,
                    normalizedAllDayReminderTimeMinutes: 0,
                    itemReminderOffsetMinutes: 0,
                    out _);
                if (wakeupAt < unlockAt)
                {
                    wakeupAt = unlockAt;
                }
            }

            if (earliest is null || wakeupAt < earliest.Value)
            {
                earliest = wakeupAt;
            }
        }

        return earliest;
    }

    private static bool TryGetItemNextWakeup(
        string widgetId,
        TodoItem item,
        DateTimeOffset now,
        int normalizedDefaultOffsetMinutes,
        bool allDayRemindersEnabled,
        int normalizedAllDayReminderTimeMinutes,
        IReadOnlySet<string>? notifiedKeys,
        out DateTimeOffset wakeupAt)
    {
        wakeupAt = default;
        if (item.IsDeleted || item.IsCompleted || item.DueDate is not { } dueDate)
        {
            return false;
        }

        if (TodoReminderOptions.IsReminderOff(item.ReminderOffsetMinutes))
        {
            return false;
        }

        if (item.SnoozedUntil is { } snoozedUntil)
        {
            if (snoozedUntil > now)
            {
                wakeupAt = snoozedUntil;
                return true;
            }

            string snoozeKey = GetReminderKey(widgetId, item, ReminderTriggerKind.Snooze, effectiveOffsetMinutes: null);
            if (notifiedKeys is null || !notifiedKeys.Contains(snoozeKey))
            {
                wakeupAt = now;
                return true;
            }

            return false;
        }

        if (item.ReminderDismissedForDueDate is { } dismissedForDueDate &&
            DateTimeOffset.Equals(dismissedForDueDate, dueDate))
        {
            return false;
        }

        if (!item.HasDueTime)
        {
            if (!allDayRemindersEnabled)
            {
                return false;
            }

            DateTimeOffset allDayReminderAt = ComputeAllDayReminderAt(
                dueDate,
                normalizedAllDayReminderTimeMinutes,
                item.ReminderOffsetMinutes,
                out int allDayKeyMinutes);
            if (allDayReminderAt > now)
            {
                wakeupAt = allDayReminderAt;
                return true;
            }

            if (CanTriggerAllDayReminderNow(item, dueDate, allDayReminderAt, now))
            {
                string dueKey = GetReminderKey(widgetId, item, ReminderTriggerKind.Due, allDayKeyMinutes);
                if (notifiedKeys is null || !notifiedKeys.Contains(dueKey))
                {
                    wakeupAt = now;
                    return true;
                }
            }

            return false;
        }

        int? effectiveOffsetMinutes = TodoReminderOptions.NormalizeOffsetMinutes(item.ReminderOffsetMinutes) ??
                                      normalizedDefaultOffsetMinutes;
        if (TodoReminderOptions.IsReminderOff(effectiveOffsetMinutes))
        {
            return false;
        }

        DateTimeOffset reminderAt = dueDate - TimeSpan.FromMinutes(Math.Max(0, effectiveOffsetMinutes.Value));
        if (reminderAt > now)
        {
            wakeupAt = reminderAt;
            return true;
        }

        if (now <= dueDate + MissedReminderGrace)
        {
            string dueKey = GetReminderKey(widgetId, item, ReminderTriggerKind.Due, effectiveOffsetMinutes);
            if (notifiedKeys is null || !notifiedKeys.Contains(dueKey))
            {
                wakeupAt = now;
                return true;
            }
        }

        return false;
    }

    private async Task<DateTimeOffset?> CollectWidgetCandidatesAsync(
        WidgetConfig widget,
        DateTimeOffset now,
        int defaultOffsetMinutes,
        bool allDayRemindersEnabled,
        int allDayReminderTimeMinutes,
        List<TodoReminderCandidate> candidates)
    {
        IEnumerable<TodoItem> items;
        if (_tryGetLiveViewModel?.Invoke(widget.Id) is { IsInitialized: true, IsDisposed: false } liveViewModel)
        {
            items = liveViewModel.Items.Select(vm => vm.Item).ToList();
        }
        else
        {
            items = (await _storeFactory(widget.Id).LoadReadOnlySnapshotAsync()).Items;
        }
        if (_disposed || !ShouldBeRunning()) return null;
        foreach (TodoItem item in items)
        {
            if (!TryGetReminderTrigger(item, now, defaultOffsetMinutes,
                    allDayRemindersEnabled, allDayReminderTimeMinutes,
                    out ReminderTriggerKind triggerKind, out int? effectiveOffsetMinutes)) continue;
            string reminderKey = GetReminderKey(widget.Id, item, triggerKind, effectiveOffsetMinutes);
            if (_shownWithoutPersistKeys.ContainsKey(reminderKey) ||
                !_sessionNotifiedKeys.TryAdd(reminderKey, 0)) continue;
            candidates.Add(new TodoReminderCandidate(widget.Id, widget.Name, item,
                reminderKey, triggerKind, item.DueDate, item.SnoozedUntil));
        }
        return FindEarliestNextWakeup(widget.Id, items, now, defaultOffsetMinutes,
            GetClaimedReminderKeys(), allDayRemindersEnabled, allDayReminderTimeMinutes);
    }

    private static bool ApplyDisplayedMark(TodoItem item, TodoReminderCandidate candidate, DateTimeOffset now)
    {
        if (item.IsCompleted || item.IsDeleted ||
            item.DueDate != candidate.DueDateAtSelection ||
            item.SnoozedUntil != candidate.SnoozedUntilAtSelection) return false;
        if (candidate.TriggerKind == ReminderTriggerKind.Snooze)
        {
            item.SnoozeLastNotifiedAt = now;
            item.SnoozedUntil = null;
        }
        else
        {
            item.ReminderLastNotifiedAt = now;
            item.ReminderDismissedForDueDate = item.DueDate;
        }
        item.UpdatedAt = now.ToUniversalTime();
        return true;
    }

    private async Task PersistDisplayedRemindersAsync(
        IReadOnlyList<TodoReminderCandidate> candidates,
        DateTimeOffset now)
    {
        foreach (var group in candidates.GroupBy(candidate => candidate.WidgetId))
        {
            try
            {
                if (_tryGetLiveViewModel?.Invoke(group.Key) is { IsInitialized: true, IsDisposed: false } liveViewModel)
                {
                    bool changed = false;
                    foreach (var candidate in group)
                    {
                        var itemVm = liveViewModel.Items.FirstOrDefault(vm =>
                            string.Equals(vm.Item.Id, candidate.Item.Id, StringComparison.Ordinal));
                        if (itemVm is null || !ApplyDisplayedMark(itemVm.Item, candidate, now)) continue;
                        if (candidate.TriggerKind == ReminderTriggerKind.Snooze) itemVm.SnoozedUntil = null;
                        itemVm.UpdatedAt = now.ToUniversalTime();
                        changed = true;
                    }
                    if (changed && !await liveViewModel.SaveAsync())
                    {
                        throw new IOException("Could not persist displayed reminder marks through the live widget.");
                    }
                    continue;
                }
                var store = _storeFactory(group.Key);
                List<TodoItem> changedItems = [];
                _ = await store.MutateAsync(current =>
                {
                    bool changed = false;
                    foreach (var candidate in group)
                    {
                        var item = current.Items.FirstOrDefault(entry =>
                            string.Equals(entry.Id, candidate.Item.Id, StringComparison.Ordinal));
                        if (item is null || !ApplyDisplayedMark(item, candidate, now)) continue;

                        changed = true;
                        changedItems.Add(item);
                    }

                    return changed;
                });

                foreach (var changedItem in changedItems)
                {
                    PublishStoreChanged(group.Key, changedItem, insertedItem: null);
                }
            }
            catch (Exception ex)
            {
                // The notification was shown but the marks could not be
                // persisted. The session keys stay claimed so this session
                // does not repeat the toast, and the keys are also recorded
                // as shown-without-persist so a Start/Refresh key reset
                // (feature toggle) cannot replay a toast that was already
                // on screen; a restart re-fires at most once (bounded by
                // the missed-reminder grace window).
                foreach (var candidate in group)
                {
                    _shownWithoutPersistKeys.TryAdd(candidate.ReminderKey, 0);
                }

                App.Log(
                    $"[TodoReminder] Persisting displayed reminder marks failed for widget {group.Key}: {ex}");
            }
        }
    }

    /// <summary>
    /// FCFG-02: public notification for a store change persisted by a writer
    /// outside this service (currently the search popup attaching a file to
    /// a todo). Reuses the exact subscriber-isolation and dispatcher
    /// marshalling of the background reminder path (DEF-043) so open todo
    /// widgets merge the external change into their in-memory state before
    /// their next whole-document save. Best-effort: no subscribers (widget
    /// closed) is a no-op.
    /// </summary>
    public void NotifyExternalStoreChanged(string widgetId, TodoItem? changedItem, TodoItem? insertedItem)
    {
        if (_disposed || string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        PublishStoreChanged(widgetId, changedItem, insertedItem);
    }

    /// <summary>
    /// Notifies open todo widgets about a persisted store change (DEF-043).
    /// The event is raised on the UI thread so subscribers can touch their
    /// observable state directly. The service may outlive individual widgets,
    /// so this is best-effort fire-and-forget; widgets that are closed simply
    /// have no subscribers.
    /// </summary>
    private void PublishStoreChanged(
        string widgetId,
        TodoItem? changedItem,
        TodoItem? insertedItem)
    {
        // Snapshot at publish time: the last subscriber can unsubscribe
        // before the dispatcher runs the closure, and reading the field
        // there would dereference null.
        Delegate[] handlers = TodoStoreChanged?.GetInvocationList() ?? Array.Empty<Delegate>();
        if (handlers.Length == 0)
        {
            return;
        }

        void Raise()
        {
            // Per-subscriber isolation: one throwing subscriber must not
            // starve the rest of the multicast chain (the default invoke
            // stops at the first failure).
            foreach (Delegate subscriber in handlers)
            {
                try
                {
                    ((Action<string, TodoItem?, TodoItem?>)subscriber)(widgetId, changedItem, insertedItem);
                }
                catch (Exception ex)
                {
                    App.Log($"[TodoReminder] Store-changed subscriber failed: {ex.Message}");
                }
            }
        }

        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            Raise();
            return;
        }

        _dispatcherQueue.TryEnqueue(Raise);
    }

    private TodoReminderNotification BuildNotification(IReadOnlyList<TodoReminderCandidate> candidates)
    {
        var first = candidates
            .OrderBy(candidate => candidate.Item.DueDate)
            .First();
        string title = _localizationService.T("Todo.Reminder.NotificationTitle");
        string dueText = FormatDueDate(first.Item.DueDate!.Value, first.Item.HasDueTime);
        string itemText = NormalizeNotificationText(first.Item.Text);
        string message = candidates.Count == 1
            ? _localizationService.Format("Todo.Reminder.NotificationSingle", itemText, dueText)
            : _localizationService.Format("Todo.Reminder.NotificationMultiple", candidates.Count, itemText, dueText);

        bool hasTodayDueItem = candidates.Any(candidate =>
            candidate.Item.DueDate is { } dueDate &&
            dueDate.ToLocalTime().Date == _clock().Date);

        return new TodoReminderNotification(
            title,
            message,
            candidates.Count,
            first.WidgetId,
            first.Item.Id,
            hasTodayDueItem);
    }

    private string FormatDueDate(DateTimeOffset dueDate, bool hasDueTime)
    {
        DateTimeOffset localDueDate = dueDate.ToLocalTime();
        var today = _clock().Date;

        if (!hasDueTime)
        {
            if (localDueDate.Date == today)
            {
                return _localizationService.T("Todo.Due.Today");
            }

            if (localDueDate.Date == today.AddDays(1))
            {
                return _localizationService.T("Todo.Due.Tomorrow");
            }

            return localDueDate.ToString("yyyy/M/d", DisplayCulture.GregorianCurrent);
        }

        string time = localDueDate.Second == 0
            ? localDueDate.ToString("HH:mm", DisplayCulture.GregorianCurrent)
            : localDueDate.ToString("HH:mm:ss", DisplayCulture.GregorianCurrent);

        if (localDueDate.Date == today)
        {
            return _localizationService.Format("Todo.Due.TodayAt", time);
        }

        if (localDueDate.Date == today.AddDays(1))
        {
            return _localizationService.Format("Todo.Due.TomorrowAt", time);
        }

        return localDueDate.Second == 0
            ? localDueDate.ToString("yyyy/M/d HH:mm", DisplayCulture.GregorianCurrent)
            : localDueDate.ToString("yyyy/M/d HH:mm:ss", DisplayCulture.GregorianCurrent);
    }

    private string NormalizeNotificationText(string? text)
    {
        string normalized = string.Join(
            " ",
            (text ?? string.Empty)
                .Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => !string.IsNullOrWhiteSpace(part)));

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return _localizationService.T("Todo.Reminder.Untitled");
        }

        const int maxLength = 48;
        return normalized.Length <= maxLength
            ? normalized
            : $"{normalized[..maxLength]}...";
    }

    private static bool TryGetReminderTrigger(
        TodoItem item,
        DateTimeOffset now,
        int defaultOffsetMinutes,
        bool allDayRemindersEnabled,
        int allDayReminderTimeMinutes,
        out ReminderTriggerKind triggerKind,
        out int? effectiveOffsetMinutes)
    {
        triggerKind = ReminderTriggerKind.Due;
        effectiveOffsetMinutes = null;

        if (item.IsCompleted || item.IsDeleted ||
            item.DueDate is not { } dueDate ||
            TodoRecurrenceService.IsDeferredOccurrence(item, now.ToLocalTime().Date))
        {
            return false;
        }

        if (TodoReminderOptions.IsReminderOff(item.ReminderOffsetMinutes))
        {
            return false;
        }

        if (item.SnoozedUntil is { } snoozedUntil)
        {
            triggerKind = ReminderTriggerKind.Snooze;
            return now >= snoozedUntil;
        }

        if (!item.HasDueTime)
        {
            if (!allDayRemindersEnabled)
            {
                return false;
            }

            int normalizedAllDayMinutes = SettingsService.NormalizeTodoAllDayReminderTimeMinutes(allDayReminderTimeMinutes);
            DateTimeOffset allDayReminderAt = ComputeAllDayReminderAt(
                dueDate,
                normalizedAllDayMinutes,
                item.ReminderOffsetMinutes,
                out int allDayKeyMinutes);
            effectiveOffsetMinutes = allDayKeyMinutes;
            return CanTriggerAllDayReminderNow(item, dueDate, allDayReminderAt, now);
        }

        int normalizedDefaultOffsetMinutes = SettingsService.NormalizeTodoReminderOffsetMinutes(defaultOffsetMinutes);
        effectiveOffsetMinutes = TodoReminderOptions.NormalizeOffsetMinutes(item.ReminderOffsetMinutes) ??
                                 normalizedDefaultOffsetMinutes;
        if (TodoReminderOptions.IsReminderOff(effectiveOffsetMinutes))
        {
            return false;
        }

        return ShouldNotifyDue(
            item,
            now,
            TimeSpan.FromMinutes(Math.Max(0, effectiveOffsetMinutes.Value)));
    }

    private static DateTimeOffset ComputeAllDayReminderAt(
        DateTimeOffset dueDate,
        int normalizedAllDayReminderTimeMinutes,
        int? itemReminderOffsetMinutes,
        out int effectiveKeyMinutes)
    {
        int explicitOffset = Math.Max(0, TodoReminderOptions.NormalizeOffsetMinutes(itemReminderOffsetMinutes) ?? 0);
        effectiveKeyMinutes = normalizedAllDayReminderTimeMinutes - explicitOffset;

        TimeZoneInfo localZone = TimeZoneInfo.Local;
        DateTime unspecifiedLocal = DateTime.SpecifyKind(
            dueDate.ToLocalTime().Date.AddMinutes(normalizedAllDayReminderTimeMinutes),
            DateTimeKind.Unspecified);
        if (localZone.IsInvalidTime(unspecifiedLocal))
        {
            unspecifiedLocal = unspecifiedLocal.AddHours(1);
        }

        TimeSpan offset = localZone.GetUtcOffset(unspecifiedLocal);
        DateTimeOffset baseTrigger = new DateTimeOffset(unspecifiedLocal, offset);
        return baseTrigger - TimeSpan.FromMinutes(explicitOffset);
    }

    private static bool CanTriggerAllDayReminderNow(
        TodoItem item,
        DateTimeOffset dueDate,
        DateTimeOffset reminderAt,
        DateTimeOffset now)
    {
        if (item.ReminderDismissedForDueDate is { } dismissedForDueDate &&
            DateTimeOffset.Equals(dismissedForDueDate, dueDate))
        {
            return false;
        }

        if (now < reminderAt)
        {
            return false;
        }

        if (now <= reminderAt + MissedReminderGrace)
        {
            return true;
        }

        return now.ToLocalTime().Date == reminderAt.ToLocalTime().Date &&
               item.CreatedAt <= reminderAt;
    }

    private static bool ShouldNotifyDue(TodoItem item, DateTimeOffset now, TimeSpan reminderOffset)
    {
        if (item.IsCompleted || item.IsDeleted ||
            item.DueDate is not { } dueDate ||
            TodoRecurrenceService.IsDeferredOccurrence(item, now.ToLocalTime().Date))
        {
            return false;
        }

        if (item.ReminderDismissedForDueDate is { } dismissedForDueDate &&
            DateTimeOffset.Equals(dismissedForDueDate, dueDate))
        {
            return false;
        }

        DateTimeOffset reminderAt = dueDate - reminderOffset;
        if (now < reminderAt)
        {
            return false;
        }

        return now <= dueDate + MissedReminderGrace;
    }

    private static string GetReminderKey(
        string widgetId,
        TodoItem item,
        ReminderTriggerKind triggerKind,
        int? effectiveOffsetMinutes)
    {
        string dueKey = item.DueDate?.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";
        string triggerKey = triggerKind == ReminderTriggerKind.Snooze
            ? item.SnoozedUntil?.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"
            : effectiveOffsetMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default";
        return $"{widgetId}:{item.Id}:{triggerKind}:{dueKey}:{triggerKey}";
    }

    private sealed record TodoReminderCandidate(
        string WidgetId,
        string WidgetName,
        TodoItem Item,
        string ReminderKey,
        ReminderTriggerKind TriggerKind,
        DateTimeOffset? DueDateAtSelection,
        DateTimeOffset? SnoozedUntilAtSelection);
}
