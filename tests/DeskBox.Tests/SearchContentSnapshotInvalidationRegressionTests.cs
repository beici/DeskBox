using DeskBox.Models;
using DeskBox.Services;

namespace DeskBox.Tests;

public sealed class SearchContentSnapshotInvalidationRegressionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private const string Query = "widget: snapshotprobe";
    private const string BeforeTitle = "snapshotprobe beforewrite";
    private const string AfterTitle = "snapshotprobe afterwrite";

    [Theory]
    [InlineData("add")]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task StoreChangeAfterRead_IsVisibleInTheNextQuery(string mutation)
    {
        string[] before = mutation == "add" ? [] : [BeforeTitle];
        string[] after = mutation == "delete" ? [] : [AfterTitle];
        await using SearchFixture fixture = await SearchFixture.CreateAsync(before);

        Task<SearchResponse> readingOldSnapshot = fixture.SearchAsync();
        await fixture.Barrier.Entered.WaitAsync(TestTimeout);
        await fixture.SaveRecordTitlesAsync(after);
        fixture.Barrier.Release();

        // The paused build really read the old data. Its publication must not
        // acknowledge the store change that happened after those reads.
        AssertRecordTitles(await readingOldSnapshot.WaitAsync(TestTimeout), before);
        AssertRecordTitles(await fixture.SearchAsync().WaitAsync(TestTimeout), after);
        Assert.Equal(2, fixture.Barrier.BuildCount);

        AssertRecordTitles(await fixture.SearchAsync().WaitAsync(TestTimeout), after);
        Assert.Equal(2, fixture.Barrier.BuildCount);
    }

    [Fact]
    public async Task CancellingOneWaiter_PreservesTheSharedRefreshAndLaterStoreChange()
    {
        await using SearchFixture fixture = await SearchFixture.CreateAsync(BeforeTitle);
        using var queryCancellation = new CancellationTokenSource();

        Task<SearchResponse> cancelledQuery = fixture.SearchAsync(queryCancellation.Token);
        await fixture.Barrier.Entered.WaitAsync(TestTimeout);
        Task<SearchResponse> survivingQuery = fixture.SearchAsync();
        Assert.False(survivingQuery.IsCompleted);
        Assert.Equal(1, fixture.Barrier.BuildCount);

        queryCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelledQuery.WaitAsync(TestTimeout));
        Assert.False(fixture.Barrier.LifetimeToken.IsCancellationRequested);

        await fixture.SaveRecordTitlesAsync(AfterTitle);
        fixture.Barrier.Release();

        AssertRecordTitles(await survivingQuery.WaitAsync(TestTimeout), [BeforeTitle]);
        Assert.Equal(1, fixture.Barrier.BuildCount);
        AssertRecordTitles(await fixture.SearchAsync().WaitAsync(TestTimeout), [AfterTitle]);
        Assert.Equal(2, fixture.Barrier.BuildCount);
    }

    [Fact]
    public async Task ClearingCachesDuringBuild_DiscardsTheOldSnapshotAndRebuildsOnNextQuery()
    {
        await using SearchFixture fixture = await SearchFixture.CreateAsync(BeforeTitle);

        Task<SearchResponse> readingOldSnapshot = fixture.SearchAsync();
        await fixture.Barrier.Entered.WaitAsync(TestTimeout);
        fixture.Engine.ReleaseColdHiddenCaches();
        await fixture.SaveRecordTitlesAsync(AfterTitle);
        fixture.Barrier.Release();

        AssertRecordTitles(await readingOldSnapshot.WaitAsync(TestTimeout), []);
        AssertRecordTitles(await fixture.SearchAsync().WaitAsync(TestTimeout), [AfterTitle]);
        Assert.Equal(2, fixture.Barrier.BuildCount);
    }

    private static void AssertRecordTitles(SearchResponse response, string[] expected) =>
        Assert.Equal(
            expected,
            response.RankedItems
                .Where(item => item.Kind == SearchResultKind.CustomWidget &&
                               item.CustomWidgetId == SearchFixture.WidgetId &&
                               item.CustomWidgetItemId == SearchFixture.RecordId)
                .Select(item => item.Title)
                .ToArray());

    private sealed class SnapshotPublishBarrier
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _buildCount;

        public Task Entered => _entered.Task;
        public int BuildCount => Volatile.Read(ref _buildCount);
        public CancellationToken LifetimeToken { get; private set; }

        public async Task BeforePublishAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _buildCount) != 1)
            {
                return;
            }

            LifetimeToken = cancellationToken;
            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class SearchFixture : IAsyncDisposable
    {
        public const string WidgetId = "snapshot-regression-widget";
        public const string RecordId = "snapshot-regression-record";
        private readonly string _root;
        private readonly CustomWidgetDataStore _store;
        private readonly QuickCaptureStore _quickCaptureStore;
        private readonly List<Task<SearchResponse>> _queries = [];

        private SearchFixture()
        {
            _root = Path.Combine(Path.GetTempPath(), $"deskbox-search-snapshot-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_root);
            var settings = new SettingsService(Path.Combine(_root, "settings"));
            settings.Settings.Search.SearchIncludeDeskBoxContent = true;
            settings.Settings.WidgetLayout.Widgets.Add(new WidgetConfig
            {
                Id = WidgetId,
                Name = "Snapshot regression widget",
                WidgetKind = WidgetKind.Custom
            });

            string widgetsRoot = Path.Combine(_root, "data");
            _store = new CustomWidgetDataStore(WidgetId, rootDataDirectory: widgetsRoot);
            _quickCaptureStore = new QuickCaptureStore(Path.Combine(_root, "quick-capture"));
            Engine = new SearchEngineService(
                settings,
                new LocalizationService(settings),
                new EverythingSearchService(settings),
                new QuickCaptureService(_quickCaptureStore),
                customWidgetsRootDataDirectory: widgetsRoot);
        }

        public SearchEngineService Engine { get; }
        public SnapshotPublishBarrier Barrier { get; } = new();

        public static async Task<SearchFixture> CreateAsync(params string[] initialTitles)
        {
            var fixture = new SearchFixture();
            try
            {
                const string manifest = """
                    {
                      "schemaVersion": 1,
                      "id": "custom.snapshot-regression",
                      "name": "Snapshot regression widget",
                      "collections": { "records": { "maxItems": 10 } },
                      "root": "main",
                      "elements": { "main": { "type": "Text", "text": "Records" } }
                    }
                    """;
                await fixture._store.WriteWorkspaceBundleAsync(manifest, logicJs: null, locales: null);
                await fixture.SaveRecordTitlesAsync(initialTitles);
                await fixture._quickCaptureStore.SaveAsync(new QuickCaptureStoreData());
                fixture.Engine.BeforeDeskBoxContentSnapshotPublishAsync = fixture.Barrier.BeforePublishAsync;
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public Task<SearchResponse> SearchAsync(CancellationToken cancellationToken = default)
        {
            Task<SearchResponse> query = Engine.SearchAsync(Query, cancellationToken);
            _queries.Add(query);
            return query;
        }

        public Task SaveRecordTitlesAsync(params string[] titles)
        {
            var payload = new CustomWidgetStorePayload();
            payload.Collections["records"] = titles.Select(title => new CustomWidgetRecord
            {
                Id = RecordId,
                Fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["title"] = title
                }
            }).ToList();
            return _store.SaveAsync(payload);
        }

        public async ValueTask DisposeAsync()
        {
            Barrier.Release();
            Engine.Dispose();
            try
            {
                await Task.WhenAll(_queries).WaitAsync(TestTimeout);
            }
            catch
            {
                // A cancelled query or an earlier assertion must not prevent cleanup.
            }

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
