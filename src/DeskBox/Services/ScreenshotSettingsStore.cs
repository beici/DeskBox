using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Models;

namespace DeskBox.Services;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(
    typeof(ScreenshotSettings),
    TypeInfoPropertyName = "Settings")]
internal sealed partial class ScreenshotSettingsJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Per-feature settings store for the screenshot capture feature, cloned
/// from the PomodoroSettingsStore/MusicSettingsStore pilot line: owns
/// data/screenshot/settings.json and deliberately stays outside the frozen
/// AppSettings schema, so the feature adds no settings migration. The file
/// is a flat three-field snapshot with defaults on every property, so
/// future fields migrate by absence alone.
///
/// Write-path design (mirrors the pilots): the monitor lock is held only
/// for in-memory work; persistence runs on pool threads chained behind the
/// previous write so concurrent Updates reach the disk in mutation order.
/// The static <see cref="Changed"/> event lets the hotkey service refresh
/// its registration when the gesture or enable toggle changes.
/// </summary>
public sealed class ScreenshotSettingsStore
{
    internal const int DefaultHotkeyModifiers =
        (int)HotkeyModifierKeys.Control | (int)HotkeyModifierKeys.Alt;
    internal const int DefaultHotkeyKey = 0x53;

    /// <summary>All modifier bits the app recognizes (see HotkeyModifierKeys).</summary>
    private const int KnownModifierMask =
        (int)(HotkeyModifierKeys.Alt
            | HotkeyModifierKeys.Control
            | HotkeyModifierKeys.Shift
            | HotkeyModifierKeys.Windows);

    private readonly object _lock = new();
    private readonly string _storePath;
    private ScreenshotSettings? _cached;
    private int _cachedVersion = -1;
    private Task _writeChain = Task.CompletedTask;

    // Bumped by every committed mutation in ANY store instance; an instance
    // whose cached snapshot predates the current version reloads from disk.
    // Without this the settings section's instance and the hotkey service's
    // instance would each serve their first-read snapshot forever, and the
    // Changed-driven registration refresh would re-register a stale gesture.
    private static int s_dataVersion;

    public static event Action? Changed;

    public ScreenshotSettingsStore()
        : this(Path.Combine(
            DeskBoxDataPathService.Current.DataDirectory,
            "screenshot"))
    {
    }

    internal ScreenshotSettingsStore(string screenshotDataDirectory)
    {
        Directory.CreateDirectory(screenshotDataDirectory);
        _storePath = Path.Combine(screenshotDataDirectory, "settings.json");
    }

    internal string StorePath => _storePath;

    public ScreenshotSettings Load()
    {
        lock (_lock)
        {
            int version = Volatile.Read(ref s_dataVersion);
            if (_cached is null || _cachedVersion != version)
            {
                _cached = LoadFromDisk();
                _cachedVersion = version;
            }

            return Clone(_cached);
        }
    }

    public void Update(Action<ScreenshotSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_lock)
        {
            _cached ??= LoadFromDisk();
            update(_cached);
            Normalize(_cached);
            ScreenshotSettings snapshot = Clone(_cached);
            _cachedVersion = Interlocked.Increment(ref s_dataVersion);

            Task predecessor = _writeChain;
            _writeChain = Task.Run(async () =>
            {
                try
                {
                    await predecessor;
                    await PersistAsync(snapshot);
                    // Raised on the write chain so a reloading instance sees
                    // the persisted file, not the pre-write bytes.
                    OnChanged();
                }
                catch (Exception ex)
                {
                    App.Log($"[ScreenshotSettingsStore] Persist chain failed: {ex.Message}");
                }
            });
        }
    }

    internal void WaitForPendingPersist()
    {
        Task chain;
        lock (_lock)
        {
            chain = _writeChain;
        }

        chain.GetAwaiter().GetResult();
    }

    public async Task SaveAsync(ScreenshotSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ScreenshotSettings snapshot;
        lock (_lock)
        {
            _cached = Normalize(Clone(settings));
            snapshot = Clone(_cached);
            _cachedVersion = Interlocked.Increment(ref s_dataVersion);
        }

        await PersistAsync(snapshot);
        OnChanged();
    }

    private async Task PersistAsync(ScreenshotSettings snapshot)
    {
        try
        {
            await ResilientJsonStore.SaveAsync(
                _storePath,
                JsonSerializer.Serialize(snapshot, ScreenshotSettingsJsonContext.Default.Settings));
        }
        catch (Exception ex)
        {
            App.Log($"[ScreenshotSettingsStore] Failed to persist '{_storePath}': {ex.Message}");
        }
    }

    private ScreenshotSettings LoadFromDisk()
    {
        if (File.Exists(_storePath))
        {
            try
            {
                return Normalize(JsonSerializer.Deserialize(
                    File.ReadAllText(_storePath),
                    ScreenshotSettingsJsonContext.Default.Settings));
            }
            catch (Exception ex)
            {
                App.Log($"[ScreenshotSettingsStore] Primary load failed, trying backup: {ex.Message}");
            }

            string backupPath = ResilientJsonStore.GetBackupPath(_storePath);
            if (File.Exists(backupPath))
            {
                try
                {
                    return Normalize(JsonSerializer.Deserialize(
                        File.ReadAllText(backupPath),
                        ScreenshotSettingsJsonContext.Default.Settings));
                }
                catch (Exception ex)
                {
                    App.Log($"[ScreenshotSettingsStore] Backup load failed, using defaults: {ex.Message}");
                }
            }
        }

        return new ScreenshotSettings();
    }

    /// <summary>
    /// Masks unknown modifier bits off a hand-edited file; deep gesture
    /// validation (reserved chords, risky combos) happens at registration
    /// time in the hotkey service, which falls back to defaults + log.
    /// </summary>
    internal static ScreenshotSettings Normalize(ScreenshotSettings? settings)
    {
        settings ??= new ScreenshotSettings();
        settings.HotkeyModifiers &= KnownModifierMask;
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
                App.Log($"[ScreenshotSettingsStore] Changed handler failed: {ex.Message}");
            }
        }
    }

    private static ScreenshotSettings Clone(ScreenshotSettings settings) => new()
    {
        HotkeyEnabled = settings.HotkeyEnabled,
        HotkeyModifiers = settings.HotkeyModifiers,
        HotkeyKey = settings.HotkeyKey,
    };
}
