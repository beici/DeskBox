using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Models;

namespace DeskBox.Services;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(
    typeof(PomodoroWidgetSettings),
    TypeInfoPropertyName = "Settings")]
internal sealed partial class PomodoroSettingsJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Per-kind settings store for the Pomodoro feature, cloned from the
/// MusicSettingsStore stage-2 pilot: owns data/pomodoro/settings.json and
/// deliberately stays outside the frozen AppSettings schema, so the widget
/// adds no settings migration. The file is a flat six-field snapshot with
/// defaults on every property, so future fields migrate by absence alone and
/// no schema version marker is required.
///
/// Updates work on independent drafts; pending snapshots are shared by path
/// under the queue lock so concurrent instances build on the latest edit.
/// Persistence runs on pool threads in enqueue order. The static chain lets
/// shutdown drain writes from private per-surface instances. Failed drafts
/// retire without becoming the committed cache. Public loads expose only
/// committed state so a success notification cannot apply a later draft.
///
/// Deviation from the music pilot: pomodoro settings must refresh a live
/// running timer, so every successful mutation raises the static
/// <see cref="Changed"/> event. Widget view models own private store
/// instances, so the notification is process-wide rather than per-instance.
/// </summary>
public sealed class PomodoroSettingsStore
{
    internal const int MinRoundCount = 1;
    internal const int MaxRoundCount = 12;
    internal const int MinFocusMinutes = 1;
    internal const int MaxFocusMinutes = 120;
    internal const int MinBreakMinutes = 1;
    internal const int MaxBreakMinutes = 60;

    /// <summary>
    /// Per-field clamp helpers (the bupocc PomodoroSettingsPolicy surface,
    /// relocated onto this store): the settings section NumberBoxes validate
    /// input against the same bounds the state machine enforces.
    /// </summary>
    internal static int NormalizeRoundCount(int value) =>
        Math.Clamp(value, MinRoundCount, MaxRoundCount);
    internal static int NormalizeFocusMinutes(int value) =>
        Math.Clamp(value, MinFocusMinutes, MaxFocusMinutes);
    internal static int NormalizeShortBreakMinutes(int value) =>
        Math.Clamp(value, MinBreakMinutes, MaxBreakMinutes);
    internal static int NormalizeLongBreakMinutes(int value) =>
        Math.Clamp(value, MinBreakMinutes, MaxBreakMinutes);

    private readonly string _storePath;
    private PomodoroWidgetSettings? _cached;
    private int _cachedVersion = -1;

    // Cache reads, draft creation and queue publication use the same lock.
    // Pending snapshots never replace the instance's committed cache.
    private static readonly object s_chainLock = new();
    private static Task s_writeChain = Task.CompletedTask;
    private static readonly Dictionary<string, PomodoroWidgetSettings> s_pendingSnapshots =
        new(StringComparer.OrdinalIgnoreCase);

    // Bumped by every committed mutation in ANY store instance; an instance
    // whose cached snapshot predates the current version reloads from disk.
    // This is what makes the static Changed event usable across the separate
    // production instances (settings section, widget view models, window):
    // without it each instance would serve its first-read snapshot forever.
    private static int s_dataVersion;

    /// <summary>
    /// Raised after any store instance commits a mutation (settings section
    /// save or programmatic update) so running pomodoro widgets can re-read
    /// their timings. Handlers run on the persistence queue and must marshal
    /// themselves; a throwing handler is logged and does not break others.
    /// </summary>
    public static event Action? Changed;

    public PomodoroSettingsStore()
        : this(Path.Combine(
            DeskBoxDataPathService.Current.DataDirectory,
            "pomodoro"))
    {
    }

    internal PomodoroSettingsStore(string pomodoroDataDirectory)
    {
        Directory.CreateDirectory(pomodoroDataDirectory);
        _storePath = Path.GetFullPath(Path.Combine(pomodoroDataDirectory, "settings.json"));
    }

    internal string StorePath => _storePath;

    /// <summary>
    /// Synchronous load from the in-memory cache; the first call reads the
    /// tiny settings file from disk. Safe from UI property setters — the
    /// lock covers only memory work and the initial sequential read.
    /// </summary>
    public PomodoroWidgetSettings Load()
    {
        lock (s_chainLock)
        {
            return Clone(GetCommittedSnapshotLocked());
        }
    }

    /// <summary>
    /// Publishes an independent pending snapshot synchronously, persists on
    /// the shared write chain, and raises <see cref="Changed"/> once durable.
    /// </summary>
    public void Update(Action<PomodoroWidgetSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (s_chainLock)
        {
            PomodoroWidgetSettings draft = Clone(GetDraftSnapshotLocked());
            update(draft);
            // A throwing delegate cannot mutate either the cache or another
            // pending edit. Clone again so a retained draft cannot alter I/O.
            EnqueuePersistLocked(Clone(Normalize(draft)));
        }
    }

    /// <summary>
    /// Reloads the cached snapshot when it predates the current shared
    /// version. The version is advanced (see <see cref="SaveAsync"/> and the
    /// Update write chain) only AFTER a snapshot reaches the disk, so a
    /// version always describes the file's state and a load inside a write
    /// window can never stamp a version newer than the bytes it read.
    /// </summary>
    private PomodoroWidgetSettings GetCommittedSnapshotLocked()
    {
        int version = Volatile.Read(ref s_dataVersion);
        if (_cached is null || _cachedVersion != version)
        {
            _cached = LoadFromDisk();
            _cachedVersion = version;
        }
        return _cached!;
    }

    private PomodoroWidgetSettings GetDraftSnapshotLocked() =>
        s_pendingSnapshots.TryGetValue(_storePath, out PomodoroWidgetSettings? pending)
            ? pending
            : GetCommittedSnapshotLocked();

