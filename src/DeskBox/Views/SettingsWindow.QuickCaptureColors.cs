using DeskBox.Controls.WidgetContents;
using DeskBox.Contracts;
using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace DeskBox.Views;

/// <summary>
/// Code-behind for the Quick Capture clipboard record color controls in the
/// "功能格子 - 随记" settings section. Resolves the Quick Capture widget
/// config, opens the shared color editor against the settings window's
/// XamlRoot, and pushes the committed colors to every loaded surface.
/// </summary>
public sealed partial class SettingsWindow
{
    private WidgetConfig? ResolveQuickCaptureWidgetConfig()
    {
        return _settingsService.Settings.Widgets.FirstOrDefault(widget =>
            widget.WidgetKind == WidgetKind.QuickCapture &&
            !widget.IsDisabled &&
            !_settingsService.Settings.DeletedWidgetIds.Contains(widget.Id));
    }

    private async void QuickCaptureRecordTextColor_Click(object sender, RoutedEventArgs e)
    {
        await ShowQuickCaptureRecordColorEditorAsync(isBackground: false);
    }

    private async void QuickCaptureRecordBackgroundColor_Click(object sender, RoutedEventArgs e)
    {
        await ShowQuickCaptureRecordColorEditorAsync(isBackground: true);
    }

    private async void QuickCaptureRecordHoverText_Click(object sender, RoutedEventArgs e)
    {
        await ShowQuickCaptureRecordColorEditorAsync(isBackground: false, isHoverText: true);
    }

