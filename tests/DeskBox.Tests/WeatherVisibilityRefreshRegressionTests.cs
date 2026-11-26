using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Channels;
using DeskBox.Models;
using DeskBox.Services;
using DeskBox.ViewModels;

namespace DeskBox.Tests;

public sealed class WeatherVisibilityRefreshRegressionTests
{
    [Fact]
    public async Task HiddenLocationChange_InvalidatesAutoFallbackTupleWithoutNetwork()
    {
        await using var fixture = await WeatherFixture.CreateAsync(autoLocation: true);
        fixture.Reveal();
        Assert.True(fixture.ViewModel.HasData);
        fixture.Hide();

        fixture.Settings.Settings.WeatherCityName = "Changed auto fallback";
        await fixture.Settings.SaveAsync();

        Assert.False(fixture.ViewModel.HasData);
        Assert.Empty(fixture.ViewModel.LocationDisplay);
        Assert.Equal(0, fixture.Handler.RequestCount);

        // Keep the HTTP fixture independent of the machine's real Windows
        // location provider while still proving the auto-mode tuple invalidated.
        await fixture.SetManualLocationAsync(30, 40, "City B");
        fixture.Reveal();
        PendingRequest request = await fixture.Handler.NextAsync();
        request.AssertCoordinates(30, 40);
        request.CompleteForecast(32);
        await fixture.WaitForForecastAsync("City B", 32);
        Assert.Equal(1, fixture.Handler.RequestCount);
    }

    [Fact]
    public async Task HiddenLocationChange_BypassesPreviousSuccessIntervalAndFailureBackoff()
    {
        foreach (bool failPreviousRefresh in new[] { false, true })
        {
            await using var fixture = await WeatherFixture.CreateAsync();
            fixture.Reveal();
            if (failPreviousRefresh)
            {
                Task failedRefresh = fixture.ViewModel.RefreshAsync(forceRefresh: true);
                (await fixture.Handler.NextAsync()).Fail();
                (await fixture.Handler.NextAsync()).Fail();
                await failedRefresh;
            }

            int previousRequests = fixture.Handler.RequestCount;
            fixture.Hide();
            await fixture.SetManualLocationAsync(31, 41, "City B");
            Assert.Equal(previousRequests, fixture.Handler.RequestCount);
            fixture.Reveal();

            PendingRequest request = await fixture.Handler.NextAsync();
            request.AssertCoordinates(31, 41);
            request.CompleteForecast(33);
            await fixture.WaitForForecastAsync("City B", 33);
            Assert.Equal(previousRequests + 1, fixture.Handler.RequestCount);
        }
    }

