using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Models;

namespace DeskBox.Services;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(
    typeof(TodoWidgetData),
    TypeInfoPropertyName = "StoreData")]
[JsonSerializable(
    typeof(TodoItem),
    TypeInfoPropertyName = "TodoItem")]
[JsonSerializable(
    typeof(TodoWidgetQuickAddDraft),
    TypeInfoPropertyName = "QuickAddDraft")]
internal sealed partial class TodoJsonContext : JsonSerializerContext
{
}

public sealed class TodoWidgetStore
{
    // DEF-043: Todo data is written by two independent flows - the widget
    // view model (user edits) and TodoReminderService (background reminder
    // bookkeeping). Both follow a load/modify/save-whole-document pattern,
    // so interleaved writers used to let a stale snapshot overwrite a newer
    // document (lost user edits or lost reminder marks). The gate is keyed
    // by store path so every TodoWidgetStore instance targeting the same
    // file shares one serialization point, mirroring the existing pattern
    // in WeatherCacheStore.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> s_pathGates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate;

    // FMEM-01: backup/restore and recovery flows construct stores for
    // staging directories whose names are Guids, so without a bound the
    // gate dictionary would grow once per such store for the process
    // lifetime. Once the dictionary exceeds this bound, entries that are
    // currently unheld and not under the main storage root are removed.
    internal const int MaxPathGateEntries = 64;
    private sealed record CachedTodoStoreSnapshot(
        bool PrimaryExists,
        DateTime LastWriteTimeUtc,
        long FileLength,
        TodoWidgetData? Snapshot,
        ResilientJsonLoadSource LoadSource,
        bool CanReclaimAttachments,
        bool HasUnparseableFutureSchema);

    private static readonly object s_snapshotCacheLock = new();
    private static readonly Dictionary<string, CachedTodoStoreSnapshot> s_snapshotCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _storePath;
    private readonly string _widgetId;
    private const string AttachmentRecoveryMarkerFileName = "todo.attachments-recovery-required";

    public static event Action<string, string>? StoreChanged;

    public TodoWidgetStore(string widgetId)
        : this(
            Path.Combine(
                DeskBoxDataPathService.Current.DataDirectory,
                "widgets"),
            widgetId)
    {
    }

    internal TodoWidgetStore(string widgetsDataRoot, string widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            throw new ArgumentException("Widget id cannot be empty.", nameof(widgetId));
        }