    /// <summary>
    /// Loaded handler for the record-colors expander: fills both button
    /// captions from the effective colors so the entry always reflects the
    /// current state (follow-theme vs. custom), and re-fills them when the
    /// theme flips because the follow-theme baselines are theme-aware.
    /// </summary>
    private void QuickCaptureRecordColors_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement host)
        {
            host.ActualThemeChanged -= QuickCaptureRecordColorsHost_ThemeChanged;
            host.ActualThemeChanged += QuickCaptureRecordColorsHost_ThemeChanged;
        }

        RefreshQuickCaptureRecordColorButtonText();
    }

    private void QuickCaptureRecordColorsHost_ThemeChanged(FrameworkElement sender, object args)
    {
        RefreshQuickCaptureRecordColorButtonText();
    }

    private async Task ShowQuickCaptureRecordColorEditorAsync(
        bool isBackground,
        bool isHoverText = false)
    {
        if (SettingsRoot.XamlRoot is null ||
            ResolveQuickCaptureWidgetConfig() is not { } config)
        {
            return;
        }

        var draft = new WidgetConfig
        {
            Id = config.Id,
            WidgetKind = config.WidgetKind,
            Metadata = config.Metadata is null ? [] : new(config.Metadata)
        };
        await QuickCaptureClipboardColorEditor.ShowAsync(
            draft,
            _settingsService,
            SettingsRoot.XamlRoot,
            _localizationService,
            isBackground,
            ResolveQuickCaptureEffectiveTextColor(config),
            ResolveQuickCaptureEffectiveBackgroundColor(config),
            isHoverText,
            ResolveQuickCaptureEffectiveHoverTextColor(config),
            persistAsync: SaveQuickCaptureColorDraftAsync);
        RefreshQuickCaptureRecordColorButtonText();
    }

    private async void QuickCaptureRecordColorsReset_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveQuickCaptureWidgetConfig() is not { } config)
        {
            return;
        }

        try
        {
            bool saved = await _widgetActions.ApplyWidgetAppearanceOverridesAsync(new WidgetAppearanceOverridesChange(
                config.Id, QuickCaptureClipboardColorMetadata: []));
            if (!saved) ShowSaveFailedBanner();
        }
        catch (Exception ex)
        {
            App.Log($"[QuickCaptureColors] Reset failed: {ex}");
            ShowSaveFailedBanner();
        }
        RefreshQuickCaptureRecordColorButtonText();
    }

    private async Task<bool> SaveQuickCaptureColorDraftAsync(WidgetConfig draft)
    {
        string[] keys =
        [
            QuickCaptureClipboardColorSettings.TextModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.TextColorOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.BackgroundModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.BackgroundColorOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.HoverTextModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.HoverTextColorOverrideMetadataKey
        ];
        var colors = draft.Metadata?.Where(pair => keys.Contains(pair.Key, StringComparer.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? [];
        bool saved = await _widgetActions.ApplyWidgetAppearanceOverridesAsync(new WidgetAppearanceOverridesChange(
            draft.Id, QuickCaptureClipboardColorMetadata: colors));
        if (!saved) ShowSaveFailedBanner();
        return saved;
    }

    /// <summary>
    /// DEF-098: the follow-theme baselines are theme-aware and shared with
    /// the widget surface entry, so the effective colors and the contrast
    /// validation baseline stay identical in both entrances per theme.
    /// </summary>
    private bool IsQuickCaptureDarkBaselineTheme =>
        SettingsRoot.ActualTheme == ElementTheme.Dark;

    private Windows.UI.Color ResolveQuickCaptureEffectiveTextColor(WidgetConfig config)
    {
        return QuickCaptureClipboardColorSettings.GetTextModeOverride(config) ==
                QuickCaptureClipboardColorSettings.ModeCustom &&
            QuickCaptureClipboardColorSettings.TryGetTextColorOverride(config, out Windows.UI.Color textOverride)
            ? textOverride
            : QuickCaptureClipboardColorSettings.ResolveFollowThemeTextColor(IsQuickCaptureDarkBaselineTheme);
    }

    private Windows.UI.Color ResolveQuickCaptureEffectiveBackgroundColor(WidgetConfig config)
    {
        return QuickCaptureClipboardColorSettings.GetBackgroundModeOverride(config) ==
                QuickCaptureClipboardColorSettings.ModeCustom &&
            QuickCaptureClipboardColorSettings.TryGetBackgroundColorOverride(config, out Windows.UI.Color backgroundOverride)
            ? backgroundOverride
            : QuickCaptureClipboardColorSettings.ResolveFollowThemeBackgroundColor(IsQuickCaptureDarkBaselineTheme);
    }

    private Windows.UI.Color ResolveQuickCaptureEffectiveHoverTextColor(WidgetConfig config)
    {
        return QuickCaptureClipboardColorSettings.GetHoverTextModeOverride(config) ==
                QuickCaptureClipboardColorSettings.ModeCustom &&
            QuickCaptureClipboardColorSettings.TryGetHoverTextColorOverride(config, out Windows.UI.Color hoverOverride)
            ? hoverOverride
            : QuickCaptureClipboardColorSettings.ResolveAutoHoverTextColor(
                ResolveQuickCaptureEffectiveBackgroundColor(config));
    }

    private void RefreshQuickCaptureRecordColorButtonText()
    {
        WidgetConfig config = ResolveQuickCaptureWidgetConfig() ?? new WidgetConfig();
        if (QuickCaptureRecordTextColorButton is not null)
        {
            QuickCaptureRecordTextColorButton.Content = ResolveQuickCaptureRecordColorSummary();
        }

        if (QuickCaptureRecordBackgroundColorButton is not null)
        {
            Windows.UI.Color background =
                ResolveQuickCaptureEffectiveBackgroundColor(config);
            QuickCaptureRecordBackgroundColorButton.Content =
                $"#{background.R:X2}{background.G:X2}{background.B:X2}";
        }

        if (QuickCaptureRecordHoverTextButton is not null)
        {
            QuickCaptureRecordHoverTextButton.Content =
                ResolveQuickCaptureRecordHoverTextSummary(config);
        }
    }

    private string ResolveQuickCaptureRecordColorSummary()
    {
        if (ResolveQuickCaptureWidgetConfig() is not { } config)
        {
            return _localizationService.T("QuickCapture.ClipboardColor.FollowTheme");
        }

        return QuickCaptureClipboardColorSettings.GetTextModeOverride(config) ==
            QuickCaptureClipboardColorSettings.ModeCustom
            ? _localizationService.T("QuickCapture.ClipboardColor.TextCustom")
            : _localizationService.T("QuickCapture.ClipboardColor.FollowTheme");
    }

    private string ResolveQuickCaptureRecordHoverTextSummary(WidgetConfig config)
    {
        return QuickCaptureClipboardColorSettings.GetHoverTextModeOverride(config) ==
            QuickCaptureClipboardColorSettings.ModeCustom
            ? _localizationService.T("QuickCapture.ClipboardColor.HoverTextCustom")
            : _localizationService.T("QuickCapture.ClipboardColor.FollowTheme");
    }
}
