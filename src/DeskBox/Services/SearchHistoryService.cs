using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Models;

namespace DeskBox.Services;

/// <summary>
/// Persists recent search queries (history) and user-pinned queries (favorites).
/// History is recorded automatically as the user searches; favorites are toggled
/// explicitly and always surface ahead of history in the empty-state view.
/// </summary>
public sealed partial class SearchHistoryService
{
    private const int MaxHistoryEntries = 20;
    private const int MaxRecentResultEntries = 12;
    private const int MaxFrecencyPoolEntries = 48;

    private readonly record struct FrecencyEntry(
        int UseCount,
        long LastUsedUtcTicks,
        int RankIndex);

    private static readonly Dictionary<string, FrecencyEntry> EmptyFrecencySnapshot =
        new(0, StringComparer.OrdinalIgnoreCase);

    private readonly string _storePath;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private long _saveVersion;
    private long _flushedVersion;
    private PersistedData _data = new();
    private volatile Dictionary<string, FrecencyEntry> _frecencySnapshot = EmptyFrecencySnapshot;

    // Serial write chain shared by every store instance (the default
    // constructor path always points at the same file, and tests add
    // more instances): each enqueued link awaits its predecessor, so
    // snapshots reach the disk in mutation order and the file always
    // settles on the newest state instead of interleaving writes.
    private static readonly object s_chainLock = new();
    private static Task s_writeChain = Task.CompletedTask;

    public SearchHistoryService()
        : this(Path.Combine(
            DeskBoxDataPathService.Current.DataDirectory,
            "search-history.json"))
    {
    }

    internal SearchHistoryService(string storePath)
    {
        _storePath = storePath;
        Load();
    }

    /// <summary>Raised whenever the recent-query list changes (record/clear).</summary>
    public event Action? RecentQueriesChanged;

    /// <summary>Raised whenever any history list changes (recent, favorites, or recently opened items).</summary>
    public event Action? HistoryChanged;

    /// <summary>Most recent queries, newest first.</summary>
    public IReadOnlyList<string> RecentQueries
    {
        get { lock (_gate) { return [.. _data.Recent]; } }
    }

    /// <summary>User-pinned queries, in pin order.</summary>
    public IReadOnlyList<string> FavoriteQueries
    {
        get { lock (_gate) { return [.. _data.Favorites]; } }
    }

    /// <summary>Results the user actually opened, newest first.</summary>
    public IReadOnlyList<SearchRecommendationItem> RecentResults
    {
        get
        {
            lock (_gate)
            {
                return _data.RecentResults
                    .Take(MaxRecentResultEntries)
                    .Select(item => item.ToRecommendation())
                    .ToList();
            }
        }
    }

    /// <summary>
    /// Computes a lightweight Frecency (frequency × recency) score boost (0..32)
    /// for a candidate result identity based on user launches in this workspace.
    /// </summary>
    public double GetFrecencyBoost(string? identityKey) =>
        GetFrecencyBoost(identityKey, DateTimeOffset.UtcNow);

    internal double GetFrecencyBoost(string? identityKey, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(identityKey))
        {
            return 0;
        }

        if (!_frecencySnapshot.TryGetValue(identityKey, out FrecencyEntry matched))
        {
            return 0;
        }

        int useCount = matched.UseCount;
        long lastUsedUtcTicks = matched.LastUsedUtcTicks;
        int rankIndex = matched.RankIndex;

        double frequencyFactor = Math.Min(16.0, 5.0 + (Math.Log2(useCount) * 4.5));
        double recencyMultiplier;
        if (lastUsedUtcTicks > 0)
        {
            double ageHours = Math.Max(0, (nowUtc.UtcTicks - lastUsedUtcTicks) / (double)TimeSpan.TicksPerHour);
            recencyMultiplier = ageHours switch
            {
                <= 4.0 => 2.0,
                <= 24.0 => 1.65,
                <= 72.0 => 1.35,
                <= 168.0 => 1.1,
                <= 720.0 => 0.8,
                _ => 0.5
            };
        }
        else
        {
            // Legacy records without timestamps fall back to ordinal position decay.
            recencyMultiplier = Math.Max(0.6, 1.5 - (rankIndex * 0.08));
        }

