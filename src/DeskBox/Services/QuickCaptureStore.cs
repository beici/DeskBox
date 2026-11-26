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
    typeof(QuickCaptureStoreData),
    TypeInfoPropertyName = "StoreData")]
[JsonSerializable(
    typeof(QuickCaptureItem),
    TypeInfoPropertyName = "QuickCaptureItem")]
internal sealed partial class QuickCaptureJsonContext : JsonSerializerContext
{
}

public sealed class QuickCaptureStore
{
    internal const int CurrentVersion = 4;

    // DEF-102: quick capture data is written by the widget service (cached
    // document) and by store-level callers (settings maintenance, backup/
    // restore staging). Every writer follows a load/modify/save-whole-
    // document pattern, so interleaved file operations must be serialized
    // against the same file. The gate is keyed by store path so every
    // QuickCaptureStore instance targeting the same file shares one
    // serialization point, mirroring the s_pathGates pattern in
    // TodoWidgetStore.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> s_pathGates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate;

    // FMEM-01: backup/restore flows construct stores for staging directories
    // whose names are Guids, so without a bound the gate dictionary would
    // grow once per such store for the process lifetime. Once the dictionary
    // exceeds this bound, entries that are currently unheld and not under the
    // main storage root are removed. Same scheme as TodoWidgetStore.
    internal const int MaxPathGateEntries = 64;

    private readonly string _storePath;
    private readonly string _exportDirectory;

    public QuickCaptureStore()
        : this(
            Path.Combine(
                DeskBoxDataPathService.Current.DataDirectory,
                "quick-capture"),
            DeskBoxDataPathService.Current.IsDevelopmentRoot
                ? null
                : Path.Combine(DeskBox.Platform.DropStagingFileOps.GetStagingRootDirectory(), "QuickCaptureExports"))
    {
    }

    internal QuickCaptureStore(string dataDir, string? exportDirectory = null)
    {
        Directory.CreateDirectory(dataDir);
        _storePath = Path.Combine(dataDir, "quick-capture.json");
        _gate = s_pathGates.GetOrAdd(_storePath, static _ => new SemaphoreSlim(1, 1));
        TrimPathGates();
        _exportDirectory = string.IsNullOrWhiteSpace(exportDirectory)
            ? Path.Combine(Path.GetDirectoryName(_storePath)!, "exports")
            : Path.GetFullPath(exportDirectory);
    }

    internal string StorePath => _storePath;

    internal string ImageDirectory => Path.Combine(Path.GetDirectoryName(_storePath)!, "images");

    internal string ThumbnailDirectory => Path.Combine(Path.GetDirectoryName(_storePath)!, "thumbnails");

    internal string AttachmentDirectory => Path.Combine(Path.GetDirectoryName(_storePath)!, "attachments");

    internal string ExportDirectory => _exportDirectory;

    private static void TrimPathGates()
    {
        TrimPathGates(Path.Combine(
            DeskBoxDataPathService.Current.DataDirectory,
            "quick-capture"));
    }

    /// <summary>
    /// FMEM-01: bounds <see cref="s_pathGates"/>. Entries are removed when
    /// they are (a) currently unheld (<c>CurrentCount == 1</c>, the initial
    /// value of every gate) and (b) not under <paramref name="protectedRoot"/>
    /// — only backup/restore staging paths (Guid-named temp directories) are
    /// removable; the main storage path's gate is never trimmed, so all
    /// production writers for quick-capture.json always share one gate.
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

    /// <summary>
    /// Source of the most recent <see cref="LoadAsync"/> call. Callers use it to
    /// tell "the stored document was read" apart from "the read failed and the
    /// default document was handed back": the latter must never be treated as
    /// authoritative, because it looks exactly like an empty user document.
    /// </summary>
    internal ResilientJsonLoadSource LastLoadSource { get; private set; } = ResilientJsonLoadSource.DefaultMissing;

    private bool _hasUnparseableFutureSchema;

