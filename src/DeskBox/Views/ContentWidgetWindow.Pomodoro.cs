using System.ComponentModel;
using DeskBox.Contracts;
using DeskBox.Controls;
using DeskBox.Controls.WidgetContents;
using DeskBox.Models;
using DeskBox.Services;
using DeskBox.ViewModels;
using Microsoft.UI;

namespace DeskBox.Views;

public sealed partial class ContentWidgetWindow
{
    private PomodoroWidgetViewModel? _pomodoroAlertSource;
    private readonly PomodoroSettingsStore _pomodoroSettingsStore = new();

    private WidgetCompactPresentation CreatePomodoroCompactPresentation(
        PomodoroWidgetContentAdapter pomodoro,
        string contentMode)
    {
        PomodoroWidgetViewModel viewModel = pomodoro.ViewModel;
        bool showSummary = contentMode != SettingsService.WidgetCompactContentModeMinimal;
        Windows.UI.Color accent = GetPomodoroPhaseAccent(viewModel.Phase);

        return new WidgetCompactPresentation(
            viewModel.CountdownText,
            showSummary
                ? $"{viewModel.PhaseText} · {viewModel.RoundSummaryText}"
                : string.Empty,
            _descriptor.DefaultGlyph,
            string.Empty,
            ShowPrimaryAction: true,
            PrimaryActionGlyph: viewModel.PrimaryActionGlyph,
            PrimaryActionLabel: viewModel.PrimaryActionText,
            IsPlaying: viewModel.IsRunning,
            UseStackedText: showSummary,
            EnableMarquee: false,
            Progress: viewModel.Progress,
            LiveStateKey: string.Join(
                "|",
                viewModel.Phase,
                viewModel.IsRunning,
                viewModel.RoundNumber,
                viewModel.RoundCount,
                viewModel.PhaseText,
                viewModel.RoundSummaryText,
                viewModel.PrimaryActionText),
            BadgeText: showSummary
                ? $"{viewModel.RoundNumber}/{viewModel.RoundCount}"
                : string.Empty,
            BackgroundColorStart: Windows.UI.Color.FromArgb(
                34,
                accent.R,
                accent.G,
                accent.B),
            BackgroundColorEnd: Windows.UI.Color.FromArgb(
                8,
                accent.R,
                accent.G,
                accent.B),
            EdgeGlowColor: accent,
            IconColor: accent,
            IsLiveTextUpdate: true);
    }

    private static Windows.UI.Color GetPomodoroPhaseAccent(
        PomodoroTimerPhase phase) => phase switch
        {
            PomodoroTimerPhase.Focus =>
                Windows.UI.Color.FromArgb(255, 244, 123, 103),
            PomodoroTimerPhase.ShortBreak =>
                Windows.UI.Color.FromArgb(255, 112, 174, 139),
            PomodoroTimerPhase.LongBreak =>
                Windows.UI.Color.FromArgb(255, 87, 150, 166),
            _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null)
        };

    private void AttachPomodoroAlertSource(IWidgetContent content)
    {
        if (_pomodoroAlertSource is not null)
        {
            _pomodoroAlertSource.PropertyChanged -=
                PomodoroAlertSource_PropertyChanged;
            _pomodoroAlertSource.CompletionOccurred -=
                PomodoroAlertSource_CompletionOccurred;
        }

        _pomodoroAlertSource = content is PomodoroWidgetContentAdapter pomodoro
            ? pomodoro.ViewModel
            : null;
        if (_pomodoroAlertSource is null)
        {
            ContentWidgetShell.SetPersistentAttention(false, Colors.Transparent);
            return;
        }

        _pomodoroAlertSource.PropertyChanged +=
            PomodoroAlertSource_PropertyChanged;
        _pomodoroAlertSource.CompletionOccurred +=
            PomodoroAlertSource_CompletionOccurred;
        ApplyPomodoroAttention(_pomodoroAlertSource);
    }

    private void PomodoroAlertSource_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (sender is not PomodoroWidgetViewModel viewModel ||
            !ReferenceEquals(viewModel, _pomodoroAlertSource))
        {
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName is nameof(PomodoroWidgetViewModel.Phase) or
                nameof(PomodoroWidgetViewModel.IsCompletionAlertActive))
        {
            ApplyPomodoroAttention(viewModel);
        }
    }

    private void ApplyPomodoroAttention(PomodoroWidgetViewModel viewModel)
    {
        ContentWidgetShell.SetPersistentAttention(
            viewModel.IsCompletionAlertActive,
            GetPomodoroPhaseAccent(viewModel.Phase));
    }

    private void PomodoroAlertSource_CompletionOccurred(
        object? sender,
        EventArgs e)
    {
        if (sender is not PomodoroWidgetViewModel viewModel ||
            !ReferenceEquals(viewModel, _pomodoroAlertSource))
        {
            return;
        }

        ApplyPomodoroAttention(viewModel);

        // 本 fork 适配:开关存放在 per-kind PomodoroSettingsStore,
        // 不在冻结的 AppSettings 上。
        PomodoroWidgetSettings settings = _pomodoroSettingsStore.Load();
        if (settings.CompletionNotificationEnabled)
        {
            LocalizationService localization = App.Current.LocalizationService;
            App.Current.NativeNotificationService?.TryShow(
                localization.T("Pomodoro.Notification.Title"),
                localization.Format(
                    "Pomodoro.Notification.Message",
                    viewModel.PhaseText,
                    viewModel.RoundSummaryText),
                options: new NativeAppNotificationOptions(MuteAudio: true));
        }

        if (settings.CompletionSoundEnabled)
        {
            _ = PomodoroCompletionSoundService.TryPlay();
        }
    }
}
