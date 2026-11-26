namespace DeskBox.Services;

using DeskBox.Contracts;
using DeskBox.Models;

/// <summary>
/// In-process default of <see cref="ISettingsHotkeyActions"/>: a thin wrapper
/// over the App-owned hotkey services, used while the settings UI still runs
/// inside the main process. The services may legitimately be null in headless
/// hosts; every member degrades exactly like the previous inline null checks.
/// </summary>
public sealed class InProcessSettingsHotkeyActions : ISettingsHotkeyActions
{
    private readonly GlobalHotkeyService? _hotkeyService;
    private readonly SearchHotkeyService? _searchHotkeyService;
    private readonly Func<SearchHotkeyService?>? _searchHotkeyProvider;
    private readonly Func<ClipboardHotkeyService?>? _clipboardHotkeyProvider;
    private readonly Action? _onClipboardRuntimeReconcile;
    private readonly DesktopDoubleClickActivationService? _doubleClickService;
    private readonly SettingsService _settingsService;
    private readonly ScreenshotHotkeyService? _screenshotHotkeyService;
    private readonly ScreenshotSettingsStore _screenshotSettingsStore;

    public InProcessSettingsHotkeyActions(
        GlobalHotkeyService? hotkeyService,
        SearchHotkeyService? searchHotkeyService,
        DesktopDoubleClickActivationService? doubleClickService,
        SettingsService settingsService,
        Func<SearchHotkeyService?>? searchHotkeyProvider = null,
        Func<ClipboardHotkeyService?>? clipboardHotkeyProvider = null,
        Action? onClipboardRuntimeReconcile = null,
        ScreenshotHotkeyService? screenshotHotkeyService = null,
        ScreenshotSettingsStore? screenshotSettingsStore = null)
    {
        _hotkeyService = hotkeyService;
        _searchHotkeyService = searchHotkeyService;
        _searchHotkeyProvider = searchHotkeyProvider;
        _clipboardHotkeyProvider = clipboardHotkeyProvider;
        _onClipboardRuntimeReconcile = onClipboardRuntimeReconcile;
        _doubleClickService = doubleClickService;
        _settingsService = settingsService;
        _screenshotHotkeyService = screenshotHotkeyService;
        _screenshotSettingsStore = screenshotSettingsStore ?? new ScreenshotSettingsStore();
        if (_screenshotHotkeyService is not null)
            _screenshotHotkeyService.RegistrationChanged += OnRegistrationChanged;
        // Subscribed eagerly for the facade's lifetime: the settings window
        // is the only consumer and outlives every registration change, so
        // per-subscriber bookkeeping would only add removal races.
        if (_hotkeyService is not null)
        {
            _hotkeyService.RegistrationChanged += OnRegistrationChanged;
        }
    }

    public event Action? RegistrationChanged;

    internal void NotifyRegistrationChanged() => RegistrationChanged?.Invoke();

    private void OnRegistrationChanged() => RegistrationChanged?.Invoke();

    /// <summary>
    /// Live resolution (batch R10): the router is constructed at MAIN boot,
    /// when the search feature is usually still disabled and the service
    /// does not exist yet (it is created lazily at first enable). The
    /// constructor snapshot was null forever in that state, and every
    /// search-hotkey command silently no-opped — the settings page showed
    /// "hotkey failed / combination in use" for a key nobody held.
    /// </summary>
    private SearchHotkeyService? SearchHotkey =>
        _searchHotkeyProvider?.Invoke() ?? _searchHotkeyService;

    private ClipboardHotkeyService? ClipboardHotkey =>
        _clipboardHotkeyProvider?.Invoke();

    public Task<bool> IsSearchHotkeyRegisteredAsync() =>
        Task.FromResult(SearchHotkey?.IsRegistered == true);

    public void SetSearchHotkeyEnabled(bool enabled) =>
        SearchHotkey?.SetEnabled(enabled);

    public bool TryApplySearchHotkeyGesture(GlobalHotkeyGesture gesture, out string? error)
    {
        if (SearchHotkey is not { } search)
        {
            error = "search hotkey service unavailable";
            return false;
        }

        return search.TryApplyGesture(gesture, out error);
    }

    public bool TryApplySearchHotkeyActivation(GlobalHotkeyActivation activation, out string? error)
    {
        if (SearchHotkey is not { } search)
        {
            error = "search hotkey service unavailable";
            return false;
        }

        return search.TryApplyActivation(activation, out error);
    }

    public void RefreshSearchHotkeyRegistration() =>
        SearchHotkey?.RefreshRegistration();

    public Task<bool> IsClipboardHotkeyRegisteredAsync() =>
        Task.FromResult(ClipboardHotkey?.IsRegistered == true);

    public void SetClipboardHotkeyEnabled(bool enabled)
    {
        if (ClipboardHotkey is { } clipboard)
        {
            clipboard.SetEnabled(enabled);
        }
        else
        {
            _settingsService.Settings.Clipboard.ClipboardHotkeyEnabled = enabled;
            _settingsService.SaveDebounced();
        }

        _onClipboardRuntimeReconcile?.Invoke();
    }

    public bool TryApplyClipboardHotkeyActivation(GlobalHotkeyActivation activation, out string? error)
    {
        if (ClipboardHotkey is not { } clipboard)
        {
            error = null;
            _settingsService.Settings.Clipboard.ClipboardHotkeyActivationKind = activation.Kind;
            _settingsService.Settings.Clipboard.ClipboardHotkeyModifiers = (int)activation.Gesture.Modifiers;
            _settingsService.Settings.Clipboard.ClipboardHotkeyKey = activation.Gesture.VirtualKey;
            _settingsService.SaveDebounced();
            return true;
        }

        return clipboard.TryApplyActivation(activation, out error);
    }

