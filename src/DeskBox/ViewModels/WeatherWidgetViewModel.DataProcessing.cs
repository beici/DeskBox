using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskBox.Helpers;
using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace DeskBox.ViewModels;

public sealed partial class WeatherWidgetViewModel
{
    // The default city EnsureLocationAsync lands on when auto-location
    // fails. The cache-restore fallback check must compare against the
    // exact point that path fetches, so both share these constants.
    private const double FallbackCityLatitude = 39.9042;
    private const double FallbackCityLongitude = 116.4074;
    private bool _wasActiveBeforeHide;

    public bool IsLoading => _isRefreshing && !_hasData;

    internal void OnAdapterWindowVisibilityChanged(bool isVisible)
    {
        if (_isDisposed)
        {
            return;
        }

        if (!isVisible)
        {
            _wasActiveBeforeHide |= _isWindowRevealCompleted || (_refreshTimer?.IsRunning == true);
            OnWindowVisibilityChanged(false);
            return;
        }

        OnWindowVisibilityChanged(true);
        if (_wasActiveBeforeHide)
        {
            _wasActiveBeforeHide = false;
            OnWindowRevealCompleted();
        }
    }

    private async Task LoadCachedWeatherAsync()
    {
        int requestVersion = Volatile.Read(ref _refreshRequestVersion);
        WeatherCacheState state = await _weatherService.LoadCacheStateAsync();
        if (!IsCurrentRefresh(requestVersion))
        {
            return;
        }

        WeatherCachedForecast? forecast = state.LastForecast;
        if (forecast?.IsValid == true &&
            forecast.Data is not null &&
            CanUseCachedForecast(forecast))
        {
            _latitude = forecast.Latitude;
            _longitude = forecast.Longitude;
            _locationName = forecast.LocationName;
            _locationInitialized = true;
            _locationResolvedAtUtc = state.LastLocation?.IsValid == true &&
                WeatherCacheStore.IsSameLocation(
                    state.LastLocation.Latitude,
                    state.LastLocation.Longitude,
                    forecast.Latitude,
                    forecast.Longitude)
                    ? state.LastLocation.ResolvedAtUtc
                    : default;

            TimeSpan refreshInterval = GetConfiguredRefreshInterval();
            bool isStale = DateTimeOffset.UtcNow - forecast.FetchedAtUtc >= refreshInterval;
            forecast.Data.LocationName = forecast.LocationName;
            forecast.Data.IsStale = isStale;
            forecast.Data.IsFallback = !string.Equals(
                forecast.RequestedSource,
                forecast.ActualSource,
                StringComparison.Ordinal);
            _weatherData = forecast.Data;
            ApplyWeatherData(forecast.Data);
            // The badge means "location fallback" (EnsureLocationAsync landed
            // on the default city), not the data-source fallback recomputed
            // above: a provider switch on the user's real location must not
            // raise it. The cached coordinates are the persisted location
            // state — a snapshot at the default city restores the badge
            // unless it matches the last genuinely resolved location (IP
            // geolocation commonly returns exactly the default point for
            // Beijing) or the location is pinned in settings; neither raises
            // it live either.
            var weatherSettings = _settingsService?.Settings.Weather;
            bool pinnedLocation = weatherSettings is not null &&
                !weatherSettings.WeatherAutoLocation &&
                (weatherSettings.WeatherLatitude != 0 ||
                 weatherSettings.WeatherLongitude != 0);
            bool matchesResolvedLocation = state.LastLocation?.IsValid == true &&
                WeatherCacheStore.IsSameLocation(
                    state.LastLocation.Latitude,
                    state.LastLocation.Longitude,
                    forecast.Latitude,
                    forecast.Longitude);
            IsUsingFallbackLocation = !pinnedLocation &&
                !matchesResolvedLocation &&
                WeatherCacheStore.IsSameLocation(
                    forecast.Latitude,
                    forecast.Longitude,
                    FallbackCityLatitude,
                    FallbackCityLongitude);
            HasData = true;
            _automaticRefreshNotBeforeUtc = isStale
                ? DateTimeOffset.MinValue
                : forecast.FetchedAtUtc + refreshInterval;
            App.Log(
                $"[WeatherWidget] Restored cached forecast " +
                $"location='{forecast.LocationName}' stale={isStale}");
            return;
        }

        if ((_settingsService?.Settings.WeatherAutoLocation ?? true) &&
            state.LastLocation?.IsValid == true)
        {
            _latitude = state.LastLocation.Latitude;
            _longitude = state.LastLocation.Longitude;
            _locationName = state.LastLocation.Name;
            _locationInitialized = true;
            _locationResolvedAtUtc = state.LastLocation.ResolvedAtUtc;
        }
    }