        string safeWidgetId = SanitizeWidgetId(widgetId);
        _widgetId = safeWidgetId;
        string dataDir = Path.Combine(widgetsDataRoot, safeWidgetId);
        Directory.CreateDirectory(dataDir);
        _storePath = Path.Combine(dataDir, "todo.json");
        _gate = s_pathGates.GetOrAdd(_storePath, static _ => new SemaphoreSlim(1, 1));
        TrimPathGates();
    }

    internal string StorePath => _storePath;

    internal string AttachmentDirectory => Path.Combine(Path.GetDirectoryName(_storePath)!, "attachments");

    internal string RecoveryMarkerPath => Path.Combine(Path.GetDirectoryName(_storePath)!, AttachmentRecoveryMarkerFileName);

    private static void TrimPathGates()
    {
        TrimPathGates(Path.Combine(
            DeskBoxDataPathService.Current.DataDirectory,
            "widgets"));
    }

    /// <summary>
    /// FMEM-01: bounds <see cref="s_pathGates"/>. Entries are removed when
    /// they are (a) currently unheld (<c>CurrentCount == 1</c>, the initial
    /// value of every gate) and (b) not under <paramref name="protectedRoot"/>
    /// — only backup/restore staging paths (Guid-named temp directories) are
    /// removable; a main storage path's gate is never trimmed, so all
    /// production writers for a widget file always share one gate.
    ///
    /// The removal race is benign for the removable paths: a writer that
    /// already fetched its semaphore keeps a live reference and completes its
    /// gated section normally; only a store constructed for the same path
    /// AFTER the removal gets a fresh gate, and each staging path belongs to
    /// exactly one backup/restore flow, so no cross-flow interleaving is
    /// possible.
    /// </summary>
    /// <returns>The number of entries removed.</returns>
    internal static int TrimPathGates(string protectedRoot)
    {
        if (s_pathGates.Count <= MaxPathGateEntries)
        {
            return 0;
        }

        string protectedPrefix = GetProtectedRootPrefix(protectedRoot);
        int removedCount = 0;
        foreach (var entry in s_pathGates)
        {
            // The KeyValuePair overload removes only while the dictionary
            // still maps the path to this exact gate.
            if (entry.Value.CurrentCount == 1 &&
                !Path.GetFullPath(entry.Key).StartsWith(protectedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                removedCount += s_pathGates.TryRemove(entry) ? 1 : 0;
            }
        }

        return removedCount;
    }

    /// <summary>
    /// FMEM-01 classification seam (also used by tests): a store path's gate
    /// entry is protected from trimming exactly when the path lives under
    /// the main storage root; staging and temp paths are removable once
    /// unheld.
    /// </summary>
    internal static bool IsProtectedMainStorePath(string storePath, string protectedRoot)
    {
        return Path.GetFullPath(storePath)
            .StartsWith(GetProtectedRootPrefix(protectedRoot), StringComparison.OrdinalIgnoreCase);
    }

    private static string GetProtectedRootPrefix(string protectedRoot)
    {
        return Path.GetFullPath(protectedRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
    }

    public async Task<TodoWidgetData> LoadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return CloneData(await LoadReadOnlySnapshotCoreAsync().ConfigureAwait(false)); }
        finally { _gate.Release(); }
    }

    // Attachment reclamation must hold the same path gate as every writer
    // from the durable read through the last recycle. A tolerant load's
    // empty fallback is never proof that a file is unreferenced, so this
    // destructive path requires a readable primary (or a genuinely new
    // store). The callback must not re-enter this store while holding it.
    internal async Task<T> WithCommittedSnapshotAsync<T>(Func<TodoWidgetData, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _gate.WaitAsync();
        try
        {
            await LoadReadOnlySnapshotCoreAsync();
            if (!_canReclaimAttachments || !IsRecoveryMarkerAbsent())
            {
                DenyAttachmentReclamation();
                throw new IOException("The Todo index was recovered from a fallback; attachment reclamation requires a successful complete save.");
            }

            TodoWidgetData committed;
            try
            {
                await using var stream = new FileStream(_storePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                committed = await JsonSerializer.DeserializeAsync(stream, TodoJsonContext.Default.StoreData)
                    ?? throw new JsonException("The Todo primary index does not contain a document.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (!IsPathConfirmedAbsent(_storePath) ||
                    !IsPathConfirmedAbsent(ResilientJsonStore.GetBackupPath(_storePath)))
                {
                    throw new IOException("The Todo primary index is unavailable; attachment reclamation has been deferred.");
                }

                committed = new TodoWidgetData();
            }

            if (_hasUnparseableFutureSchema || committed.Version > TodoWidgetData.CurrentVersion)
            {
                throw new InvalidOperationException("Cannot reclaim attachments for a newer Todo document.");
            }

            if (!IsRecoveryMarkerAbsent())
            {
                DenyAttachmentReclamation();
                throw new IOException("Todo index recovery is pending; attachment reclamation has been deferred.");
            }

            // Keep even legacy tombstone attachment references intact here;
            // normalization may strip them before a later save commits it.
            return await action(CloneData(committed));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TodoWidgetData> MutateAsync(Func<TodoWidgetData, bool> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            TodoWidgetData data = CloneData(await LoadReadOnlySnapshotCoreAsync().ConfigureAwait(false));
            if (mutate(data)) await SaveUnsafeAsync(data).ConfigureAwait(false);
            return data;
        }
        finally { _gate.Release(); }
    }

    internal async Task<TodoWidgetData> LoadReadOnlySnapshotAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await LoadReadOnlySnapshotCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<TodoWidgetData> LoadReadOnlySnapshotCoreAsync()
    {
        bool recoveryMarkerAbsent = IsRecoveryMarkerAbsent();
        if (!recoveryMarkerAbsent)
        {
            DenyAttachmentReclamation();
        }
        string cacheKey = NormalizeStoreCacheKey(_storePath);
        var primaryInfo = new FileInfo(_storePath);
        bool primaryExists = primaryInfo.Exists;
        CachedTodoStoreSnapshot? cached;
        lock (s_snapshotCacheLock)
        {
            s_snapshotCache.TryGetValue(cacheKey, out cached);
        }

        if (cached is { Snapshot: not null } && cached.PrimaryExists == primaryExists &&
            (primaryExists
                ? cached.LastWriteTimeUtc == primaryInfo.LastWriteTimeUtc && cached.FileLength == primaryInfo.Length
                : !File.Exists(ResilientJsonStore.GetBackupPath(_storePath))))
        {
            LastLoadSource = cached.LoadSource;
            _canReclaimAttachments = cached.CanReclaimAttachments && recoveryMarkerAbsent;
            _hasUnparseableFutureSchema = cached.HasUnparseableFutureSchema;
            return cached.Snapshot;
        }

        bool unparseableFuture = false;
        ResilientJsonLoadResult<TodoWidgetData> result = await ResilientJsonStore.LoadWithResultAsync(
            _storePath,
            json => ResilientJsonStore.DeserializeWithFutureSchemaFallback(
                _storePath,
                json,
                currentVersion: TodoWidgetData.CurrentVersion,
                raw => JsonSerializer.Deserialize(raw, TodoJsonContext.Default.StoreData),
                static d => d.Version,
                parsed => Normalize(
                    parsed,
                    forceDowngradeDueTimeRecovery: parsed is { Version: >= 4 } && !HasPersistedHasDueTimeProperty(json)),
                static ver => new TodoWidgetData { Version = ver },
                out unparseableFuture),
            () => Normalize(new TodoWidgetData()),
            nameof(TodoWidgetStore),
            beforeRecoveryAsync: EnsureRecoveryMarkerAsync).ConfigureAwait(false);
        _hasUnparseableFutureSchema = unparseableFuture;
        LastLoadSource = result.Source;
        // Recovery can replace or quarantine the primary before returning.
        // Its resulting file state cannot erase the lost index's ownership
        // history, even on another instance or after the cache is trimmed.
        _canReclaimAttachments = recoveryMarkerAbsent && IsRecoveryMarkerAbsent() &&
            cached?.CanReclaimAttachments != false &&
            (result.Source is ResilientJsonLoadSource.Primary or ResilientJsonLoadSource.DefaultMissing) &&
            !unparseableFuture && result.Value.Version <= TodoWidgetData.CurrentVersion;

        UpdateSnapshotCacheAfterLoad(
            _storePath, result.Value, result.Source, _canReclaimAttachments, unparseableFuture);
        return result.Value;
    }

    private bool _hasUnparseableFutureSchema;
    private bool _canReclaimAttachments;
    internal ResilientJsonLoadSource LastLoadSource { get; private set; } = ResilientJsonLoadSource.DefaultMissing;

    private bool IsRecoveryMarkerAbsent() => IsPathConfirmedAbsent(RecoveryMarkerPath);

    private static bool IsPathConfirmedAbsent(string path)
    {
        try
        {
            // File.Exists hides access/probe errors. Any existing entry,
            // including a directory or reparse point, keeps cleanup denied.
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.Log($"[TodoWidgetStore] Cannot verify cleanup state at '{path}'; cleanup remains deferred: {ex.Message}");
            return false;
        }
    }

    private void DenyAttachmentReclamation()
    {
        _canReclaimAttachments = false;
        lock (s_snapshotCacheLock)
        {
            string cacheKey = NormalizeStoreCacheKey(_storePath);
            if (s_snapshotCache.TryGetValue(cacheKey, out CachedTodoStoreSnapshot? cached))
            {
                s_snapshotCache[cacheKey] = cached with { CanReclaimAttachments = false };
            }
        }
    }

    private async Task EnsureRecoveryMarkerAsync()
    {
        DenyAttachmentReclamation();
        // Persist the denial before recovery can remove a corrupt index or
        // restore an older backup. Its directory moves with store adoption.
        // An interrupted/failed write still leaves a conservative marker.
        await using var marker = new FileStream(
            RecoveryMarkerPath, FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.Read, bufferSize: 1, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await marker.WriteAsync(new byte[] { 1 }).ConfigureAwait(false);
        await marker.FlushAsync().ConfigureAwait(false);
        marker.Flush(flushToDisk: true);
    }

    private bool TryClearRecoveryMarkerAfterSave()
    {
        try
        {
            File.Delete(RecoveryMarkerPath);
            return IsRecoveryMarkerAbsent();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.Log($"[TodoWidgetStore] Saved Todo index, but attachment recovery marker could not be cleared; cleanup remains deferred: {ex.Message}");
            return false;
        }
    }

    public async Task SaveAsync(TodoWidgetData data)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await SaveUnsafeAsync(data).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task SaveUnsafeAsync(TodoWidgetData data)
    {
        if (_hasUnparseableFutureSchema || data.Version > TodoWidgetData.CurrentVersion ||
            ResilientJsonStore.HasFutureSchemaOnDisk(_storePath, TodoWidgetData.CurrentVersion, out _))
        {
            App.Log($"[TodoWidgetStore] Skipping write to preserve unparseable newer schema document '{_storePath}'.");
            throw new InvalidOperationException("The Todo store was written by a newer build and is read-only.");
        }

        data = Normalize(data);
        data.Version = TodoWidgetData.CurrentVersion;
        // Stream the UTF-8 directly into the temp file instead of paying the
        // transient whole-document string on every save.
        await ResilientJsonStore.SaveAsync(
            _storePath,
            async tempPath =>
            {
                await using var stream = new FileStream(
                    tempPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None);
                await JsonSerializer.SerializeAsync(
                    stream,
                    data,
                    TodoJsonContext.Default.StoreData);
            }).ConfigureAwait(false);

        // The data commit has succeeded even when cleanup cannot yet be
        // authorized. Keep that verdict in both the marker and cache until
        // a later complete save also confirms marker removal.
        _canReclaimAttachments = TryClearRecoveryMarkerAfterSave();
        LastLoadSource = ResilientJsonLoadSource.Primary;
        UpdateSnapshotCacheAfterLoad(
            _storePath, CloneData(data), ResilientJsonLoadSource.Primary, _canReclaimAttachments);
        StoreChanged?.Invoke(_storePath, _widgetId);
    }

    private static bool HasPersistedHasDueTimeProperty(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("items", out JsonElement items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return true;
            }

            bool hasAnyDueDateItem = false;
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (item.TryGetProperty("hasDueTime", out _))
                {
                    return true;
                }

                if (item.TryGetProperty("dueDate", out JsonElement dueDate) &&
                    dueDate.ValueKind == JsonValueKind.String)
                {
                    hasAnyDueDateItem = true;
                }
            }

            return !hasAnyDueDateItem;
        }
        catch
        {
            return true;
        }
    }

    private static TodoWidgetData Normalize(TodoWidgetData? data, bool forceDowngradeDueTimeRecovery = false)
    {
        bool migrateLegacyDueTime = (data is not null && data.Version < 4) || forceDowngradeDueTimeRecovery;
        bool treatMidnightAsAllDay = forceDowngradeDueTimeRecovery && data is { Version: >= 4 };
        data ??= new TodoWidgetData();
        data.Version = Math.Max(TodoWidgetData.CurrentVersion, data.Version);
        data.Items ??= [];
        data.QuickAddDraft ??= new TodoWidgetQuickAddDraft();
        data.QuickAddDraft.Text ??= string.Empty;
        data.QuickAddDraft.RecurrenceMode = TodoRecurrenceMode.Normalize(data.QuickAddDraft.RecurrenceMode);
        if (data.QuickAddDraft.DueDate is { } draftDueDate)
        {
            data.QuickAddDraft.DueDate = data.QuickAddDraft.HasDueTime
                ? draftDueDate
                : NormalizeAllDayDueDate(draftDueDate);
        }
        else
        {
            data.QuickAddDraft.HasDueTime = false;
            data.QuickAddDraft.RecurrenceMode = TodoRecurrenceMode.None;
            data.QuickAddDraft.UserManuallyOverrodeRecurrence = false;
        }

        int fallbackSortOrder = 0;
        foreach (var item in data.Items.Where(item => item is not null))
        {
            if (string.IsNullOrWhiteSpace(item.Id))
            {
                item.Id = Guid.NewGuid().ToString("N");
            }

            // Sync-layer field: local records all originate from this device.
            // Records imported with another device_id keep it (last-writer
            // semantics are resolved by the future sync projection).
            item.DeviceId ??= DeviceIdentity.Id;

            if (item.IsDeleted)
            {
                StripTombstonePayload(item);
                if (item.CreatedAt == default)
                {
                    item.CreatedAt = DateTimeOffset.UtcNow;
                }

                if (item.UpdatedAt == default)
                {
                    item.UpdatedAt = item.CreatedAt;
                }

                if (item.SortOrder < 0)
                {
                    item.SortOrder = fallbackSortOrder;
                }

                fallbackSortOrder++;
                continue;
            }

            item.Text = item.Text?.Trim() ?? string.Empty;
            item.ColorMarker = TodoItem.NormalizeColorMarker(item.ColorMarker);
            NormalizeItemDueDateAndTimeFlag(item, migrateLegacyDueTime, treatMidnightAsAllDay);
            item.Recurrence = TodoRecurrence.Normalize(item.Recurrence, item.DueDate);
            if (!item.HasDueTime && item.Recurrence?.AnchorDueDate is { } allDayAnchor)
            {
                item.Recurrence.AnchorDueDate = NormalizeAllDayDueDate(allDayAnchor);
            }
            item.RecurrenceSeriesId = TodoRecurrenceService.NormalizeSeriesId(item.RecurrenceSeriesId);
            // Notes may contain Markdown where trailing spaces and indentation
            // are meaningful, so only collapse an entirely blank document.
            item.Notes = string.IsNullOrWhiteSpace(item.Notes) ? null : item.Notes;
            item.Steps ??= [];
            item.Attachments ??= [];
            NormalizeSteps(item.Steps);
            NormalizeAttachments(item.Attachments);
            item.ReminderOffsetMinutes = TodoReminderOptions.NormalizeOffsetMinutes(item.ReminderOffsetMinutes);
            item.GeneratedNextItemId = string.IsNullOrWhiteSpace(item.GeneratedNextItemId)
                ? null
                : item.GeneratedNextItemId.Trim();
            if (item.CreatedAt == default)
            {
                item.CreatedAt = DateTimeOffset.UtcNow;
            }

            if (item.UpdatedAt == default)
            {
                item.UpdatedAt = item.CreatedAt;
            }

            if (item.IsCompleted)
            {
                item.CompletedAt ??= item.UpdatedAt == default ? item.CreatedAt : item.UpdatedAt;
            }
            else
            {
                item.CompletedAt = null;
            }

            if (item.DueDate is null)
            {
                item.Recurrence = null;
                item.RecurrenceSeriesId = null;
                item.IsGeneratedOccurrence = false;
                item.ReminderLastNotifiedAt = null;
                item.ReminderDismissedForDueDate = null;
                item.SnoozedUntil = null;
                item.SnoozeLastNotifiedAt = null;
            }
            else if (item.IsCompleted)
            {
                item.SnoozedUntil = null;
                item.SnoozeLastNotifiedAt = null;
            }
            else if (item.ReminderDismissedForDueDate is { } dismissedForDueDate &&
                     !DateTimeOffset.Equals(dismissedForDueDate, item.DueDate.Value))
            {
                item.ReminderLastNotifiedAt = null;
                item.ReminderDismissedForDueDate = null;
                item.SnoozedUntil = null;
                item.SnoozeLastNotifiedAt = null;
            }

            if (!item.IsCompleted || item.Recurrence is null)
            {
                item.GeneratedNextItemId = null;
            }

            if (item.Recurrence is null)
            {
                item.RecurrenceSeriesId = null;
                item.IsGeneratedOccurrence = false;
            }

            if (item.SortOrder < 0)
            {
                item.SortOrder = fallbackSortOrder;
            }

            fallbackSortOrder++;
        }

        data.Items = data.Items
            .Where(item => item is not null && (item.IsDeleted || !string.IsNullOrWhiteSpace(item.Text) ||
                item.Attachments is { Count: > 0 }))
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAt)
            .ToList();

        BackfillGeneratedOccurrenceFlags(data.Items);
        NormalizeRecurrenceSeriesIds(data.Items);
        NormalizeSortOrders(data.Items);
        return data;
    }

    public Task ClearAsync()
    {
        return SaveAsync(new TodoWidgetData());
    }

    /// <summary>
    /// Deletes every persisted artifact of a widget's todo data: the store
    /// file, its resilient backup, the attachments directory, and the widget
    /// directory itself when it becomes empty. Callers invoke this when the
    /// widget is removed (WidgetManager.RemoveWidgetAsync and the duplicate
    /// cleanup in ResetFeatureWidgetAsync) so deleting a todo widget leaves
    /// no orphaned data behind, mirroring GlanceWidgetStore.
    /// </summary>
    public static Task DeleteForWidgetAsync(string widgetId) =>
        DeleteForWidgetAsync(
            Path.Combine(
                DeskBoxDataPathService.Current.DataDirectory,
                "widgets"),
            widgetId);

    internal static Task DeleteForWidgetAsync(string widgetsDataRoot, string widgetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(widgetId);
        string safeWidgetId = SanitizeWidgetId(widgetId);
        string dataDir = Path.Combine(widgetsDataRoot, safeWidgetId);
        string storePath = Path.Combine(dataDir, "todo.json");
        InvalidateSnapshotCache(storePath);
        TryDeleteFile(storePath);
        TryDeleteFile(ResilientJsonStore.GetBackupPath(storePath));
        TryDeleteFile(Path.Combine(dataDir, AttachmentRecoveryMarkerFileName));
        TryDeleteDirectory(Path.Combine(dataDir, "attachments"));
        TryDeleteDirectoryIfEmpty(dataDir);
        StoreChanged?.Invoke(storePath, safeWidgetId);
        return Task.CompletedTask;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            App.Log($"[TodoWidgetStore] Failed to delete '{path}': {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            App.Log($"[TodoWidgetStore] Failed to delete directory '{path}': {ex.Message}");
        }
    }

    private static void TryDeleteDirectoryIfEmpty(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (Exception ex)
        {
            App.Log($"[TodoWidgetStore] Failed to remove empty directory '{path}': {ex.Message}");
        }
    }

    private static void NormalizeItemDueDateAndTimeFlag(
        TodoItem item,
        bool migrateLegacyDueTime,
        bool treatMidnightAsAllDay = false)
    {
        if (item.DueDate is not { } dueDate)
        {
            item.HasDueTime = false;
            return;
        }

        if (migrateLegacyDueTime)
        {
            DateTimeOffset localDue = dueDate.ToLocalTime();
            bool isLegacyEndOfDay = localDue.Hour == 23 && localDue.Minute == 59 && localDue.Second == 0;
            bool isDowngradedMidnightAllDay = treatMidnightAsAllDay &&
                localDue.Hour == 0 && localDue.Minute == 0 && localDue.Second == 0;
            if (isLegacyEndOfDay || isDowngradedMidnightAllDay)
            {
                DateTimeOffset legacyDueDate = dueDate;
                DateTimeOffset normalizedDueDate = NormalizeAllDayDueDate(localDue);
                item.HasDueTime = false;
                item.DueDate = normalizedDueDate;
                if (item.ReminderDismissedForDueDate is { } dismissedForDue &&
                    DateTimeOffset.Equals(dismissedForDue, legacyDueDate))
                {
                    item.ReminderDismissedForDueDate = normalizedDueDate;
                }
                if (item.Recurrence?.AnchorDueDate is { } legacyAnchor)
                {
                    DateTimeOffset localAnchor = legacyAnchor.ToLocalTime();
                    if ((localAnchor.Hour == 23 && localAnchor.Minute == 59 && localAnchor.Second == 0) ||
                        (treatMidnightAsAllDay && localAnchor.Hour == 0 && localAnchor.Minute == 0 && localAnchor.Second == 0))
                    {
                        item.Recurrence.AnchorDueDate = NormalizeAllDayDueDate(localAnchor);
                    }
                }
            }
            else
            {
                item.HasDueTime = true;
            }

            return;
        }

        if (!item.HasDueTime)
        {
            item.DueDate = NormalizeAllDayDueDate(dueDate);
        }
    }

    internal static DateTimeOffset NormalizeAllDayDueDate(DateTimeOffset dueDate)
    {
        DateTimeOffset local = dueDate.ToLocalTime();
        return new DateTimeOffset(new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Local));
    }

    private static void NormalizeSteps(List<TodoStep> steps)
    {
        int sortOrder = 0;
        foreach (TodoStep step in steps.Where(step => step is not null))
        {
            step.Id = string.IsNullOrWhiteSpace(step.Id) ? Guid.NewGuid().ToString("N") : step.Id.Trim();
            step.Text = step.Text?.Trim() ?? string.Empty;
            step.SortOrder = sortOrder++;
        }

        steps.RemoveAll(step => step is null || string.IsNullOrWhiteSpace(step.Text));
        for (int index = 0; index < steps.Count; index++)
        {
            steps[index].SortOrder = index;
        }
    }

    private static void NormalizeAttachments(List<TodoAttachment> attachments)
    {
        foreach (TodoAttachment attachment in attachments.Where(attachment => attachment is not null))
        {
            attachment.Id = string.IsNullOrWhiteSpace(attachment.Id)
                ? Guid.NewGuid().ToString("N")
                : attachment.Id.Trim();
            attachment.FilePath = attachment.FilePath?.Trim() ?? string.Empty;
            attachment.DisplayName = string.IsNullOrWhiteSpace(attachment.DisplayName)
                ? Path.GetFileName(attachment.FilePath)
                : attachment.DisplayName.Trim();
            attachment.Type = string.IsNullOrWhiteSpace(attachment.Type) ? "file" : attachment.Type.Trim();
            attachment.StorageMode = TodoAttachment.NormalizeStorageMode(attachment.StorageMode);
            attachment.AddedAt = attachment.AddedAt == default ? DateTimeOffset.UtcNow : attachment.AddedAt;
        }

        attachments.RemoveAll(attachment => attachment is null || string.IsNullOrWhiteSpace(attachment.FilePath));
    }

    private static void BackfillGeneratedOccurrenceFlags(List<TodoItem> items)
    {
        HashSet<string>? generatedIds = null;
        foreach (TodoItem item in items)
        {
            if (!item.IsDeleted && !string.IsNullOrWhiteSpace(item.GeneratedNextItemId))
            {
                generatedIds ??= new HashSet<string>(StringComparer.Ordinal);
                generatedIds.Add(item.GeneratedNextItemId);
            }
        }

        if (generatedIds is null)
        {
            return;
        }

        foreach (TodoItem item in items)
        {
            if (!item.IsDeleted && generatedIds.Contains(item.Id))
            {
                item.IsGeneratedOccurrence = true;
            }
        }
    }

    private static void NormalizeRecurrenceSeriesIds(List<TodoItem> items)
    {
        var recurringItems = items
            .Where(item => item.Recurrence is not null)
            .ToList();
        if (recurringItems.Count == 0)
        {
            return;
        }

        var itemsById = recurringItems.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var visitedIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in recurringItems)
        {
            if (!visitedIds.Add(item.Id))
            {
                continue;
            }

            var component = new List<TodoItem>();
            var queue = new Queue<TodoItem>();
            queue.Enqueue(item);

            while (queue.Count > 0)
            {
                TodoItem current = queue.Dequeue();
                component.Add(current);

                if (!string.IsNullOrWhiteSpace(current.GeneratedNextItemId) &&
                    itemsById.TryGetValue(current.GeneratedNextItemId, out TodoItem? nextItem) &&
                    visitedIds.Add(nextItem.Id))
                {
                    queue.Enqueue(nextItem);
                }

                foreach (var previousItem in recurringItems.Where(entry =>
                             string.Equals(entry.GeneratedNextItemId, current.Id, StringComparison.Ordinal)))
                {
                    if (visitedIds.Add(previousItem.Id))
                    {
                        queue.Enqueue(previousItem);
                    }
                }
            }

            string seriesId = component
                .Select(entry => TodoRecurrenceService.NormalizeSeriesId(entry.RecurrenceSeriesId))
                .FirstOrDefault(seriesId => !string.IsNullOrWhiteSpace(seriesId))
                ?? Guid.NewGuid().ToString("N");

            foreach (var componentItem in component)
            {
                componentItem.RecurrenceSeriesId = seriesId;
            }
        }
    }

    private static void NormalizeSortOrders(List<TodoItem> items)
    {
        for (int index = 0; index < items.Count; index++)
        {
            items[index].SortOrder = index;
        }
    }

    internal static string SanitizeWidgetId(string widgetId)
    {
        string trimmed = widgetId.Trim();
        char[] invalidChars = Path.GetInvalidFileNameChars();
        var safeChars = trimmed.Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray();
        string safe = new string(safeChars).TrimEnd('.', ' ');

        // "." and ".." survive the invalid-character sweep because dots are
        // legal in file names, but they are directory references: an id of
        // ".." would place this widget's todo.json one level above
        // data/widgets/. Trailing dots/spaces are also rejected by the file
        // system, so an id that is only dots/spaces falls back to a fresh id.
        if (string.IsNullOrWhiteSpace(safe) || safe.All(ch => ch == '.'))
        {
            return Guid.NewGuid().ToString("N");
        }

        return safe;
    }

    /// <summary>
    /// Adopts an orphaned todo store for a freshly created Todo widget.
    ///
    /// Orphaned widget directories under data/widgets/&lt;id&gt;/ arise when a
    /// cloud restore lands a source widget id that does not exist on this
    /// device (the "unmapped" branch — data is preserved on disk but no
    /// widget reads it). Without adoption that data stays invisible forever:
    /// a Todo widget created later gets a NEW id and reads an empty store.
    ///
    /// Claimed-id exclusion is what makes this safe: a directory whose id is
    /// a live widget or sits in DeletedWidgetIds belongs to something the
    /// user still has — or deliberately deleted (deletion tombstones the id
    /// AND removes the directory; the tombstone also covers leftover
    /// directories that survived with extra files). Only directories whose
    /// id this device never owned are eligible, which is exactly the set a
    /// cross-device restore produces.
    /// </summary>
    /// <returns>The adopted source widget id, or null when nothing was
    /// adoptable. Best-effort — never throws.</returns>
    public static async Task<string?> TryAdoptOrphanedStoreAsync(
        string widgetsDataRoot,
        string targetWidgetId,
        IReadOnlySet<string> claimedWidgetIds,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!Directory.Exists(widgetsDataRoot))
            {
                return null;
            }

            string targetId = SanitizeWidgetId(targetWidgetId);
            string? candidateDir = null;
            DateTime candidateWriteUtc = DateTime.MinValue;

            foreach (string dir in Directory.EnumerateDirectories(widgetsDataRoot))
            {
                string dirId = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(dirId) ||
                    string.Equals(dirId, targetId, StringComparison.OrdinalIgnoreCase) ||
                    claimedWidgetIds.Contains(dirId))
                {
                    continue;
                }

                string storePath = Path.Combine(dir, "todo.json");
                if (!File.Exists(storePath))
                {
                    continue;
                }

                // Only stores holding at least one live item are worth
                // resurrecting; an empty or all-deleted orphan stays put.
                if (!await OrphanedStoreHasLiveItemAsync(storePath, cancellationToken))
                {
                    continue;
                }

                DateTime writeUtc = File.GetLastWriteTimeUtc(storePath);
                if (candidateDir is null || writeUtc > candidateWriteUtc)
                {
                    candidateDir = dir;
                    candidateWriteUtc = writeUtc;
                }
            }

            if (candidateDir is null)
            {
                return null;
            }

            string targetDir = Path.Combine(widgetsDataRoot, targetId);
            if (Directory.Exists(targetDir))
            {
                // A fresh widget id should have no directory yet; only an
                // already-empty shell may be replaced — never merge into or
                // overwrite a directory that carries anything.
                if (Directory.EnumerateFileSystemEntries(targetDir).Any())
                {
                    return null;
                }

                Directory.Delete(targetDir);
            }

            string adoptedId = Path.GetFileName(candidateDir);
            InvalidateSnapshotCache(Path.Combine(candidateDir, "todo.json"));
            InvalidateSnapshotCache(Path.Combine(targetDir, "todo.json"));
            Directory.Move(candidateDir, targetDir);
            try
            {
                await RebaseManagedAttachmentPathsAsync(
                    widgetsDataRoot, adoptedId, targetDir, cancellationToken);
            }
            catch (Exception ex)
            {
                // The directory already moved: reporting "not adopted"
                // while leaving the store at the target would hand the new
                // widget a todo.json whose managed attachment paths all
                // point at the now-missing old directory. Move it back
                // before bailing; a failed move-back is logged and still
                // returns null — adoption never throws.
                App.Log(
                    $"[TodoWidgetStore] Adoption rebase failed; rolling back: {ex.Message}");
                try
                {
                    Directory.Move(targetDir, candidateDir);
                }
                catch (Exception rollbackEx)
                {
                    App.Log(
                        $"[TodoWidgetStore] Could not roll back '{targetDir}' to " +
                        $"'{candidateDir}': {rollbackEx.Message}");
                }

                return null;
            }

            StoreChanged?.Invoke(Path.Combine(targetDir, "todo.json"), targetId);
            App.Log(
                $"[TodoWidgetStore] Adopted orphaned todo store '{adoptedId}' for new widget '{targetId}'.");
            return adoptedId;
        }
        catch (Exception ex)
        {
            App.Log($"[TodoWidgetStore] Orphaned store adoption failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<bool> OrphanedStoreHasLiveItemAsync(
        string storePath,
        CancellationToken cancellationToken)
    {
        try
        {
            TodoWidgetData? data = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(storePath, cancellationToken),
                TodoJsonContext.Default.StoreData);
            return data?.Items?.Any(item => item is not null && !item.IsDeleted) == true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException)
        {
            App.Log($"[TodoWidgetStore] Skipped unreadable orphaned store '{storePath}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// After the directory move, managed attachment FilePaths still carry
    /// the source widget id — rewrite the widgets/&lt;old&gt;/ prefix onto
    /// the new one. Unmanaged/external paths are never touched.
    /// </summary>
    private static async Task RebaseManagedAttachmentPathsAsync(
        string widgetsDataRoot,
        string sourceWidgetId,
        string targetDir,
        CancellationToken cancellationToken)
    {
        string oldPrefix = Path.GetFullPath(
                               Path.Combine(widgetsDataRoot, sourceWidgetId)) +
                           Path.DirectorySeparatorChar;
        string newPrefix = Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar;

        var store = new TodoWidgetStore(widgetsDataRoot, Path.GetFileName(targetDir));
        TodoWidgetData data = await store.LoadAsync();
        bool changed = false;
        foreach (TodoAttachment attachment in (data.Items ?? [])
                     .SelectMany(item => item.Attachments ?? [])
                     .Where(attachment => attachment is not null && attachment.IsManagedCopy))
        {
            if (!string.IsNullOrWhiteSpace(attachment.FilePath) &&
                attachment.FilePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                attachment.FilePath = newPrefix + attachment.FilePath[oldPrefix.Length..];
                changed = true;
            }
        }

        if (changed)
        {
            await store.SaveAsync(data);
        }
    }

    internal static void StripTombstonePayload(TodoItem item)
    {
        item.Text = string.Empty;
        item.IsCompleted = false;
        item.IsImportant = false;
        item.ColorMarker = null;
        item.DueDate = null;
        item.HasDueTime = false;
        item.Recurrence = null;
        item.RecurrenceSeriesId = null;
        item.GeneratedNextItemId = null;
        item.IsGeneratedOccurrence = false;
        item.Steps = [];
        item.Notes = null;
        item.Attachments = [];
        item.CompletedAt = null;
        item.ReminderOffsetMinutes = null;
        item.ReminderLastNotifiedAt = null;
        item.ReminderDismissedForDueDate = null;
        item.SnoozedUntil = null;
        item.SnoozeLastNotifiedAt = null;
    }

    internal static TodoWidgetData CloneData(TodoWidgetData data)
    {
        return new TodoWidgetData
        {
            Version = data.Version,
            Items = (data.Items ?? []).Select(CloneItem).ToList(),
            QuickAddDraft = data.QuickAddDraft is { } draft
                ? new TodoWidgetQuickAddDraft
                {
                    Text = draft.Text ?? string.Empty,
                    IsImportant = draft.IsImportant,
                    DueDate = draft.DueDate,
                    HasDueTime = draft.HasDueTime,
                    RecurrenceMode = TodoRecurrenceMode.Normalize(draft.RecurrenceMode),
                    UserManuallyOverrodeDue = draft.UserManuallyOverrodeDue,
                    UserManuallyOverrodeRecurrence = draft.UserManuallyOverrodeRecurrence
                }
                : new TodoWidgetQuickAddDraft()
        };
    }

    internal static TodoItem CloneItem(TodoItem item)
    {
        return new TodoItem
        {
            Id = item.Id,
            Text = item.Text,
            IsCompleted = item.IsCompleted,
            IsImportant = item.IsImportant,
            ColorMarker = item.ColorMarker,
            DueDate = item.DueDate,
            HasDueTime = item.HasDueTime,
            Recurrence = item.Recurrence?.Clone(),
            Steps = (item.Steps ?? []).Select(step => new TodoStep
            {
                Id = step.Id,
                Text = step.Text,
                IsCompleted = step.IsCompleted,
                SortOrder = step.SortOrder
            }).ToList(),
            Notes = item.Notes,
            Attachments = (item.Attachments ?? []).Select(attachment => attachment.Clone()).ToList(),
            CompletedAt = item.CompletedAt,
            ReminderLastNotifiedAt = item.ReminderLastNotifiedAt,
            ReminderDismissedForDueDate = item.ReminderDismissedForDueDate,
            ReminderOffsetMinutes = item.ReminderOffsetMinutes,
            SnoozedUntil = item.SnoozedUntil,
            SnoozeLastNotifiedAt = item.SnoozeLastNotifiedAt,
            RecurrenceSeriesId = item.RecurrenceSeriesId,
            GeneratedNextItemId = item.GeneratedNextItemId,
            IsGeneratedOccurrence = item.IsGeneratedOccurrence,
            SortOrder = item.SortOrder,
            CreatedAt = item.CreatedAt,
            UpdatedAt = item.UpdatedAt,
            DeviceId = item.DeviceId,
            IsDeleted = item.IsDeleted
        };
    }

    private static string NormalizeStoreCacheKey(string storePath) =>
        Path.GetFullPath(storePath);

    private static void UpdateSnapshotCacheAfterLoad(
        string storePath,
        TodoWidgetData immutableSnapshot,
        ResilientJsonLoadSource loadSource,
        bool canReclaimAttachments,
        bool hasUnparseableFutureSchema = false)
    {
        string cacheKey = NormalizeStoreCacheKey(storePath);
        var info = new FileInfo(storePath);
        lock (s_snapshotCacheLock)
        {
            bool primaryExists = info.Exists;
            s_snapshotCache[cacheKey] = new CachedTodoStoreSnapshot(
                primaryExists,
                primaryExists ? info.LastWriteTimeUtc : default,
                primaryExists ? info.Length : 0,
                immutableSnapshot,
                loadSource,
                canReclaimAttachments,
                hasUnparseableFutureSchema);
        }
    }

    private static void InvalidateSnapshotCache(string storePath)
    {
        string cacheKey = NormalizeStoreCacheKey(storePath);
        lock (s_snapshotCacheLock)
        {
            s_snapshotCache.Remove(cacheKey);
        }
    }

    internal static int ClearSnapshotCache()
    {
        lock (s_snapshotCacheLock)
        {
            int count = s_snapshotCache.Values.Count(cached => cached.Snapshot is not null);
            foreach ((string key, CachedTodoStoreSnapshot cached) in s_snapshotCache.ToArray())
            {
                if (cached.CanReclaimAttachments)
                {
                    s_snapshotCache.Remove(key);
                }
                else
                {
                    // Release the potentially large payload while preserving
                    // the path's recovery verdict until a complete save.
                    s_snapshotCache[key] = cached with { Snapshot = null };
                }
            }
            return count;
        }
    }
}