    /// <summary>
    /// Blocks until every write enqueued so far — by any store instance —
    /// has finished; test-only convenience with the same non-deadlock
    /// guarantees as the music store: the chain runs on pool threads
    /// (Task.Run), so a caller on any thread waits without deadlock, and it
    /// never faults, so this rethrows nothing.
    /// </summary>
    internal void WaitForPendingPersist()
    {
        Task chain;
        lock (s_chainLock)
        {
            chain = s_writeChain;
        }

        chain.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Shutdown settings-flush entry point: drains the shared chain without
    /// any store instance in hand. The production writers are per-surface
    /// instances the shutdown sequence has no reference to, so this static
    /// drain is what makes the last settings write survive exit. Same
    /// non-deadlock guarantee as <see cref="WaitForPendingPersist"/>.
    /// </summary>
    internal static void WaitForAllPendingPersists()
    {
        Task chain;
        lock (s_chainLock)
        {
            chain = s_writeChain;
        }

        chain.GetAwaiter().GetResult();
    }

    public async Task<bool> SaveAsync(PomodoroWidgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Task<bool> link;
        lock (s_chainLock)
        {
            link = EnqueuePersistLocked(Normalize(Clone(settings)));
        }

        return await link;
    }

    private Task<bool> EnqueuePersistLocked(PomodoroWidgetSettings snapshot)
    {
        s_pendingSnapshots[_storePath] = snapshot;
        Task predecessor = s_writeChain;
        Task<bool> link = Task.Run(async () =>
        {
            bool persisted = false;
            try
            {
                await predecessor;
                await PersistAsync(snapshot);
                persisted = true;
            }
            catch (Exception ex)
            {
                App.Log($"[PomodoroSettingsStore] Persist chain failed: {ex.Message}");
            }
            finally
            {
                lock (s_chainLock)
                {
                    if (persisted)
                    {
                        Interlocked.Increment(ref s_dataVersion);
                    }

                    // Earlier completions must leave newer queued drafts intact.
                    if (s_pendingSnapshots.TryGetValue(_storePath, out var pending) &&
                        ReferenceEquals(pending, snapshot))
                    {
                        s_pendingSnapshots.Remove(_storePath);
                    }
                }
            }

            if (persisted)
            {
                OnChanged();
            }
            return persisted;
        });
        s_writeChain = link;
        return link;
    }

    private async Task PersistAsync(PomodoroWidgetSettings snapshot)
    {
        try
        {
            await ResilientJsonStore.SaveAsync(
                _storePath,
                JsonSerializer.Serialize(snapshot, PomodoroSettingsJsonContext.Default.Settings));
        }
        catch (Exception ex)
        {
            // Logged then rethrown: the version bump and Changed event that
            // follow this write in the chain link must only run for a
            // snapshot that actually reached the disk.
            App.Log($"[PomodoroSettingsStore] Failed to persist '{_storePath}': {ex.Message}");
            throw;
        }
    }

    private PomodoroWidgetSettings LoadFromDisk()
    {
        if (File.Exists(_storePath))
        {
            try
            {
                return Normalize(JsonSerializer.Deserialize(
                    File.ReadAllText(_storePath),
                    PomodoroSettingsJsonContext.Default.Settings));
            }
            catch (Exception ex)
            {
                App.Log($"[PomodoroSettingsStore] Primary load failed, trying backup: {ex.Message}");
            }

            string backupPath = ResilientJsonStore.GetBackupPath(_storePath);
            if (File.Exists(backupPath))
            {
                try
                {
                    return Normalize(JsonSerializer.Deserialize(
                        File.ReadAllText(backupPath),
                        PomodoroSettingsJsonContext.Default.Settings));
                }
                catch (Exception ex)
                {
                    App.Log($"[PomodoroSettingsStore] Backup load failed, using defaults: {ex.Message}");
                }
            }
        }

        return new PomodoroWidgetSettings();
    }

    /// <summary>
    /// Clamps every field to the bounds enforced by the timer state machine
    /// (rounds 1-12, focus 1-120, breaks 1-60) so a hand-edited file can
    /// never produce an unusable timer.
    /// </summary>
    internal static PomodoroWidgetSettings Normalize(PomodoroWidgetSettings? settings)
    {
        settings ??= new PomodoroWidgetSettings();
        settings.RoundCount = Math.Clamp(
            settings.RoundCount,
            MinRoundCount,
            MaxRoundCount);
        settings.FocusMinutes = Math.Clamp(
            settings.FocusMinutes,
            MinFocusMinutes,
            MaxFocusMinutes);
        settings.ShortBreakMinutes = Math.Clamp(
            settings.ShortBreakMinutes,
            MinBreakMinutes,
            MaxBreakMinutes);
        settings.LongBreakMinutes = Math.Clamp(
            settings.LongBreakMinutes,
            MinBreakMinutes,
            MaxBreakMinutes);
        return settings;
    }

    private static void OnChanged()
    {
        Action? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (Action handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                App.Log($"[PomodoroSettingsStore] Changed handler failed: {ex.Message}");
            }
        }
    }

    private static PomodoroWidgetSettings Clone(PomodoroWidgetSettings settings) => new()
    {
        RoundCount = settings.RoundCount,
        FocusMinutes = settings.FocusMinutes,
        ShortBreakMinutes = settings.ShortBreakMinutes,
        LongBreakMinutes = settings.LongBreakMinutes,
        CompletionSoundEnabled = settings.CompletionSoundEnabled,
        CompletionNotificationEnabled = settings.CompletionNotificationEnabled,
    };
}
