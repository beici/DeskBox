using System.Text.Json;
using DeskBox.Contracts;

namespace DeskBox.Services;

public sealed class InProcessSettingsFeatureStoreActions : ISettingsFeatureStoreActions
{
    private readonly MusicSettingsStore _music = new();
    private readonly PomodoroSettingsStore _pomodoro = new();
    private readonly ScreenshotSettingsStore _screenshot = new();
    private readonly SettingsService? _settings;

    public InProcessSettingsFeatureStoreActions(SettingsService? settingsService = null) => _settings = settingsService;

    public Task<string> GetSnapshotAsync(string featureId) => Task.FromResult(featureId switch
    {
        "music" => JsonSerializer.Serialize(_music.Load(), MusicSettingsJsonContext.Default.Settings),
        "pomodoro" => JsonSerializer.Serialize(_pomodoro.Load(), PomodoroSettingsJsonContext.Default.Settings),
        "screenshot" => JsonSerializer.Serialize(_screenshot.Load(), ScreenshotSettingsJsonContext.Default.Settings),
        _ => throw new ArgumentException("Unknown feature settings store.", nameof(featureId))
    });

    public async Task<bool> SaveSnapshotAsync(string featureId, string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            switch (featureId)
            {
                case "music":
                    var music = JsonSerializer.Deserialize(json, MusicSettingsJsonContext.Default.Settings);
                    if (music is null || !await _music.SaveAsync(music)) return false;
                    if (_settings is not null)
                    {
                        MusicWidgetSettings normalized = _music.Load();
                        _settings.MutateGraphUnderLock(() =>
                        {
                            _settings.Settings.Music.MusicUseArtworkBackdrop = normalized.UseArtworkBackdrop;
                            _settings.Settings.Music.MusicEnableCoverHoverMotion = normalized.EnableCoverHoverMotion;
                            _settings.Settings.Music.MusicDisplayMode = normalized.DisplayMode;
                        });
                        _settings.SaveDebounced();
                    }
                    return true;
                case "pomodoro":
                    var pomodoro = JsonSerializer.Deserialize(json, PomodoroSettingsJsonContext.Default.Settings);
                    return pomodoro is not null && await _pomodoro.SaveAsync(pomodoro);
                case "screenshot":
                    var screenshot = JsonSerializer.Deserialize(json, ScreenshotSettingsJsonContext.Default.Settings);
                    return screenshot is not null && await _screenshot.SaveAsync(screenshot);
                default:
                    return false;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            App.Log($"[FeatureSettings] Could not save {featureId}: {ex.Message}");
            return false;
        }
    }
}