        return Math.Clamp(frequencyFactor * recencyMultiplier, 0.0, 32.0);
    }

    /// <summary>
    /// Records a query into history (deduplicated, newest first, capped).
    /// </summary>
    public void RecordQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        string normalized = query.Trim();
        if (normalized.Length == 0)
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            _data.Recent.RemoveAll(q => string.Equals(q, normalized, StringComparison.OrdinalIgnoreCase));
            _data.Recent.Insert(0, normalized);
            if (_data.Recent.Count > MaxHistoryEntries)
            {
                _data.Recent.RemoveRange(MaxHistoryEntries, _data.Recent.Count - MaxHistoryEntries);
            }

            changed = true;
        }

        if (changed)
        {
            Save();
            RecentQueriesChanged?.Invoke();
            HistoryChanged?.Invoke();
        }
    }

    /// <summary>
    /// Records a result only after the user executes it. File modification time is not
    /// treated as usage; this keeps the empty state free of downloads and cache churn.
    /// Clipboard items are excluded so copied secrets or transient text never leak into search-history.json.
    /// </summary>
    public void RecordResult(SearchResultItem? item)
    {
        if (item is null ||
            item.Kind is SearchResultKind.Action or
                         SearchResultKind.History or
                         SearchResultKind.Favorite or
                         SearchResultKind.Clipboard)
        {
            return;
        }

        var stored = PersistedResult.From(item);
        long nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        lock (_gate)
        {
            int existingIndex = _data.RecentResults.FindIndex(existing =>
                string.Equals(existing.Identity, stored.Identity, StringComparison.OrdinalIgnoreCase));
            int nextUseCount = 1;
            if (existingIndex >= 0)
            {
                nextUseCount = Math.Min(10_000, Math.Max(1, _data.RecentResults[existingIndex].UseCount) + 1);
                _data.RecentResults.RemoveAt(existingIndex);
            }

            stored.UseCount = nextUseCount;
            stored.LastUsedUtcTicks = nowTicks;
            _data.RecentResults.Insert(0, stored);
            if (_data.RecentResults.Count > MaxFrecencyPoolEntries)
            {
                _data.RecentResults.RemoveRange(
                    MaxFrecencyPoolEntries,
                    _data.RecentResults.Count - MaxFrecencyPoolEntries);
            }

            RebuildFrecencySnapshotUnderGate();
        }

        Save();
        HistoryChanged?.Invoke();
    }

    /// <summary>
    /// Removes one query from recent history while preserving pinned favorites and
    /// recently-opened result cards.
    /// </summary>
    public bool RemoveRecentQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        bool changed;
        lock (_gate)
        {
            changed = _data.Recent.RemoveAll(
                existing => string.Equals(existing, query.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (!changed)
        {
            return false;
        }

        Save();
        RecentQueriesChanged?.Invoke();
        HistoryChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Toggles a query in favorites. Returns true if the query is now a favorite.
    /// </summary>
    public bool ToggleFavorite(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        string normalized = query.Trim();
        bool isFavorite;
        lock (_gate)
        {
            int existing = _data.Favorites.FindIndex(
                q => string.Equals(q, normalized, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                _data.Favorites.RemoveAt(existing);
                isFavorite = false;
            }
            else
            {
                _data.Favorites.Insert(0, normalized);
                isFavorite = true;
            }
        }

        Save();
        HistoryChanged?.Invoke();
        return isFavorite;
    }

    public bool IsFavorite(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        string normalized = query.Trim();
        lock (_gate)
        {
            return _data.Favorites.Any(
                q => string.Equals(q, normalized, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Clears all recent search history (pinned favorites are preserved) and persists.
    /// </summary>
    public void ClearRecentHistory()
    {
        lock (_gate)
        {
            if (_data.Recent.Count == 0)
            {
                return;
            }

            _data.Recent.Clear();
        }

        Save();
        RecentQueriesChanged?.Invoke();
        HistoryChanged?.Invoke();
    }

    public void ClearAllHistory()
    {
        lock (_gate)
        {
            _data.Recent.Clear();
            _data.Favorites.Clear();
            _data.RecentResults.Clear();
            _frecencySnapshot = EmptyFrecencySnapshot;
        }

        Save();
        RecentQueriesChanged?.Invoke();
        HistoryChanged?.Invoke();
    }

    private void RebuildFrecencySnapshotUnderGate()
    {
        int count = _data.RecentResults.Count;
        if (count == 0)
        {
            _frecencySnapshot = EmptyFrecencySnapshot;
            return;
        }

        var map = new Dictionary<string, FrecencyEntry>(count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            PersistedResult entry = _data.RecentResults[i];
            if (!string.IsNullOrWhiteSpace(entry.Identity) && !map.ContainsKey(entry.Identity))
            {
                map[entry.Identity] = new FrecencyEntry(
                    Math.Max(1, entry.UseCount),
                    entry.LastUsedUtcTicks,
                    i);
            }
        }

        _frecencySnapshot = map.Count == 0 ? EmptyFrecencySnapshot : map;
    }

    private void Load()
    {
        // Shared persistence path: primary read, corrupt-file quarantine and
        // .bak recovery with defaults as the last resort. The constructor
        // contract stays synchronous, so the tiny bootstrap read is bridged
        // on a pool thread — its continuations never depend on the caller's
        // context, and blocking matches the previous synchronous file read.
        _data = Task.Run(
                () => ResilientJsonStore.LoadAsync(
                    _storePath,
                    DeserializeStore,
                    () => new PersistedData(),
                    "SearchHistory"))
            .GetAwaiter()
            .GetResult();
        RebuildFrecencySnapshotUnderGate();
    }

    private static PersistedData DeserializeStore(string json)
    {
        PersistedData? data = JsonSerializer.Deserialize(
            json,
            SearchHistoryJsonContext.Default.PersistedData) ??
            throw new InvalidDataException("DeskBox search history JSON is empty.");
        data.Recent ??= [];
        data.Favorites ??= [];
        data.RecentResults ??= [];
        data.Recent.RemoveAll(string.IsNullOrWhiteSpace);
        data.Favorites.RemoveAll(string.IsNullOrWhiteSpace);
        data.RecentResults.RemoveAll(static result => result is null || string.IsNullOrWhiteSpace(result.Title));
        foreach (PersistedResult result in data.RecentResults) result.Identity ??= string.Empty;
        return data;
    }

    private void Save()
    {
        long version = Interlocked.Increment(ref _saveVersion);
        Task pending;
        lock (s_chainLock)
        {
            Task predecessor = s_writeChain;
            pending = s_writeChain = Task.Run(async () =>
            {
                await predecessor.ConfigureAwait(false);
                await FlushPendingSaveAsync(version).ConfigureAwait(false);
            });
        }
        // UI callers enqueue; synchronous callers retain an observable durable commit.
        // Both paths share the shutdown drain and the same write ordering.
        if (!TryShouldOffloadSaveFromUiThread()) pending.GetAwaiter().GetResult();
    }

    private static bool TryShouldOffloadSaveFromUiThread()
    {
        try
        {
            return Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread() is not null;
        }
        catch
        {
            return false;
        }
    }

    private async Task FlushPendingSaveAsync(long requestedVersion)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (requestedVersion <= Volatile.Read(ref _flushedVersion))
            {
                return;
            }

            long latestVersion = Volatile.Read(ref _saveVersion);
            PersistHistoryToDisk(CaptureSnapshot());
            Volatile.Write(ref _flushedVersion, latestVersion);
        }
        catch (Exception ex)
        {
            App.Log($"[SearchHistory] Failed to save history: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private PersistedData CaptureSnapshot()
    {
        lock (_gate)
        {
            return new PersistedData
            {
                Recent = [.. _data.Recent],
                Favorites = [.. _data.Favorites],
                RecentResults = [.. _data.RecentResults]
            };
        }
    }

    private void PersistHistoryToDisk(PersistedData snapshot)
    {
        ResilientJsonStore.SaveAsync(_storePath, async tempPath =>
        {
            await using var stream = new FileStream(tempPath, FileMode.Create,
                FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
            await JsonSerializer.SerializeAsync(stream, snapshot,
                SearchHistoryJsonContext.Default.PersistedData).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Blocks until every history write enqueued so far — by any store
    /// instance — has finished. The chain runs on pool threads, so a
    /// caller on any thread (including the UI thread during the shutdown
    /// settings flush) waits without deadlock, and the chain never
    /// faults, so this rethrows nothing. This is the drain the shutdown
    /// sequence and the tests use to observe durable state.
    /// </summary>
    internal static void WaitForAllPendingPersists()
    {
        Task chain;
        lock (s_chainLock)
        {
            chain = s_writeChain;
        }

        chain.GetAwaiter().GetResult();
    }

    private sealed class PersistedData
    {
        public List<string> Recent { get; set; } = [];
        public List<string> Favorites { get; set; } = [];
        public List<PersistedResult> RecentResults { get; set; } = [];
    }

    private sealed class PersistedResult
    {
        public string Identity { get; set; } = string.Empty;
        public SearchResultKind Kind { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Subtitle { get; set; }
        public string? DetailPath { get; set; }
        public string? Glyph { get; set; }
        public string? TodoWidgetId { get; set; }
        public string? TodoItemId { get; set; }
        public string? QuickCaptureItemId { get; set; }
        public string? CustomWidgetId { get; set; }
        public string? CustomWidgetItemId { get; set; }
        public int UseCount { get; set; } = 1;
        public long LastUsedUtcTicks { get; set; }

        public static PersistedResult From(SearchResultItem item) => new()
        {
            Identity = SearchResultRanker.GetIdentityKey(item),
            Kind = item.Kind,
            Title = item.Title,
            Subtitle = item.Subtitle,
            DetailPath = item.DetailPath,
            Glyph = item.Glyph,
            TodoWidgetId = item.TodoWidgetId,
            TodoItemId = item.TodoItemId,
            QuickCaptureItemId = item.QuickCaptureItemId,
            CustomWidgetId = item.CustomWidgetId,
            CustomWidgetItemId = item.CustomWidgetItemId
        };

        public SearchRecommendationItem ToRecommendation() => new()
        {
            Kind = Kind,
            Title = Title,
            Subtitle = Subtitle,
            DetailPath = DetailPath,
            Glyph = Glyph,
            TodoWidgetId = TodoWidgetId,
            TodoItemId = TodoItemId,
            QuickCaptureItemId = QuickCaptureItemId,
            CustomWidgetId = CustomWidgetId,
            CustomWidgetItemId = CustomWidgetItemId
        };
    }

    [JsonSourceGenerationOptions(
        GenerationMode = JsonSourceGenerationMode.Metadata,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true)]
    [JsonSerializable(typeof(PersistedData), TypeInfoPropertyName = "PersistedData")]
    private sealed partial class SearchHistoryJsonContext : JsonSerializerContext
    {
    }
}
