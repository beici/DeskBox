using DeskBox.Contracts;
using DeskBox.Models;

namespace DeskBox.Services;

public sealed partial class WidgetManager
{
    private readonly SemaphoreSlim _appearanceOverridesGate = new(1, 1);

    // Settings windows hold a projection of layout, so per-widget edits must
    // be applied to the main process graph before an acknowledgement is sent.
    public async Task<bool> ApplyWidgetAppearanceOverridesAsync(WidgetAppearanceOverridesChange change)
    {
        if (change is null || string.IsNullOrWhiteSpace(change.WidgetId))
        {
            return false;
        }

        if (!HasUiThreadAccess())
        {
            return await RunOnUiThreadAsync(() => ApplyWidgetAppearanceOverridesAsync(change));
        }

        string[] colorKeys =
        [
            QuickCaptureClipboardColorSettings.TextModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.TextColorOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.BackgroundModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.BackgroundColorOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.HoverTextModeOverrideMetadataKey,
            QuickCaptureClipboardColorSettings.HoverTextColorOverrideMetadataKey,
        ];
        Dictionary<string, string>? requestedColors = change.QuickCaptureClipboardColorMetadata is { } colors
            ? new Dictionary<string, string>(colors, StringComparer.Ordinal)
            : null;
        if (requestedColors is not null &&
            requestedColors.Keys.Any(key => !colorKeys.Contains(key, StringComparer.Ordinal)))
        {
            return false;
        }

        await _appearanceOverridesGate.WaitAsync();
        try
        {
            WidgetConfig? target = null;
            bool? previousLabelHidden = null;
            Dictionary<string, string>? previousColors = null;
            Dictionary<string, string>? appliedColors = null;
            _settingsService.MutateGraphUnderLock(() =>
            {
                target = _settingsService.Settings.WidgetLayout.Widgets.FirstOrDefault(widget =>
                    widget.Id == change.WidgetId && !IsDeleted(widget.Id));
                if (target is null ||
                    (change.UpdateIconLabelHiddenOverride && target.WidgetKind != WidgetKind.File) ||
                    (requestedColors is not null && target.WidgetKind != WidgetKind.QuickCapture))
                {
                    target = null;
                    return;
                }

                previousLabelHidden = target.IconLabelHiddenOverride;
                if (change.UpdateIconLabelHiddenOverride)
                {
                    target.IconLabelHiddenOverride = change.IconLabelHiddenOverride;
                }
                if (requestedColors is not null)
                {
                    previousColors = ReadColors(target);
                    target.Metadata ??= [];
                    QuickCaptureClipboardColorSettings.ResetOverrides(target);
                    foreach ((string key, string value) in requestedColors)
                    {
                        target.Metadata[key] = value;
                    }
                    QuickCaptureClipboardColorSettings.NormalizeOverrides(target);
                    appliedColors = ReadColors(target);
                }
            });
            if (target is null)
            {
                return false;
            }

            bool saved;
            try
            {
                saved = await _settingsService.SaveCheckedAsync();
            }
            catch (Exception ex)
            {
                App.Log($"[WidgetAppearance] Could not persist widget overrides: {ex}");
                saved = false;
            }
            if (!saved)
            {
                _settingsService.MutateGraphUnderLock(() =>
                {
                    // Revert only this command's fields, preserving unrelated
                    // layout edits and any newer surface edit during the await.
                    if (change.UpdateIconLabelHiddenOverride &&
                        target.IconLabelHiddenOverride == change.IconLabelHiddenOverride)
                    {
                        target.IconLabelHiddenOverride = previousLabelHidden;
                    }
                    if (previousColors is not null && appliedColors is not null &&
                        ReadColors(target).OrderBy(pair => pair.Key).SequenceEqual(
                            appliedColors.OrderBy(pair => pair.Key)))
                    {
                        QuickCaptureClipboardColorSettings.ResetOverrides(target);
                        target.Metadata ??= [];
                        foreach ((string key, string value) in previousColors)
                        {
                            target.Metadata[key] = value;
                        }
                    }
                });
                return false;
            }

            foreach (IDesktopWidgetWindow window in GetLoadedDesktopWindows())
            {
                if (window.Config.Id == change.WidgetId)
                {
                    window.ApplyAppearancePreview();
                }
            }
            if (requestedColors is not null)
            {
                ApplyQuickCaptureClipboardColorsToLoadedWidgets();
            }
            return true;
        }
        finally
        {
            _appearanceOverridesGate.Release();
        }

        Dictionary<string, string> ReadColors(WidgetConfig widget) =>
            widget.Metadata?.Where(pair => colorKeys.Contains(pair.Key, StringComparer.Ordinal))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? [];
    }
}