    public void RefreshClipboardHotkeyRegistration()
    {
        _onClipboardRuntimeReconcile?.Invoke();
        ClipboardHotkey?.RefreshRegistration();
    }

    public Task<ScreenshotHotkeyRuntimeState?> GetScreenshotRuntimeStateAsync()
    {
        if (_screenshotHotkeyService is null) return Task.FromResult<ScreenshotHotkeyRuntimeState?>(null);
        ScreenshotSettings settings = _screenshotSettingsStore.Load();
        GlobalHotkeyGesture gesture = GlobalHotkeyService.NormalizeGesture(settings.HotkeyModifiers, settings.HotkeyKey);
        return Task.FromResult<ScreenshotHotkeyRuntimeState?>(new ScreenshotHotkeyRuntimeState(
            _screenshotHotkeyService?.IsRegistered == true,
            GlobalHotkeyService.FormatGesture(gesture, new LocalizationService(_settingsService)),
            new GlobalHotkeyActivation(HotkeyActivationKind.Chord, gesture)));
    }

    public async Task<(bool Applied, string? Error)> TryApplyScreenshotActivationAsync(GlobalHotkeyActivation activation)
    {
        if (activation.Kind != HotkeyActivationKind.Chord || !GlobalHotkeyService.IsValidGesture(activation.Gesture))
            return (false, "screenshot hotkey requires a valid chord");
        if (_screenshotHotkeyService is not null)
        {
            bool applied = _screenshotHotkeyService.TryApplyGesture(activation.Gesture, out string? error);
            if (!applied) return (false, error);
            bool saved = await _screenshotSettingsStore.SaveAsync(_screenshotSettingsStore.Load());
            return (saved, saved ? null : "screenshot hotkey settings could not be saved");
        }
        _screenshotSettingsStore.Update(settings =>
        {
            settings.HotkeyModifiers = (int)activation.Gesture.Modifiers;
            settings.HotkeyKey = activation.Gesture.VirtualKey;
        });
        bool persisted = await _screenshotSettingsStore.SaveAsync(_screenshotSettingsStore.Load());
        return (persisted, persisted ? null : "screenshot hotkey settings could not be saved");
    }

    public bool ResetScreenshotToDefault(out string? error)
    {
        var gesture = new GlobalHotkeyGesture((HotkeyModifierKeys)ScreenshotSettingsStore.DefaultHotkeyModifiers,
            ScreenshotSettingsStore.DefaultHotkeyKey);
        if (_screenshotHotkeyService is not null) return _screenshotHotkeyService.TryApplyGesture(gesture, out error);
        _screenshotSettingsStore.Update(settings =>
        {
            settings.HotkeyModifiers = ScreenshotSettingsStore.DefaultHotkeyModifiers;
            settings.HotkeyKey = ScreenshotSettingsStore.DefaultHotkeyKey;
        });
        error = null;
        return true;
    }

    public void SetScreenshotEnabled(bool enabled)
    {
        if (_screenshotHotkeyService is not null) _screenshotHotkeyService.SetEnabled(enabled);
        else _screenshotSettingsStore.Update(settings => settings.HotkeyEnabled = enabled);
    }

    public void RefreshScreenshotRegistration() => _screenshotHotkeyService?.RefreshRegistration();

    public GlobalHotkeyRuntimeState? GetRuntimeState()
    {
        if (_hotkeyService is not { } hotkey)
        {
            return null;
        }

        return new GlobalHotkeyRuntimeState(
            hotkey.IsRegistered,
            hotkey.LastError,
            hotkey.CurrentGestureText,
            hotkey.CurrentActivation);
    }

    public bool TryApplyActivation(GlobalHotkeyActivation activation, out string? applyError)
    {
        if (_hotkeyService is not { } hotkey)
        {
            applyError = null;
            return false;
        }

        return hotkey.TryApplyActivation(activation, out applyError);
    }

    public bool ResetToDefault(out string? error)
    {
        if (_hotkeyService is not { } hotkey)
        {
            error = null;
            return false;
        }

        return hotkey.ResetToDefault(out error);
    }

    public void RefreshRegistration() => _hotkeyService?.RefreshRegistration();

    public void SetEnabled(bool enabled) => _hotkeyService?.SetEnabled(enabled);

    // IsGestureOwnedBySearchHotkey/ByMainHotkey left the interface with
    // their round trips (deep review R13-3): both are settings-mirror
    // computations the settings host now performs locally.

    public DesktopDoubleClickToggleResult TrySetDesktopDoubleClickEnabled(bool enabled)
    {
        if (_doubleClickService is not { } service)
        {
            // Same fallback the settings window used inline: without the
            // live service the preference is only persisted.
            _settingsService.Settings.DesktopDoubleClickEnabled = enabled;
            _settingsService.SaveDebounced();
            return new DesktopDoubleClickToggleResult(Applied: true, ErrorCode: 0);
        }

        bool applied = service.TrySetEnabled(enabled, out int errorCode);
        return new DesktopDoubleClickToggleResult(applied, errorCode);
    }

    public void SuspendHotkeysForRecording()
    {
        _hotkeyService?.SuspendForRecording();
        SearchHotkey?.SuspendForRecording();
        ClipboardHotkey?.SuspendForRecording();
        _screenshotHotkeyService?.SuspendForRecording();
    }

    public void ResumeHotkeysAfterRecording()
    {
        _screenshotHotkeyService?.ResumeAfterRecording();
        ClipboardHotkey?.ResumeAfterRecording();
        SearchHotkey?.ResumeAfterRecording();
        _hotkeyService?.ResumeAfterRecording();
    }
}