    private bool CanUseCachedForecast(WeatherCachedForecast forecast)
    {
        if (_settingsService is null || _settingsService.Settings.WeatherAutoLocation)
        {
            return true;
        }

        AppSettings settings = _settingsService.Settings;
        if (settings.WeatherLatitude != 0 || settings.WeatherLongitude != 0)
        {
            return WeatherCacheStore.IsSameLocation(
                settings.WeatherLatitude,
                settings.WeatherLongitude,
                forecast.Latitude,
                forecast.Longitude);
        }

        return !string.IsNullOrWhiteSpace(settings.WeatherCityName) &&
            string.Equals(
                settings.WeatherCityName.Trim(),
                forecast.LocationName.Trim(),
                StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsureLocationAsync(int requestVersion)
    {
        string lang = _localizationService.CurrentCultureName;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // Settings are mutable and can change while location/geocoding is
        // awaiting. Each operation owns the values from its own generation.
        bool autoLocation = _settingsService?.Settings.WeatherAutoLocation ?? true;
        double latitude = _settingsService?.Settings.WeatherLatitude ?? 0;
        double longitude = _settingsService?.Settings.WeatherLongitude ?? 0;
        string cityName = _settingsService?.Settings.WeatherCityName ?? string.Empty;

        if (_settingsService is null)
        {
            if (_locationInitialized &&
                now - _locationResolvedAtUtc < WeatherRefreshBackoffPolicy.LocationReuseDuration)
            {
                return;
            }

            // No settings service: try auto-detect, fall back to a well-known default.
            var autoLoc = await WindowsLocationHelper.GetLocationAsync(_localizationService);
            if (!IsCurrentRefresh(requestVersion))
            {
                return;
            }
            if (autoLoc is not null)
            {
                _latitude = autoLoc.Value.Lat;
                _longitude = autoLoc.Value.Lon;
                _locationName = RefineLocationName(autoLoc.Value.Lat, autoLoc.Value.Lon, autoLoc.Value.Name, lang);
                _locationInitialized = true;
                _locationResolvedAtUtc = now;
                _locationRetryNotBeforeUtc = default;
                IsUsingFallbackLocation = false;
                await _weatherService.SaveResolvedLocationAsync(
                    _latitude,
                    _longitude,
                    _locationName,
                    now);
            }
            else
            {
                _latitude = FallbackCityLatitude;
                _longitude = FallbackCityLongitude;
                _locationName = _localizationService.T("Weather.LocationFallbackCity");
                _locationInitialized = true;
                _locationRetryNotBeforeUtc = now + WeatherRefreshBackoffPolicy.LocationFailureDelay;
                IsUsingFallbackLocation = true;
            }
            return;
        }

        if (autoLocation)
        {
            if (_locationInitialized && now < _locationRetryNotBeforeUtc)
            {
                return;
            }

            if (_locationInitialized &&
                !IsUsingFallbackLocation &&
                now - _locationResolvedAtUtc < WeatherRefreshBackoffPolicy.LocationReuseDuration)
            {
                return;
            }

            // Try Windows location API + multi-source IP fallback
            var result = await WindowsLocationHelper.GetLocationAsync(_localizationService);
            if (!IsCurrentRefresh(requestVersion))
            {
                return;
            }
            if (result is not null)
            {
                _latitude = result.Value.Lat;
                _longitude = result.Value.Lon;
                _locationName = RefineLocationName(result.Value.Lat, result.Value.Lon, result.Value.Name, lang);
                _locationInitialized = true;
                _locationResolvedAtUtc = now;
                _locationRetryNotBeforeUtc = default;
                IsUsingFallbackLocation = false;
                await _weatherService.SaveResolvedLocationAsync(
                    _latitude,
                    _longitude,
                    _locationName,
                    now);
                return;
            }

            _locationRetryNotBeforeUtc = now + WeatherRefreshBackoffPolicy.LocationFailureDelay;
            if (_locationInitialized)
            {
                App.Log("[Weather] Auto-location failed, retaining cached location");
                return;
            }

            // Auto-location failed: if user has a saved city, use it.
            // Otherwise fall back to a well-known default so the widget still shows data.
            App.Log("[Weather] Auto-location failed, using saved city or default");
            if (!string.IsNullOrWhiteSpace(cityName))
            {
                var item = await _weatherService.ResolveCityAsync(
                    cityName,
                    lang);
                if (!IsCurrentRefresh(requestVersion))
                {
                    return;
                }
                if (item is not null)
                {
                    _latitude = item.Latitude;
                    _longitude = item.Longitude;
                    _locationName = item.DisplayName;
                    _locationInitialized = true;
                    _locationResolvedAtUtc = now;
                    IsUsingFallbackLocation = false;
                    return;
                }
            }

            // Last resort: use a neutral default so the widget renders something.
            _latitude = FallbackCityLatitude;
            _longitude = FallbackCityLongitude;
            _locationName = _localizationService.T("Weather.LocationFallbackCity");
            _locationInitialized = true;
            IsUsingFallbackLocation = true;
        }
        else
        {
            if (latitude != 0 || longitude != 0)
            {
                _latitude = latitude;
                _longitude = longitude;
                _locationName = cityName;
                _locationInitialized = true;
                _locationResolvedAtUtc = now;
                IsUsingFallbackLocation = false;
            }
            else
            {
                // Try to resolve the saved city name
                if (!string.IsNullOrWhiteSpace(cityName))
                {
                    var item = await _weatherService.ResolveCityAsync(
                        cityName,
                        lang);
                    if (!IsCurrentRefresh(requestVersion))
                    {
                        return;
                    }
                    if (item is not null)
                    {
                        _latitude = item.Latitude;
                        _longitude = item.Longitude;
                        _locationName = item.DisplayName;
                        _locationInitialized = true;
                        _locationResolvedAtUtc = now;
                        IsUsingFallbackLocation = false;
                        _settingsService.Settings.WeatherLatitude = _latitude;
                        _settingsService.Settings.WeatherLongitude = _longitude;
                        CacheLocationSettings(_settingsService.Settings);
                        _settingsService.SaveDebounced();
                    }
                }

                if (!_locationInitialized)
                {
                    _latitude = FallbackCityLatitude;
                    _longitude = FallbackCityLongitude;
                    _locationName = _localizationService.T("Weather.LocationFallbackCity");
                    _locationInitialized = true;
                    IsUsingFallbackLocation = true;
                }
            }
        }
    }

    private TimeSpan GetConfiguredRefreshInterval()
    {
        int minutes = _settingsService is null
            ? 30
            : Math.Clamp(
                _settingsService.Settings.WeatherRefreshIntervalMinutes,
                SettingsService.WeatherRefreshMinMinutes,
                SettingsService.WeatherRefreshMaxMinutes);
        return TimeSpan.FromMinutes(minutes);
    }

    internal void ApplyWeatherData(WeatherData data)
    {
        if (data.Current is null)
        {
            return;
        }

        var current = data.Current;

        IsDay = current.IsDay == 1;
        CurrentWeatherCode = current.WeatherCode;
        CurrentCondition = WeatherCodeMapper.GetCondition(current.WeatherCode);
        CurrentIconGlyph = WeatherCodeMapper.GetGlyph(current.WeatherCode, IsDay);
        CurrentIcon = CreateIcon(current.WeatherCode, IsDay);
        CurrentDescription = WeatherCodeMapper.GetDescription(current.WeatherCode, _localizationService);
        CurrentTemperatureText = FormatTemperature(current.Temperature);

        ApparentTemperatureText = _localizationService.Format("Weather.FeelsLike", FormatTemperature(current.ApparentTemperature));

        HumidityValueText = $"{(int)current.Humidity}%";
        HumidityText = _localizationService.Format("Weather.HumidityLabel", HumidityValueText);

        WindValueText = FormatWindSpeed(current.WindSpeed);
        WindText = $"{WindValueText} {GetWindDirectionText(current.WindDirection)}";

        PressureValueText = $"{(int)current.Pressure} hPa";
        PressureText = _localizationService.Format("Weather.PressureLabel", PressureValueText);

        LocationDisplay = string.IsNullOrWhiteSpace(data.LocationName)
            ? _locationName
            : data.LocationName;

        // Daily forecast
        if (data.Daily is not null)
        {
            PopulateDailyForecast(data.Daily);

            // The daily arrays start at the first day the response covers, which is
            // only "today" for a fresh response. A cached response starts in the past,
            // so the "today" cards below must look the day up by its date.
            int todayIndex = ResolveTodayIndex(data.Daily, DateOnly.FromDateTime(ResolveNowInLocation().DateTime));

            if (data.Daily.UvIndexMax.Count > todayIndex)
            {
                double uv = data.Daily.UvIndexMax[todayIndex];
                UvIndexValueText = $"{uv:0}";
                UvIndexText = _localizationService.Format("Weather.UVLabel", UvIndexValueText);
            }
        
            if (data.Daily.PrecipitationProbabilityMax.Count > todayIndex)
            {
                double precip = data.Daily.PrecipitationProbabilityMax[todayIndex];
                PrecipitationValueText = $"{(int)precip}%";
                PrecipitationText = _localizationService.Format("Weather.PrecipChance", PrecipitationValueText);
            }

            if (data.Daily.Sunrise.Count > todayIndex)
            {
                SunriseText = FormatTime(data.Daily.Sunrise[todayIndex]);
            }

            if (data.Daily.Sunset.Count > todayIndex)
            {
                SunsetText = FormatTime(data.Daily.Sunset[todayIndex]);
            }
        }
        else
        {
            DailyForecast.Clear();
            _cachedDailyForecastItemsSource = [];
            OnPropertyChanged(nameof(DailyForecastItemsSource));
            UvIndexValueText = string.Empty;
            UvIndexText = string.Empty;
            PrecipitationValueText = string.Empty;
            PrecipitationText = string.Empty;
            SunriseText = string.Empty;
            SunsetText = string.Empty;
        }

        // Hourly forecast
        if (data.Hourly is not null)
        {
            PopulateHourlyForecast(data.Hourly, data.UtcOffsetSeconds, data.Timezone);
        }
        else
        {
            HourlyForecast.Clear();
            _cachedHourlyForecastItemsSource = [];
            OnPropertyChanged(nameof(HourlyForecastItemsSource));
        }

        // Update rich skin gradient based on condition
        UpdateRichSkinColors();

        // Raise all visibility/animation property changes
        OnPropertyChanged(nameof(ForecastVisibility));
        OnPropertyChanged(nameof(WeekForecastVisibility));
        OnPropertyChanged(nameof(SunriseVisibility));
        OnPropertyChanged(nameof(UvIndexVisibility));
        OnPropertyChanged(nameof(PrecipitationVisibility));
        OnPropertyChanged(nameof(HumidityVisibility));
        OnPropertyChanged(nameof(WindVisibility));
        OnPropertyChanged(nameof(PressureVisibility));
        OnPropertyChanged(nameof(RainAnimationVisibility));
        OnPropertyChanged(nameof(SnowAnimationVisibility));
        OnPropertyChanged(nameof(ThunderAnimationVisibility));
        OnPropertyChanged(nameof(ClearAnimationVisibility));
        OnPropertyChanged(nameof(MiniHumidityText));
        OnPropertyChanged(nameof(MiniWindText));
        OnPropertyChanged(nameof(MiniPrecipText));
        OnPropertyChanged(nameof(MiniHumidityVisibility));
        OnPropertyChanged(nameof(MiniWindVisibility));
        OnPropertyChanged(nameof(MiniPrecipVisibility));
        OnPropertyChanged(nameof(MiniLocationVisibility));
        OnPropertyChanged(nameof(MiniDescriptionVisibility));
        OnPropertyChanged(nameof(MiniDetailsVisibility));
    }

    private void UpdateRichSkinColors()
    {
        // Each Rich gradient stop keeps at least a 4.5:1 contrast ratio against
        // white text. The same pair is also reused by the collapsed capsule so
        // both presentations remain visually identical.
        (Color top, Color bottom) = _currentCondition switch
        {
            WeatherCodeMapper.WeatherCondition.Clear when IsDay =>
                (Color.FromArgb(0xFF, 0x1F, 0x5F, 0x9B), Color.FromArgb(0xFF, 0x2D, 0x72, 0x97)),
            WeatherCodeMapper.WeatherCondition.Clear when !IsDay =>
                (Color.FromArgb(0xFF, 0x10, 0x19, 0x2E), Color.FromArgb(0xFF, 0x29, 0x3D, 0x69)),
            WeatherCodeMapper.WeatherCondition.Cloudy =>
                (Color.FromArgb(0xFF, 0x3C, 0x52, 0x66), Color.FromArgb(0xFF, 0x52, 0x68, 0x78)),
            WeatherCodeMapper.WeatherCondition.Rain or WeatherCodeMapper.WeatherCondition.Drizzle =>
                (Color.FromArgb(0xFF, 0x15, 0x3A, 0x5A), Color.FromArgb(0xFF, 0x35, 0x6B, 0x88)),
            WeatherCodeMapper.WeatherCondition.Snow =>
                (Color.FromArgb(0xFF, 0x4B, 0x69, 0x7A), Color.FromArgb(0xFF, 0x5C, 0x72, 0x7E)),
            WeatherCodeMapper.WeatherCondition.Thunderstorm =>
                (Color.FromArgb(0xFF, 0x25, 0x21, 0x3E), Color.FromArgb(0xFF, 0x51, 0x4B, 0x74)),
            WeatherCodeMapper.WeatherCondition.Fog =>
                (Color.FromArgb(0xFF, 0x53, 0x62, 0x6F), Color.FromArgb(0xFF, 0x60, 0x71, 0x7E)),
            _ => (Color.FromArgb(0xFF, 0x28, 0x5F, 0x8E), Color.FromArgb(0xFF, 0x3C, 0x76, 0x94))
        };

        RichBackdropTopColor = top;
        RichBackdropBottomColor = bottom;

        bool needsLightText = UsesRichSkin && ShouldUseLightText(top, bottom);
        if (RichSkinUsesLightText != needsLightText)
        {
            RichSkinUsesLightText = needsLightText;
            OnPropertyChanged(nameof(RichSkinUsesLightText));
        }

        OnPropertyChanged(nameof(RichBackdropTopColor));
        OnPropertyChanged(nameof(RichBackdropBottomColor));
    }

    private void PopulateDailyForecast(WeatherDaily daily)
    {
        int count = Math.Min(daily.Time.Count, 7);
        bool requiresItemsSourceRefresh =
            DailyForecast.Count != count ||
            _cachedDailyForecastItemsSource.Length != count;

        // First pass: find the overall weekly min/max for the temperature range bar
        double weekMin = double.MaxValue, weekMax = double.MinValue;
        for (int i = 0; i < count; i++)
        {
            double tMax = i < daily.TemperatureMax.Count ? daily.TemperatureMax[i] : 0;
            double tMin = i < daily.TemperatureMin.Count ? daily.TemperatureMin[i] : 0;
            if (tMax > weekMax) weekMax = tMax;
            if (tMin < weekMin) weekMin = tMin;
        }
        double weekRange = weekMax - weekMin;
        if (weekRange < 1) weekRange = 1; // avoid division by zero

        string lang = _localizationService.CurrentCultureName;
        DateOnly today = DateOnly.FromDateTime(ResolveNowInLocation().DateTime);
        for (int i = 0; i < count; i++)
        {
            string dateStr = i < daily.Time.Count ? daily.Time[i] : string.Empty;
            int wmoCode = i < daily.WeatherCode.Count ? daily.WeatherCode[i] : 0;
            double tempMax = i < daily.TemperatureMax.Count ? daily.TemperatureMax[i] : 0;
            double tempMin = i < daily.TemperatureMin.Count ? daily.TemperatureMin[i] : 0;
            double precipProb = i < daily.PrecipitationProbabilityMax.Count ? daily.PrecipitationProbabilityMax[i] : 0;
            string dayLabel = ClassifyDayLabel(dateStr, today) switch
            {
                DayLabelKind.Today => _localizationService.T("Weather.Today"),
                DayLabelKind.Tomorrow => _localizationService.T("Weather.Tomorrow"),
                _ => ParseDateToDayLabel(dateStr, lang)
            };
    
            double barOffset = Math.Clamp((tempMin - weekMin) / weekRange, 0, 1);
            double barWidth = Math.Clamp((tempMax - tempMin) / weekRange, 0.04, 1); // minimum visible width
            string iconGlyph = WeatherCodeMapper.GetGlyph(wmoCode, isDay: true);
            ImageSource? icon = CreateIcon(wmoCode, isDay: true);
            string description = WeatherCodeMapper.GetDescription(wmoCode, _localizationService);
            string tempMaxText = FormatTemperature(tempMax);
            string tempMinText = FormatTemperature(tempMin);
            string precipitationText = $"{(int)precipProb}%";

            if (i < DailyForecast.Count)
            {
                WeatherDayViewModel existing = DailyForecast[i];
                bool barGeometryChanged =
                    Math.Abs(existing.TempBarOffset - barOffset) > 0.001 ||
                    Math.Abs(existing.TempBarWidth - barWidth) > 0.001;
                if (barGeometryChanged)
                {
                    // TempBarMarginConverter binds to the item DataContext itself, so
                    // replace the slot only when the relative bar geometry actually shifts.
                    DailyForecast[i] = new WeatherDayViewModel
                    {
                        DayLabel = dayLabel,
                        IconGlyph = iconGlyph,
                        Icon = icon,
                        Description = description,
                        TempMaxText = tempMaxText,
                        TempMinText = tempMinText,
                        PrecipitationText = precipitationText,
                        TempBarOffset = barOffset,
                        TempBarWidth = barWidth
                    };
                    requiresItemsSourceRefresh = true;
                }
                else
                {
                    existing.DayLabel = dayLabel;
                    existing.IconGlyph = iconGlyph;
                    existing.Icon = icon;
                    existing.Description = description;
                    existing.TempMaxText = tempMaxText;
                    existing.TempMinText = tempMinText;
                    existing.PrecipitationText = precipitationText;
                    existing.TempBarOffset = barOffset;
                    existing.TempBarWidth = barWidth;
                }
            }
            else
            {
                DailyForecast.Add(new WeatherDayViewModel
                {
                    DayLabel = dayLabel,
                    IconGlyph = iconGlyph,
                    Icon = icon,
                    Description = description,
                    TempMaxText = tempMaxText,
                    TempMinText = tempMinText,
                    PrecipitationText = precipitationText,
                    TempBarOffset = barOffset,
                    TempBarWidth = barWidth
                });
                requiresItemsSourceRefresh = true;
            }
        }

        while (DailyForecast.Count > count)
        {
            DailyForecast.RemoveAt(DailyForecast.Count - 1);
            requiresItemsSourceRefresh = true;
        }

        if (requiresItemsSourceRefresh)
        {
            _cachedDailyForecastItemsSource = [.. DailyForecast];
            OnPropertyChanged(nameof(DailyForecastItemsSource));
        }
    }

    private static readonly object s_svgIconCacheGate = new();
    private static readonly Dictionary<string, SvgImageSource> s_svgIconCache = new(StringComparer.Ordinal);

    internal static void ClearIconCache()
    {
        lock (s_svgIconCacheGate)
        {
            s_svgIconCache.Clear();
        }
    }

    // Left unset, SvgImageSource rasterizes at whatever size the layout asks for. The forecast
    // rows ask for 18 DIP, which at 125% scaling is 22.5 physical pixels, so the vector art lands
    // on a half-pixel edge and gets resampled. Rasterizing once at a fixed generous size keeps the
    // icons crisp at every layout size and matches how the widget title icons are decoded
    // (WidgetTitleIconImageSourceFactory).
    private const int WeatherIconRasterizePixels = 128;

    private ImageSource? CreateIcon(int wmoCode, bool isDay)
    {
        Uri uri = WeatherCodeMapper.GetIconUri(wmoCode, isDay, _iconStyle);
        string key = uri.AbsoluteUri;
        bool canShareOnUiThread = _dispatcherQueue?.HasThreadAccess == true;
        if (canShareOnUiThread)
        {
            lock (s_svgIconCacheGate)
            {
                if (s_svgIconCache.TryGetValue(key, out SvgImageSource? cached))
                {
                    return cached;
                }
            }
        }

        try
        {
            var created = new SvgImageSource(uri) { RasterizePixelWidth = WeatherIconRasterizePixels, RasterizePixelHeight = WeatherIconRasterizePixels };
            if (canShareOnUiThread)
            {
                lock (s_svgIconCacheGate)
                {
                    if (s_svgIconCache.Count >= 128)
                    {
                        s_svgIconCache.Clear();
                    }

                    s_svgIconCache[key] = created;
                }
            }

            return created;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Only reachable in hosts without a live XAML runtime (the
            // headless test host): SvgImageSource construction needs one.
            // The icon simply stays unmaterialized there.
            return null;
        }
    }

    private void PopulateHourlyForecast(
        WeatherHourly hourly,
        int? utcOffsetSeconds = null,
        string? timezone = null)
    {
        DateTimeOffset nowInLocation = ResolveTargetCityNow(utcOffsetSeconds, timezone, null);
        int currentIndex = FindCurrentHourIndex(hourly.Time, nowInLocation);
        int startIndex = currentIndex >= 0
            ? currentIndex
            : FindFirstHourAtOrAfter(hourly.Time, nowInLocation);
        int targetCount = Math.Max(0, Math.Min(24, hourly.Time.Count - startIndex));
        bool requiresItemsSourceRefresh =
            HourlyForecast.Count != targetCount ||
            _cachedHourlyForecastItemsSource.Length != targetCount;
        double textSize = this.ForecastHourTextSize;

        for (int i = 0; i < targetCount; i++)
        {
            int idx = startIndex + i;
            if (idx >= hourly.Time.Count)
            {
                targetCount = i;
                break;
            }

            string timeStr = hourly.Time[idx];
            double temp = idx < hourly.Temperature.Count ? hourly.Temperature[idx] : 0;
            double precip = idx < hourly.PrecipitationProbability.Count ? hourly.PrecipitationProbability[idx] : 0;
            int wmoCode = idx < hourly.WeatherCode.Count ? hourly.WeatherCode[idx] : 0;

            string hourLabel = FormatHourLabel(timeStr);
            bool isDaytime = IsDaytimeHour(timeStr);
            string temperatureText = FormatTemperature(temp);
            string precipitationText = precip > 0 ? $"{(int)precip}%" : "";
            string iconGlyph = WeatherCodeMapper.GetGlyph(wmoCode, isDaytime);
            ImageSource? icon = CreateIcon(wmoCode, isDaytime);
            bool isCurrentHour = idx == currentIndex;

            if (i < HourlyForecast.Count)
            {
                WeatherHourViewModel existing = HourlyForecast[i];
                existing.HourLabel = hourLabel;
                existing.TemperatureText = temperatureText;
                existing.PrecipitationText = precipitationText;
                existing.IconGlyph = iconGlyph;
                existing.Icon = icon;
                existing.IsCurrentHour = isCurrentHour;
                existing.ForecastHourTextSize = textSize;
            }
            else
            {
                HourlyForecast.Add(new WeatherHourViewModel
                {
                    HourLabel = hourLabel,
                    TemperatureText = temperatureText,
                    PrecipitationText = precipitationText,
                    IconGlyph = iconGlyph,
                    Icon = icon,
                    IsCurrentHour = isCurrentHour,
                    ForecastHourTextSize = textSize
                });
                requiresItemsSourceRefresh = true;
            }
        }

        while (HourlyForecast.Count > targetCount)
        {
            HourlyForecast.RemoveAt(HourlyForecast.Count - 1);
            requiresItemsSourceRefresh = true;
        }

        if (requiresItemsSourceRefresh)
        {
            _cachedHourlyForecastItemsSource = [.. HourlyForecast];
            OnPropertyChanged(nameof(HourlyForecastItemsSource));
        }
    }

    internal static int FindCurrentHourIndex(
        IReadOnlyList<string> times,
        int? utcOffsetSeconds = null,
        string? timezone = null,
        DateTimeOffset? utcNowOverride = null)
    {
        if (times.Count == 0)
        {
            return 0;
        }

        DateTimeOffset targetNow = ResolveTargetCityNow(utcOffsetSeconds, timezone, utcNowOverride);
        string nowPrefix = targetNow.ToString("yyyy-MM-ddTHH", System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < times.Count; i++)
        {
            if (!string.IsNullOrEmpty(times[i]) &&
                times[i].StartsWith(nowPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        DateTime targetWallClock = targetNow.DateTime;
        int lastAtOrBefore = -1;
        DateTime lastAtOrBeforeTime = default;
        int firstAfter = -1;

        for (int i = 0; i < times.Count; i++)
        {
            if (!DateTimeOffset.TryParse(
                    times[i],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out DateTimeOffset parsed))
            {
                continue;
            }

            DateTime slotWallClock = parsed.DateTime;
            if (slotWallClock <= targetWallClock)
            {
                lastAtOrBefore = i;
                lastAtOrBeforeTime = slotWallClock;
            }
            else if (firstAfter < 0)
            {
                firstAfter = i;
            }
        }

        if (lastAtOrBefore >= 0 &&
            (firstAfter >= 0 || targetWallClock - lastAtOrBeforeTime <= TimeSpan.FromHours(3)))
        {
            return lastAtOrBefore;
        }

        return firstAfter >= 0 ? firstAfter : 0;
    }

    private static DateTimeOffset ResolveTargetCityNow(
        int? utcOffsetSeconds,
        string? timezone,
        DateTimeOffset? utcNowOverride)
    {
        DateTimeOffset utcNow = (utcNowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (utcOffsetSeconds is int offsetSec and >= -18 * 3600 and <= 18 * 3600)
        {
            return utcNow.ToOffset(TimeSpan.FromSeconds(offsetSec));
        }

        if (!string.IsNullOrWhiteSpace(timezone) &&
            TimeZoneInfo.TryFindSystemTimeZoneById(timezone, out TimeZoneInfo? tz))
        {
            return TimeZoneInfo.ConvertTime(utcNow, tz);
        }

        return utcNowOverride?.ToLocalTime() ?? DateTimeOffset.Now;
    }

    internal static int FindCurrentHourIndex(List<string> times, DateTimeOffset now)
    {
        string prefix = now.ToString("yyyy-MM-ddTHH", CultureInfo.InvariantCulture);
        for (int i = 0; i < times.Count; i++)
        {
            if (times[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    internal static int FindFirstHourAtOrAfter(List<string> times, DateTimeOffset now)
    {
        string prefix = now.ToString("yyyy-MM-ddTHH", CultureInfo.InvariantCulture);
        for (int i = 0; i < times.Count; i++)
        {
            if (string.CompareOrdinal(times[i], prefix) >= 0)
            {
                return i;
            }
        }

        return 0;
    }

    internal enum DayLabelKind
    {
        Date,
        Today,
        Tomorrow
    }

    /// <summary>
    /// Decides whether a daily entry is today, tomorrow, or just a date. The daily
    /// arrays are positional, so an entry is only "today" when its own date says so.
    /// </summary>
    internal static DayLabelKind ClassifyDayLabel(string dateStr, DateOnly today)
    {
        if (!TryParseIsoDate(dateStr, out DateOnly date))
        {
            return DayLabelKind.Date;
        }

        if (date == today)
        {
            return DayLabelKind.Today;
        }

        return date == today.AddDays(1) ? DayLabelKind.Tomorrow : DayLabelKind.Date;
    }

    internal static bool TryParseIsoDate(string dateStr, out DateOnly date)
    {
        return DateOnly.TryParseExact(
            dateStr,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    /// <summary>
    /// Index of the entry that covers today, or 0 when the response does not cover
    /// today at all (a cache older than its own forecast window).
    /// </summary>
    internal static int ResolveTodayIndex(WeatherDaily daily, DateOnly today)
    {
        for (int i = 0; i < daily.Time.Count; i++)
        {
            if (TryParseIsoDate(daily.Time[i], out DateOnly date) && date == today)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>
    /// The forecast is expressed in the location's timezone. "Now" therefore has to be
    /// resolved there, otherwise a location in another timezone is shown the wrong
    /// hour, and a cached response is shown as if it were current.
    /// </summary>
    private DateTimeOffset ResolveNowInLocation() =>
        ResolveTargetCityNow(_weatherData?.UtcOffsetSeconds, _weatherData?.Timezone, null);

    private static bool IsDaytimeHour(string isoTime)
    {
        if (DateTimeOffset.TryParse(
                isoTime,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out DateTimeOffset dt))
        {
            return dt.Hour >= 6 && dt.Hour < 19;
        }

        return true;
    }

    private static string FormatHourLabel(string isoTime)
    {
        if (DateTimeOffset.TryParse(
                isoTime,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out DateTimeOffset dt))
        {
            return dt.Hour == 0 ? "0:00" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{dt.Hour}:00");
        }

        return string.Empty;
    }

    private static string FormatTime(string isoTime)
    {
        if (DateTimeOffset.TryParse(
                isoTime,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out DateTimeOffset dt))
        {
            return dt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }

        return string.Empty;
    }

    private static string ParseDateToDayLabel(string dateStr, string language)
    {
        if (DateTimeOffset.TryParse(
                dateStr,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out DateTimeOffset dt))
        {
            var culture = LocalizationService.GetGregorianCulture(language);
            return dt.ToString("ddd", culture);
        }

        return dateStr;
    }

    private string FormatTemperature(double celsius)
    {
        double value = _temperatureUnit == SettingsService.WeatherTemperatureUnitFahrenheit
            ? celsius * 9 / 5 + 32
            : celsius;
        string unit = _temperatureUnit == SettingsService.WeatherTemperatureUnitFahrenheit ? "\u00B0F" : "\u00B0C";
        return $"{Math.Round(value)}{unit}";
    }

    private string FormatWindSpeed(double kmh)
    {
        double value;
        string unit;
        if (_windSpeedUnit == SettingsService.WeatherWindSpeedUnitMs)
        {
            value = kmh / 3.6;
            unit = "m/s";
        }
        else if (_windSpeedUnit == SettingsService.WeatherWindSpeedUnitMph)
        {
            value = kmh / 1.609;
            unit = "mph";
        }
        else
        {
            value = kmh;
            unit = "km/h";
        }

        return $"{Math.Round(value, 1)} {unit}";
    }

    private string GetWindDirectionText(double direction)
    {
        string[] keys = ["Weather.Wind.N", "Weather.Wind.NE", "Weather.Wind.E", "Weather.Wind.SE", "Weather.Wind.S", "Weather.Wind.SW", "Weather.Wind.W", "Weather.Wind.NW"];
        // DEF-046: providers can emit negative or non-finite bearings; the
        // mapper folds those into a valid index instead of throwing.
        int index = WeatherWindDirectionMapper.ResolveIndex(direction);
        return _localizationService.T(keys[index]);
    }

    /// <summary>
    /// P2-1: Refines the IP-location city name by looking up the nearest city
    /// in the local database. If a close match is found (within 80 km),
    /// returns the localized database name; otherwise keeps the original.
    /// </summary>
    private static string RefineLocationName(double lat, double lon, string originalName, string language)
    {
        try
        {
            var nearest = Services.CitySearchService.GetNearestCityName(lat, lon, language);
            if (!string.IsNullOrEmpty(nearest))
            {
                App.Log($"[Weather] Refined location name: '{originalName}' → '{nearest}'");
                return nearest;
            }
        }
        catch (Exception ex)
        {
            App.Log($"[Weather] RefineLocationName failed: {ex.Message}");
        }

        return originalName;
    }
}
