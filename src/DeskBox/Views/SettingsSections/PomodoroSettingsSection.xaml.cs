using DeskBox.Contracts;
using System.Text.Json;
using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DeskBox.Views.SettingsSections;

/// <summary>Edits a draft; the main process owns durable per-feature settings.</summary>
public sealed partial class PomodoroSettingsSection : UserControl, ISettingsPendingSaveParticipant
{
    private ISettingsFeatureStoreActions? _featureStores;
    private LocalizationService? _localization;
    private PomodoroWidgetSettings _draft = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _isLoading = true;
    private bool _isDirty;
    private long _editVersion;

    public void Configure(ISettingsFeatureStoreActions featureStores, LocalizationService localization)
    {
        _featureStores = featureStores;
        _localization = localization;
    }

    public PomodoroSettingsSection()
    {
        InitializeComponent();
        ApplyNumberBoxRanges();
        Loaded += OnLoaded;
    }

    private LocalizationService Localization => _localization ?? App.Current.LocalizationService;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshFromSettings();
    }

    private void ApplyNumberBoxRanges()
    {
        RoundCountNumberBox.Minimum = PomodoroSettingsStore.MinRoundCount;
        RoundCountNumberBox.Maximum = PomodoroSettingsStore.MaxRoundCount;
        FocusMinutesNumberBox.Minimum = PomodoroSettingsStore.MinFocusMinutes;
        FocusMinutesNumberBox.Maximum = PomodoroSettingsStore.MaxFocusMinutes;
        ShortBreakMinutesNumberBox.Minimum = PomodoroSettingsStore.MinBreakMinutes;
        ShortBreakMinutesNumberBox.Maximum = PomodoroSettingsStore.MaxBreakMinutes;
        LongBreakMinutesNumberBox.Minimum = PomodoroSettingsStore.MinBreakMinutes;
        LongBreakMinutesNumberBox.Maximum = PomodoroSettingsStore.MaxBreakMinutes;
    }

    /// <summary>
    /// 重新读取当前设置,并同步页面中的数值、摘要与无障碍文本。
    /// </summary>
    public void RefreshFromSettings() => _ = RefreshFromSettingsAsync();

    private async Task RefreshFromSettingsAsync()
    {
        if (_featureStores is null) return;
        try
        {
            if (!_isDirty)
            {
                long version = _editVersion;
                string json = await _featureStores.GetSnapshotAsync("pomodoro");
                if (_isDirty || version != _editVersion) return;
                _draft = JsonSerializer.Deserialize(json, PomodoroSettingsJsonContext.Default.Settings) ?? new();
            }
            ApplyDraftToControls();
        }
        catch (Exception ex)
        {
            App.Log($"[PomodoroSettings] Refresh failed: {ex}");
            PersistenceStatus.IsOpen = true;
        }
    }

    private void ApplyDraftToControls()
    {
        PomodoroWidgetSettings settings = _draft;
        _isLoading = true;
        try
        {
            RoundCountNumberBox.Value =
                PomodoroSettingsStore.NormalizeRoundCount(settings.RoundCount);
            FocusMinutesNumberBox.Value =
                PomodoroSettingsStore.NormalizeFocusMinutes(settings.FocusMinutes);
            ShortBreakMinutesNumberBox.Value =
                PomodoroSettingsStore.NormalizeShortBreakMinutes(
                    settings.ShortBreakMinutes);
            LongBreakMinutesNumberBox.Value =
                PomodoroSettingsStore.NormalizeLongBreakMinutes(
                    settings.LongBreakMinutes);
            CompletionSoundToggle.IsOn =
                settings.CompletionSoundEnabled;
            CompletionNotificationToggle.IsOn =
                settings.CompletionNotificationEnabled;
        }
        finally
        {
            _isLoading = false;
        }

        RefreshLocalizedContent();
    }

    private void RefreshLocalizedContent()
    {
        PersistenceStatus.Title = Localization.T("Settings.Persistence.SaveFailedTitle");
        PersistenceStatus.Message = Localization.T("Settings.Persistence.SaveFailedBody");
        AutomationProperties.SetName(
            RoundCountNumberBox,
            Localization.T("Settings.Pomodoro.RoundCount.Title"));
        AutomationProperties.SetHelpText(
            RoundCountNumberBox,
            Localization.T("Settings.Pomodoro.RoundCount.Description"));
        AutomationProperties.SetName(
            FocusMinutesNumberBox,
            Localization.T("Settings.Pomodoro.FocusMinutes.Title"));
        AutomationProperties.SetHelpText(
            FocusMinutesNumberBox,
            Localization.T("Settings.Pomodoro.FocusMinutes.Description"));
        AutomationProperties.SetName(
            ShortBreakMinutesNumberBox,
            Localization.T("Settings.Pomodoro.ShortBreakMinutes.Title"));
        AutomationProperties.SetHelpText(
            ShortBreakMinutesNumberBox,
            Localization.T("Settings.Pomodoro.ShortBreakMinutes.Description"));
        AutomationProperties.SetName(
            LongBreakMinutesNumberBox,
            Localization.T("Settings.Pomodoro.LongBreakMinutes.Title"));
        AutomationProperties.SetHelpText(
            LongBreakMinutesNumberBox,
            Localization.T("Settings.Pomodoro.LongBreakMinutes.Description"));
        AutomationProperties.SetName(
            CompletionSoundToggle,
            Localization.T("Settings.Pomodoro.CompletionSound.Title"));
        AutomationProperties.SetHelpText(
            CompletionSoundToggle,
            Localization.T("Settings.Pomodoro.CompletionSound.Description"));
        AutomationProperties.SetName(
            CompletionNotificationToggle,
            Localization.T("Settings.Pomodoro.CompletionNotification.Title"));
        AutomationProperties.SetHelpText(
            CompletionNotificationToggle,
            Localization.T("Settings.Pomodoro.CompletionNotification.Description"));

        PomodoroWidgetSettings settings = _draft;
        ScheduleSummaryText.Text = Localization.Format(
            "Settings.Pomodoro.Summary",
            PomodoroSettingsStore.NormalizeFocusMinutes(settings.FocusMinutes),
            PomodoroSettingsStore.NormalizeShortBreakMinutes(
                settings.ShortBreakMinutes),
            PomodoroSettingsStore.NormalizeLongBreakMinutes(
                settings.LongBreakMinutes),
            PomodoroSettingsStore.NormalizeRoundCount(settings.RoundCount));
    }

    private void RoundCountNumberBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        PomodoroWidgetSettings settings = _draft;
        CommitValue(
            sender,
            args.NewValue,
            settings.RoundCount,
            PomodoroSettingsStore.NormalizeRoundCount,
            value => UpdateDraft(s => s.RoundCount = value));
    }

    private void FocusMinutesNumberBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        PomodoroWidgetSettings settings = _draft;
        CommitValue(
            sender,
            args.NewValue,
            settings.FocusMinutes,
            PomodoroSettingsStore.NormalizeFocusMinutes,
            value => UpdateDraft(s => s.FocusMinutes = value));
    }

    private void ShortBreakMinutesNumberBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        PomodoroWidgetSettings settings = _draft;
        CommitValue(
            sender,
            args.NewValue,
            settings.ShortBreakMinutes,
            PomodoroSettingsStore.NormalizeShortBreakMinutes,
            value => UpdateDraft(s => s.ShortBreakMinutes = value));
    }

    private void LongBreakMinutesNumberBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        PomodoroWidgetSettings settings = _draft;
        CommitValue(
            sender,
            args.NewValue,
            settings.LongBreakMinutes,
            PomodoroSettingsStore.NormalizeLongBreakMinutes,
            value => UpdateDraft(s => s.LongBreakMinutes = value));
    }

    private void CompletionSoundToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        PomodoroWidgetSettings settings = _draft;
        if (settings.CompletionSoundEnabled == CompletionSoundToggle.IsOn)
        {
            return;
        }

        UpdateDraft(s => s.CompletionSoundEnabled = CompletionSoundToggle.IsOn);
    }

    private void CompletionNotificationToggle_Toggled(
        object sender,
        RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        PomodoroWidgetSettings settings = _draft;
        if (settings.CompletionNotificationEnabled ==
            CompletionNotificationToggle.IsOn)
        {
            return;
        }

        UpdateDraft(
            s => s.CompletionNotificationEnabled = CompletionNotificationToggle.IsOn);
    }

    private void CommitValue(
        NumberBox numberBox,
        double proposedValue,
        int currentValue,
        Func<int, int> normalize,
        Action<int> assign)
    {
        if (_isLoading)
        {
            return;
        }

        int normalizedCurrent = normalize(currentValue);
        int normalizedValue = double.IsNaN(proposedValue) || double.IsInfinity(proposedValue)
            ? normalizedCurrent
            : normalize((int)Math.Round(
                Math.Clamp(proposedValue, int.MinValue, int.MaxValue),
                MidpointRounding.AwayFromZero));

        if (double.IsNaN(numberBox.Value) || numberBox.Value != normalizedValue)
        {
            _isLoading = true;
            try
            {
                numberBox.Value = normalizedValue;
            }
            finally
            {
                _isLoading = false;
            }
        }

        if (currentValue != normalizedValue)
        {
            assign(normalizedValue);
        }

        RefreshLocalizedContent();
    }
    private void UpdateDraft(Action<PomodoroWidgetSettings> update)
    {
        update(_draft);
        _isDirty = true;
        _editVersion++;
        RefreshLocalizedContent();
        _ = SaveDraftAsync();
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
            string json = JsonSerializer.Serialize(_draft, PomodoroSettingsJsonContext.Default.Settings);
            bool saved = await _featureStores.SaveSnapshotAsync("pomodoro", json);
            if (saved && version == _editVersion) _isDirty = false;
            PersistenceStatus.IsOpen = !saved;
            return saved && !_isDirty;
        }
        catch (Exception ex)
        {
            App.Log($"[PomodoroSettings] Save failed; draft retained: {ex}");
            PersistenceStatus.IsOpen = true;
            return false;
        }
        finally { _saveGate.Release(); }
    }

}