    [Fact]
    public async Task InFlightHideShow_ReplaysExplicitRefreshWithoutPublishingRetiredResult()
    {
        await using var fixture = await WeatherFixture.CreateAsync();
        fixture.Reveal();
        var temperatures = new ConcurrentQueue<string>();
        fixture.ViewModel.PropertyChanged += RecordTemperature;
        Task oldRefresh = fixture.ViewModel.RefreshAsync(forceRefresh: true);
        PendingRequest oldRequest = await fixture.Handler.NextAsync();

        fixture.Hide();
        fixture.Reveal();
        oldRequest.CompleteForecast(27);
        PendingRequest restoredRequest = await fixture.Handler.NextAsync();
        await oldRefresh;
        Assert.Equal("21\u00B0C", fixture.ViewModel.CurrentTemperatureText);
        restoredRequest.AssertCoordinates(10, 20);
        restoredRequest.CompleteForecast(32);
        await fixture.WaitForForecastAsync("City A", 32);

        Assert.DoesNotContain("27\u00B0C", temperatures);
        Assert.Equal(2, fixture.Handler.RequestCount);

        void RecordTemperature(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(WeatherWidgetViewModel.CurrentTemperatureText))
            {
                temperatures.Enqueue(fixture.ViewModel.CurrentTemperatureText);
            }
        }
    }

    [Fact]
    public async Task InFlightCompletionWhileHidden_DefersReplayUntilReveal()
    {
        await using var fixture = await WeatherFixture.CreateAsync(seedForecast: false);
        fixture.Reveal();
        PendingRequest oldRequest = await fixture.Handler.NextAsync();
        fixture.Hide();

        oldRequest.CompleteForecast(27);
        await WaitUntilAsync(() => !fixture.ViewModel.IsRefreshing);
        Assert.Equal(1, fixture.Handler.RequestCount);
        Assert.False(fixture.ViewModel.HasData);

        fixture.Reveal();
        // The completed service snapshot can fulfill this ordinary restore;
        // the first screen must be populated even without a second HTTP call.
        await fixture.WaitForForecastAsync("City A", 27);
        Assert.Equal(1, fixture.Handler.RequestCount);
    }

    [Fact]
    public async Task RetiredGeocode_DoesNotWriteOldCoordinatesOrRequestOldForecast()
    {
        await using var fixture = await WeatherFixture.CreateAsync();
        fixture.Reveal();
        await fixture.SetManualLocationAsync(0, 0, "Old unresolved city");
        PendingRequest oldGeocode = await fixture.Handler.NextAsync();
        Assert.Equal("Old unresolved city", oldGeocode.QueryValue("name"));

        await fixture.SetManualLocationAsync(30, 40, "City B");
        oldGeocode.CompleteJson("""
            {"results":[{"name":"Old resolved city","country":"XX","latitude":11,"longitude":22}]}
            """);
        PendingRequest currentForecast = await fixture.Handler.NextAsync();
        currentForecast.AssertCoordinates(30, 40);
        Assert.Equal(30, fixture.Settings.Settings.WeatherLatitude);
        Assert.Equal(40, fixture.Settings.Settings.WeatherLongitude);
        Assert.Equal("City B", fixture.Settings.Settings.WeatherCityName);
        currentForecast.CompleteForecast(32);
        await fixture.WaitForForecastAsync("City B", 32);
        Assert.Equal(2, fixture.Handler.RequestCount);
    }

    [Fact]
    public async Task RetiredFailure_DoesNotBackoffPendingOrdinaryRestore()
    {
        await using var fixture = await WeatherFixture.CreateAsync(staleForecast: true);
        fixture.Reveal();
        PendingRequest oldPrimary = await fixture.Handler.NextAsync();
        fixture.Hide();
        fixture.Reveal();
        oldPrimary.Fail();
        (await fixture.Handler.NextAsync()).Fail();

        // The retired dual-provider failure must not impose a new backoff
        // before the ordinary restore can fetch the still-stale snapshot.
        PendingRequest restoredRequest = await fixture.Handler.NextAsync();
        restoredRequest.AssertCoordinates(10, 20);
        restoredRequest.CompleteForecast(32);
        await fixture.WaitForForecastAsync("City A", 32);
        Assert.Equal(3, fixture.Handler.RequestCount);
    }

    [Fact]
    public async Task HiddenChangesAndExplicitRequests_CoalesceLatestCityAndUserOutcome()
    {
        await using var fixture = await WeatherFixture.CreateAsync();
        fixture.Reveal();
        Task oldRefresh = fixture.ViewModel.RefreshAsync(forceRefresh: true);
        PendingRequest oldRequest = await fixture.Handler.NextAsync();
        fixture.Hide();
        await fixture.SetManualLocationAsync(30, 40, "City B");
        await fixture.SetManualLocationAsync(50, 60, "City C");
        await fixture.ViewModel.RefreshAsync(userTriggered: true);
        await fixture.ViewModel.RefreshAsync(forceRefresh: true);
        Assert.Equal(1, fixture.Handler.RequestCount);
        fixture.Reveal();

        oldRequest.CompleteForecast(27);
        PendingRequest currentRequest = await fixture.Handler.NextAsync();
        await oldRefresh;
        currentRequest.AssertCoordinates(50, 60);
        currentRequest.CompleteForecast(33);
        await fixture.WaitForForecastAsync("City C", 33);
        await WaitUntilAsync(() => fixture.ViewModel.ShowRefreshStatus);
        Assert.True(fixture.ViewModel.LastRefreshStatusSucceeded);
        Assert.Equal(2, fixture.Handler.RequestCount);
    }

    [Fact]
    public async Task OrdinaryActivationAndReveal_RespectFreshCacheAndFailureBackoff()
    {
        await using var fixture = await WeatherFixture.CreateAsync();
        fixture.Reveal();
        fixture.ViewModel.OnActivated();
        fixture.Hide();
        fixture.Reveal();
        await fixture.ViewModel.RefreshAsync();
        Assert.Equal(0, fixture.Handler.RequestCount);
        Assert.True(fixture.ViewModel.HasData);

        Task failedRefresh = fixture.ViewModel.RefreshAsync(userTriggered: true);
        (await fixture.Handler.NextAsync()).Fail();
        (await fixture.Handler.NextAsync()).Fail();
        await failedRefresh;
        Assert.False(fixture.ViewModel.LastRefreshStatusSucceeded);
        fixture.ViewModel.OnActivated();
        fixture.Hide();
        fixture.Reveal();
        await fixture.ViewModel.RefreshAsync();

        Assert.Equal(2, fixture.Handler.RequestCount);
        Assert.True(fixture.ViewModel.HasData);
        Assert.Equal("City A", fixture.ViewModel.LocationDisplay);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class WeatherFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly HttpClient _client;

        private WeatherFixture(
            string root,
            SettingsService settings,
            ControlledHttpHandler handler,
            HttpClient client,
            WeatherWidgetViewModel viewModel)
        {
            _root = root;
            Settings = settings;
            Handler = handler;
            _client = client;
            ViewModel = viewModel;
        }

        public SettingsService Settings { get; }
        public ControlledHttpHandler Handler { get; }
        public WeatherWidgetViewModel ViewModel { get; }

        public static async Task<WeatherFixture> CreateAsync(
            bool autoLocation = false,
            bool staleForecast = false,
            bool seedForecast = true)
        {
            string root = Path.Combine(Path.GetTempPath(), "DeskBoxTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var settings = new SettingsService(Path.Combine(root, "settings"));
            settings.Settings.Language = SettingsService.LanguageEnglish;
            settings.Settings.WeatherAutoLocation = autoLocation;
            settings.Settings.WeatherLatitude = 10;
            settings.Settings.WeatherLongitude = 20;
            settings.Settings.WeatherCityName = "City A";
            settings.Settings.WeatherRefreshIntervalMinutes = 30;
            settings.Settings.WeatherTemperatureUnit = SettingsService.WeatherTemperatureUnitCelsius;
            var store = new WeatherCacheStore(Path.Combine(root, WeatherCacheStore.FileName));
            if (seedForecast)
            {
                Assert.True(await store.SaveForecastAsync(new WeatherCachedForecast
                {
                    Latitude = 10,
                    Longitude = 20,
                    LocationName = "City A",
                    RequestedSource = SettingsService.WeatherDataSourceMsn,
                    ActualSource = SettingsService.WeatherDataSourceMsn,
                    FetchedAtUtc = DateTimeOffset.UtcNow.AddMinutes(staleForecast ? -120 : -1),
                    Data = new WeatherData
                    {
                        Latitude = 10,
                        Longitude = 20,
                        Current = new WeatherCurrent { Temperature = 21, IsDay = 1 }
                    }
                }));
            }
            var handler = new ControlledHttpHandler();
            var client = new HttpClient(handler);
            var viewModel = new WeatherWidgetViewModel(
                new WidgetConfig { Id = Guid.NewGuid().ToString("N"), Name = "Weather", WidgetKind = WidgetKind.Weather },
                new WeatherService(store, client),
                new LocalizationService(settings),
                settings,
                dispatcherQueue: null);
            await viewModel.InitializeAsync();
            return new WeatherFixture(root, settings, handler, client, viewModel);
        }

        public void Reveal()
        {
            ViewModel.OnWindowVisibilityChanged(true);
            ViewModel.OnWindowRevealCompleted();
        }

        public void Hide() => ViewModel.OnWindowVisibilityChanged(false);

        public async Task SetManualLocationAsync(double latitude, double longitude, string city)
        {
            Settings.Settings.WeatherAutoLocation = false;
            Settings.Settings.WeatherLatitude = latitude;
            Settings.Settings.WeatherLongitude = longitude;
            Settings.Settings.WeatherCityName = city;
            await Settings.SaveAsync();
        }

        public Task WaitForForecastAsync(string city, int temperature) => WaitUntilAsync(() =>
            ViewModel.HasData &&
            !ViewModel.IsRefreshing &&
            ViewModel.LocationDisplay == city &&
            ViewModel.CurrentTemperatureText == $"{temperature}\u00B0C");

        public async ValueTask DisposeAsync()
        {
            ViewModel.Dispose();
            _client.Dispose();
            await Settings.FlushPendingSaveAsync(notifySubscribers: false);
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class ControlledHttpHandler : HttpMessageHandler
    {
        private readonly Channel<PendingRequest> _requests = Channel.CreateUnbounded<PendingRequest>();
        private readonly ConcurrentBag<PendingRequest> _allRequests = [];
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var pending = new PendingRequest(request.RequestUri!);
            _allRequests.Add(pending);
            Interlocked.Increment(ref _requestCount);
            await _requests.Writer.WriteAsync(pending, cancellationToken);
            return await pending.Response.Task.WaitAsync(cancellationToken);
        }

        public async Task<PendingRequest> NextAsync() =>
            await _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (PendingRequest request in _allRequests)
                {
                    request.Response.TrySetCanceled();
                }
                _requests.Writer.TryComplete();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class PendingRequest(Uri uri)
    {
        public TaskCompletionSource<HttpResponseMessage> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? QueryValue(string key) => uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(parts => Uri.UnescapeDataString(parts[0]) == key)
            .Select(parts => parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : string.Empty)
            .FirstOrDefault();

        public void AssertCoordinates(double latitude, double longitude)
        {
            Assert.Equal(latitude, double.Parse(QueryValue("lat") ?? QueryValue("latitude")!, CultureInfo.InvariantCulture));
            Assert.Equal(longitude, double.Parse(QueryValue("lon") ?? QueryValue("longitude")!, CultureInfo.InvariantCulture));
        }

        public void CompleteForecast(int temperature)
        {
            string json = uri.Host == "api.msn.com"
                ? """
                    {"value":[{"responses":[{"weather":[{"current":{"temp":$temperature,"cap":"Clear","daytime":"d"}}]}]}]}
                    """
                : """
                    {"latitude":$latitude,"longitude":$longitude,"current":{"temperature_2m":$temperature,"weather_code":0,"is_day":1}}
                    """;
            CompleteJson(json
                .Replace("$temperature", temperature.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("$latitude", QueryValue("latitude") ?? "0", StringComparison.Ordinal)
                .Replace("$longitude", QueryValue("longitude") ?? "0", StringComparison.Ordinal));
        }

        public void CompleteJson(string json) => Response.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        public void Fail() => Response.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
