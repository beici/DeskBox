using System.Text.Json;
using DeskBox.Contracts;
using DeskBox.Models;
using DeskBox.Services;
using DeskBox.Views.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DeskBox.Views.SettingsSections;

/// <summary>Edits screenshot preferences through the resident process's settings and hotkey ports.</summary>
public sealed partial class ScreenshotSettingsSection : UserControl, ISettingsPendingSaveParticipant
{
    private ISettingsFeatureStoreActions? _featureStores;
    private ISettingsHotkeyActions? _hotkeyActions;
    private LocalizationService? _localization;
    private ScreenshotSettings _draft = new();
    private ScreenshotHotkeyRuntimeState? _runtimeState;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _isLoading = true;
    private bool _isDirty;
    private long _editVersion;
    private long _refreshVersion;

    public ScreenshotSettingsSection()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void Configure(ISettingsFeatureStoreActions featureStores, ISettingsHotkeyActions hotkeyActions,
        LocalizationService localization)
    {
        _featureStores = featureStores;
        _hotkeyActions = hotkeyActions;
        _localization = localization;
    }

    private LocalizationService Localization => _localization ?? App.Current.LocalizationService;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hotkeyActions is not null)
        {
            _hotkeyActions.RegistrationChanged -= OnRegistrationChanged;
            _hotkeyActions.RegistrationChanged += OnRegistrationChanged;
        }
        RefreshFromSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _refreshVersion++;
        if (_hotkeyActions is not null) _hotkeyActions.RegistrationChanged -= OnRegistrationChanged;
    }

    private void OnRegistrationChanged() => DispatcherQueue.TryEnqueue(RefreshFromSettings);

    public void RefreshFromSettings() => _ = RefreshFromSettingsAsync();

    private async Task RefreshFromSettingsAsync()
    {
        if (_featureStores is null || _hotkeyActions is null) return;
        long refreshVersion = ++_refreshVersion;
        long editVersion = _editVersion;
        try
        {
            string json = await _featureStores.GetSnapshotAsync("screenshot");
            ScreenshotHotkeyRuntimeState? runtime = await _hotkeyActions.GetScreenshotRuntimeStateAsync();
            if (refreshVersion != _refreshVersion) return;
            if (!_isDirty && editVersion == _editVersion)
                _draft = JsonSerializer.Deserialize(json, ScreenshotSettingsJsonContext.Default.Settings) ?? new();
            _runtimeState = runtime;
            ApplyDraftToControls();
        }
        catch (Exception ex)
        {
            App.Log($"[ScreenshotSettings] Refresh failed: {ex}");
            PersistenceStatus.IsOpen = true;
        }
    }

    private void ApplyDraftToControls()
    {
        _isLoading = true;
        try
        {
            bool available = _runtimeState is not null;
            ScreenshotHotkeyToggle.IsEnabled = available;
            ScreenshotHotkeyCaptureButton.IsEnabled = _draft.HotkeyEnabled && available;
            ResetScreenshotHotkeyButton.IsEnabled = _draft.HotkeyEnabled && available;
            ScreenshotHotkeyToggle.IsOn = _draft.HotkeyEnabled;
            ScreenshotHotkeyCaptureButton.Content = GlobalHotkeyService.FormatGesture(
                GlobalHotkeyService.NormalizeGesture(_draft.HotkeyModifiers, _draft.HotkeyKey), Localization);
            ScreenshotHotkeyStatusText.Text = Localization.T(!_draft.HotkeyEnabled || !available
                ? "Settings.Screenshot.Hotkey.Status.Disabled"
                : _runtimeState!.IsRegistered
                    ? "Settings.Screenshot.Hotkey.Status.Active"
                    : "Settings.Screenshot.Hotkey.Status.Failed");
            PersistenceStatus.Title = Localization.T("Settings.Persistence.SaveFailedTitle");
            PersistenceStatus.Message = Localization.T("Settings.Persistence.SaveFailedBody");
        }
        finally { _isLoading = false; }
    }

    private async void ScreenshotHotkeyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _draft.HotkeyEnabled = ScreenshotHotkeyToggle.IsOn;
        _isDirty = true;
        _editVersion++;
        ApplyDraftToControls();
        await SaveDraftAsync();
    }

    public Task<bool> FlushPendingSavesAsync() => SaveDraftAsync();

    private async Task<bool> SaveDraftAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            if (!_isDirty) return true;
            if (_featureStores is null) return false;
            long version = _editVersion;
            bool saved = await _featureStores.SaveSnapshotAsync("screenshot",
                JsonSerializer.Serialize(_draft, ScreenshotSettingsJsonContext.Default.Settings));
            if (saved)
            {
                if (version == _editVersion) _isDirty = false;
                _hotkeyActions?.RefreshScreenshotRegistration();
            }
            PersistenceStatus.IsOpen = !saved;
            if (saved) await RefreshFromSettingsAsync();
            return saved && !_isDirty;
        }
        catch (Exception ex)
        {
            App.Log($"[ScreenshotSettings] Save failed; draft retained: {ex}");
            PersistenceStatus.IsOpen = true;
            return false;
        }
        finally { _saveGate.Release(); }
    }

    private async void ScreenshotHotkeyCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || _hotkeyActions is null || _runtimeState is null) return;
        try
        {
            var defaultActivation = GlobalHotkeyActivation.FromChord(new GlobalHotkeyGesture(
                (HotkeyModifierKeys)ScreenshotSettingsStore.DefaultHotkeyModifiers,
                ScreenshotSettingsStore.DefaultHotkeyKey));
            HotkeyRecorderDialog.Preset[] presets =
                [new(GlobalHotkeyService.FormatGesture(defaultActivation.Gesture, Localization), defaultActivation)];
            var dialog = new HotkeyRecorderDialog(XamlRoot, Localization, _hotkeyActions,
                HotkeyRecorderDialog.Scope.Screenshot, GlobalHotkeyActivation.FromChord(
                    GlobalHotkeyService.NormalizeGesture(_draft.HotkeyModifiers, _draft.HotkeyKey)),
                presets, ApplyHotkeyFromRecorderAsync, GetHotkeyRecorderConflict);
            await dialog.ShowAsync();
        }
        catch (Exception ex) { App.Log($"[ScreenshotSettings] Recorder failed: {ex}"); }
    }

    private async Task<string?> ApplyHotkeyFromRecorderAsync(GlobalHotkeyActivation activation)
    {
        if (_hotkeyActions is null) return Localization.T("Settings.Screenshot.Hotkey.Status.Failed");
        try
        {
            (bool applied, string? error) = await _hotkeyActions.TryApplyScreenshotActivationAsync(activation);
            if (!applied) return error ?? Localization.T("Settings.Screenshot.Hotkey.Status.Failed");
            _draft.HotkeyModifiers = (int)activation.Gesture.Modifiers;
            _draft.HotkeyKey = activation.Gesture.VirtualKey;
            _editVersion++;
            ApplyDraftToControls();
            await RefreshFromSettingsAsync();
            return null;
        }
        catch (Exception ex)
        {
            App.Log($"[ScreenshotSettings] Apply hotkey failed: {ex}");
            return Localization.T("Settings.Screenshot.Hotkey.Status.Failed");
        }
    }

    private string? GetHotkeyRecorderConflict(GlobalHotkeyActivation activation)
    {
        GlobalHotkeyActivation? main = _hotkeyActions?.GetRuntimeState()?.CurrentActivation;
        return main is { Kind: HotkeyActivationKind.Chord } chord &&
            activation.Kind == HotkeyActivationKind.Chord && chord.Gesture.Equals(activation.Gesture)
            ? Localization.T("Settings.Screenshot.Hotkey.Status.GlobalHotkeyConflict") : null;
    }

    private async void ResetScreenshotHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        string? error = await ApplyHotkeyFromRecorderAsync(GlobalHotkeyActivation.FromChord(new GlobalHotkeyGesture(
            (HotkeyModifierKeys)ScreenshotSettingsStore.DefaultHotkeyModifiers,
            ScreenshotSettingsStore.DefaultHotkeyKey)));
        PersistenceStatus.IsOpen = error is not null;
        if (error is not null) PersistenceStatus.Message = error;
    }
}