    public async Task<QuickCaptureStoreData> LoadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
        bool unparseableFuture = false;
        ResilientJsonLoadResult<QuickCaptureStoreData> result = await ResilientJsonStore.LoadWithResultAsync(
            _storePath,
            json => ResilientJsonStore.DeserializeWithFutureSchemaFallback(
                _storePath,
                json,
                CurrentVersion,
                raw => JsonSerializer.Deserialize(raw, QuickCaptureJsonContext.Default.StoreData),
                static d => d.Version,
                Normalize,
                static ver => new QuickCaptureStoreData { Version = ver },
                out unparseableFuture),
            () => new QuickCaptureStoreData(),
            nameof(QuickCaptureStore));
        _hasUnparseableFutureSchema = unparseableFuture;
        LastLoadSource = result.Source;
        return result.Value;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(QuickCaptureStoreData data)
    {
        data = Normalize(data);
        // Fork: serialize writes per store path (DEF-043 family). The gate is
        // held across the whole write so two writers can never interleave and
        // lose one side's changes.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_hasUnparseableFutureSchema || data.Version > CurrentVersion ||
                ResilientJsonStore.HasFutureSchemaOnDisk(_storePath, CurrentVersion, out _))
            {
                throw new InvalidOperationException("Cannot write a quick capture document created by a newer version.");
            }

