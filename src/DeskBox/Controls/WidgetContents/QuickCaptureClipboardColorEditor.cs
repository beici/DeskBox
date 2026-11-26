using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace DeskBox.Controls.WidgetContents;

/// <summary>
/// Shared color-picker flow for the Quick Capture clipboard record list.
/// Used by both the widget's own menu and the Settings window entry so the
/// contrast validation, persistence, and default-reset behavior cannot drift
/// between the two entrances.
/// </summary>
internal static class QuickCaptureClipboardColorEditor
{
    public static async Task ShowAsync(
        WidgetConfig config,
        SettingsService settingsService,
        XamlRoot xamlRoot,
        LocalizationService localization,
        bool isBackground,
        Windows.UI.Color effectiveTextColor,
        Windows.UI.Color effectiveBackgroundColor,
        bool isHoverText,
        Windows.UI.Color effectiveHoverTextColor,
        Func<WidgetConfig, Task<bool>>? persistAsync = null)
    {
        string titleKey = isHoverText
            ? "QuickCapture.ClipboardColor.HoverText"
            : isBackground
                ? "QuickCapture.ClipboardColor.Background"
                : "QuickCapture.ClipboardColor.Text";
        Windows.UI.Color initialColor = isHoverText
            ? effectiveHoverTextColor
            : isBackground
                ? effectiveBackgroundColor
                : effectiveTextColor;
        var picker = new ColorPicker
        {
            Color = initialColor,
            IsAlphaEnabled = false,
            MinWidth = 340
        };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            MaxWidth = 420
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(picker);
        content.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = localization.T(titleKey),
            Content = content,
            PrimaryButtonText = localization.T("Common.Save"),
            CloseButtonText = localization.T("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            ContentDialogButtonClickDeferral deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                (Windows.UI.Color pendingText, Windows.UI.Color pendingBackground) = isBackground
                    ? (effectiveTextColor, picker.Color)
                    : (picker.Color, effectiveBackgroundColor);
                if (!QuickCaptureClipboardColorSettings.IsPairReadable(
                        pendingText, pendingBackground, out double contrastRatio))
                {
                    error.Text = string.Format(
                        localization.T("QuickCapture.ClipboardColor.RejectedBody"),
                        contrastRatio.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                        QuickCaptureClipboardColorSettings.MinimumContrastRatio
                            .ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                    error.Visibility = Visibility.Visible;
                    return;
                }

                if (isHoverText)
                {
                    QuickCaptureClipboardColorSettings.SetHoverTextColorOverride(config, picker.Color);
                    QuickCaptureClipboardColorSettings.SetHoverTextModeOverride(
                        config, QuickCaptureClipboardColorSettings.ModeCustom);
                }
                else if (isBackground)
                {
                    QuickCaptureClipboardColorSettings.SetBackgroundColorOverride(config, picker.Color);
                    QuickCaptureClipboardColorSettings.SetBackgroundModeOverride(
                        config, QuickCaptureClipboardColorSettings.ModeCustom);
                }
                else
                {
                    QuickCaptureClipboardColorSettings.SetTextColorOverride(config, picker.Color);
                    QuickCaptureClipboardColorSettings.SetTextModeOverride(
                        config, QuickCaptureClipboardColorSettings.ModeCustom);
                }

                if (persistAsync is not null)
                {
                    if (!await persistAsync(config))
                    {
                        error.Text = localization.T("Settings.Persistence.SaveFailedBody");
                        error.Visibility = Visibility.Visible;
                        return;
                    }
                }
                else
                {
                    settingsService.UpdateWidget(config);
                }
                args.Cancel = false;
            }
            catch (Exception ex)
            {
                App.Log($"[QuickCaptureClipboardColor] Color save failed: {ex.Message}");
                error.Text = localization.T("Settings.Persistence.SaveFailedBody");
                error.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            App.Log($"[QuickCaptureClipboardColor] Color picker failed: {ex.Message}");
        }
    }

    public static void Reset(WidgetConfig config, SettingsService settingsService)
    {
        QuickCaptureClipboardColorSettings.ResetOverrides(config);
        settingsService.UpdateWidget(config);
    }
}