            // Stream the UTF-8 directly into the temp file: materializing the
            // whole document as a string first doubles the transient footprint
            // on every save, and quick-capture autosave fires while the user
            // keeps typing.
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
                        QuickCaptureJsonContext.Default.StoreData);
                }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static QuickCaptureStoreData Normalize(QuickCaptureStoreData? data)
    {
        data ??= new QuickCaptureStoreData();
        // R21-S8-02: never write the store version back down. A cloud restore
        // from a newer build (or a downgrade) used to rewrite Version to the
        // running build's value, which silently dropped the newer fields and
        // made a later upgrade unable to re-migrate. Same rule as
        // TodoWidgetStore.Normalize (Math.Max with the current version).
        data.Version = Math.Max(CurrentVersion, data.Version);
        data.MirrorFolderPath = string.IsNullOrWhiteSpace(data.MirrorFolderPath)
            ? null
            : data.MirrorFolderPath.Trim();
        data.Items ??= [];
        data.RecentItems ??= [];

        NormalizeItems(data.Items, isRecent: false);
        NormalizeItems(data.RecentItems, isRecent: true);

        data.Items = PruneTombstones(data.Items
            .Where(IsValidItem)
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAt)
            .ToList());
        NormalizePinnedSortOrders(data.Items);

        // Live entries fill the recent window on their own; tombstones ride
        // outside it (deduped by id, newest UpdatedAt wins) so loading cannot
        // squeeze delete protection out of the list. PruneTombstones still
        // caps the retained stub count.
        var liveRecentItems = data.RecentItems
            .Where(item => IsValidItem(item) && !item.IsDeleted)
            .GroupBy(GetDeduplicationKey, StringComparer.Ordinal)
            .Select(group => group.OrderBy(item => item.SortOrder).ThenByDescending(item => item.UpdatedAt).First())
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAt)
            .Take(QuickCaptureService.MaxRecentLimit)
            .ToList();
        var tombstoneRecentItems = data.RecentItems
            .Where(item => item is not null && item.IsDeleted)
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(item => item.UpdatedAt).First())
            .ToList();
        data.RecentItems = PruneTombstones(liveRecentItems
            .Concat(tombstoneRecentItems)
            .ToList());

        NormalizeSortOrders(data.Items);
        NormalizeSortOrders(data.RecentItems);
        return data;
    }

    private static void NormalizeItems(List<QuickCaptureItem> items, bool isRecent)
    {
        int sortOrder = 0;
        foreach (var item in items.Where(item => item is not null))
        {
            if (string.IsNullOrWhiteSpace(item.Id))
            {
                item.Id = Guid.NewGuid().ToString("N");
            }

            // Sync-layer field: local records all originate from this device.
            item.DeviceId ??= DeviceIdentity.Id;

            item.ContentFormat = Enum.IsDefined(item.ContentFormat)
                ? item.ContentFormat
                : TextContentFormat.PlainText;
            item.Body = item.ContentFormat == TextContentFormat.Markdown
                ? (item.Body ?? string.Empty).Replace("\0", string.Empty, StringComparison.Ordinal)
                : item.Body?.Trim() ?? string.Empty;
            item.Title = string.IsNullOrWhiteSpace(item.Title) ? null : item.Title.Trim();
            item.Url = string.IsNullOrWhiteSpace(item.Url) ? null : item.Url.Trim();
            item.ImagePath = string.IsNullOrWhiteSpace(item.ImagePath) ? null : item.ImagePath.Trim();
            item.ContentHash = string.IsNullOrWhiteSpace(item.ContentHash) ? null : item.ContentHash.Trim();
            item.Attachments ??= [];
            if (!string.IsNullOrWhiteSpace(item.ImagePath) &&
                !item.Attachments.Any(attachment =>
                    string.Equals(attachment.FilePath, item.ImagePath, StringComparison.OrdinalIgnoreCase)))
            {
                item.Attachments.Insert(0, new TodoAttachment
                {
                    FilePath = item.ImagePath,
                    DisplayName = Path.GetFileName(item.ImagePath),
                    Type = "image",
                    StorageMode = TodoAttachment.ManagedStorageMode,
                    AddedAt = item.CreatedAt == default ? DateTimeOffset.UtcNow : item.CreatedAt
                });
            }
            NormalizeAttachments(item.Attachments);
            item.ImagePath ??= item.Attachments
                .FirstOrDefault(attachment => string.Equals(attachment.Type, "image", StringComparison.OrdinalIgnoreCase))
                ?.FilePath;
            if (!string.IsNullOrWhiteSpace(item.ImagePath))
            {
                item.Type = QuickCaptureItemType.Image;
            }
            item.IsRecent = isRecent;
            item.Tags = (item.Tags ?? [])
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (isRecent)
            {
                item.ContentFormat = TextContentFormat.PlainText;
                item.AppearancePreset = QuickCaptureAppearancePreset.Default;
                item.SourceKind = QuickCaptureSourceKind.Clipboard;
            }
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
                item.SortOrder = sortOrder;
            }

            if (!item.IsPinned)
            {
                item.PinnedSortOrder = -1;
            }

            sortOrder++;
        }
    }

    private static bool IsValidItem(QuickCaptureItem? item)
    {
        return item is not null &&
               (item.IsDeleted ||
                !string.IsNullOrWhiteSpace(item.Title) ||
                !string.IsNullOrWhiteSpace(item.Body) ||
                item.Attachments.Count > 0 ||
                (item.Type == QuickCaptureItemType.Image && !string.IsNullOrWhiteSpace(item.ImagePath)));
    }

    // Tombstones are the only records allowed to outlive their content —
    // cap them so delete-heavy stores do not accumulate stubs forever.
    private const int MaxRetainedTombstones = 500;

    private static List<QuickCaptureItem> PruneTombstones(List<QuickCaptureItem> items)
    {
        if (items.Count(item => item.IsDeleted) <= MaxRetainedTombstones)
        {
            return items;
        }

        var retainedIds = items
            .Where(item => item.IsDeleted)
            .OrderByDescending(item => item.UpdatedAt)
            .Take(MaxRetainedTombstones)
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        return items
            .Where(item => !item.IsDeleted || retainedIds.Contains(item.Id))
            .ToList();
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

    private static string GetDeduplicationKey(QuickCaptureItem item)
    {
        // Stripped tombstones share empty content keys — dedup them by id
        // so distinct deletes never collapse into one record.
        if (item.IsDeleted)
        {
            return $"deleted:{item.Id}";
        }

        if (!string.IsNullOrWhiteSpace(item.ContentHash))
        {
            return item.ContentHash;
        }

        if (item.Type == QuickCaptureItemType.Image && !string.IsNullOrWhiteSpace(item.ImagePath))
        {
            return $"image:{item.ImagePath}";
        }

        return item.Body;
    }

    private static void NormalizeSortOrders(List<QuickCaptureItem> items)
    {
        for (int index = 0; index < items.Count; index++)
        {
            items[index].SortOrder = index;
        }
    }

    private static void NormalizePinnedSortOrders(List<QuickCaptureItem> items)
    {
        var pinnedItems = items
            .Where(item => item is not null && item.IsPinned)
            .OrderBy(item => item.PinnedSortOrder < 0 ? int.MaxValue : item.PinnedSortOrder)
            .ThenBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAt)
            .ToList();

        for (int index = 0; index < pinnedItems.Count; index++)
        {
            pinnedItems[index].PinnedSortOrder = index;
        }

        foreach (var item in items.Where(item => item is not null && !item.IsPinned))
        {
            item.PinnedSortOrder = -1;
        }
    }
}
