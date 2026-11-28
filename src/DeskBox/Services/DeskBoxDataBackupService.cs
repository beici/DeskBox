using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DeskBox.Core.Persistence;
using DeskBox.FileSafety;
using DeskBox.Models;
using DeskBox.Platform;

using DeskBox.Contracts;
using System.Globalization;

namespace DeskBox.Services;

public sealed partial class DeskBoxDataBackupService
{
    private const int BackupSchemaVersion = 2;
    private const int ScopedCustomWidgetsBackupSchemaVersion = 3;
    // Upper bound the wipe-recovery peek shares so its offer never proposes
    // an archive the restore validator's schema gate would refuse.
    internal const int CurrentBackupSchemaVersion = ScopedCustomWidgetsBackupSchemaVersion;
    private const int MinimumSupportedBackupSchemaVersion = 1;
    private const int MaxPreRestoreBackupCount = 5;
    private const int MaxRestoreFileCount = 100_000;
    // The widget-style document is a small projected JSON (~60 scalar
    // fields); 8 MiB is far beyond any legitimate document.
    private const long MaxWidgetStyleEntryBytes = 8L * 1024 * 1024;
    private const long MaxRestoreFileSizeBytes = 4L * 1024 * 1024 * 1024;
    private const long MaxRestoreTotalSizeBytes = 16L * 1024 * 1024 * 1024;
    private const int MaxSnapshotCopyAttempts = 4;
    private const int MaxScopedRestoreApplyAttempts = 3;
    private static readonly JsonSerializerOptions s_indentedJsonOptions = new() { WriteIndented = true };
    /// <summary>
    /// <see cref="Exception.Data"/> key stamped on the InvalidDataException
    /// for an unsupported schema version so the UI can localize the
    /// failure. Carries the unsupported version number.</summary>
    public const string BackupSchemaVersionDataKey = "DeskBox.BackupSchemaVersion";
    /// <summary>Stamped on InvalidDataException when the archive lacks a usable
    /// manifest — i.e. the picked file is not a DeskBox backup at all.</summary>
    public const string BackupManifestInvalidDataKey = "DeskBox.BackupManifestInvalid";
    private static readonly SettingsJsonContext s_settingsDataJsonContext =
        new(CreateDataJsonOptions());
    private static readonly QuickCaptureJsonContext s_quickCaptureDataJsonContext =
        new(CreateDataJsonOptions());
    private static readonly TodoJsonContext s_todoDataJsonContext =
        new(CreateDataJsonOptions());

    private readonly SemaphoreSlim _gate = new(1, 1);

    // Set by CancelPendingRestoreAsync so a restore that is already applying
    // can stop at its next domain boundary. It cannot rely on the cancel
    // token: the apply runs on its own token, and waiting for _gate to be free
    // would only deliver the cancel after the swap had already happened.
    private volatile bool _restoreCancelRequested;
    private readonly string _rootPath;
    private readonly string _recoveryRootPath;
    private volatile AutomaticBackupOptions _automaticBackupOptions = AutomaticBackupOptions.Default;
    private volatile string? _lastAutomaticSnapshotFallbackMessage;
    private readonly ConcurrentDictionary<string, string> _cachedLatestAutoSnapshotPathByDir =
        new(StringComparer.OrdinalIgnoreCase);
    private int _automaticSnapshotDirectoryScanCount;

    internal int AutomaticSnapshotDirectoryScanCountForTesting =>
        Volatile.Read(ref _automaticSnapshotDirectoryScanCount);

    /// <summary>
    /// Current automatic-backup schedule and folder policy. Updated from live
    /// settings; the default matches the pre-setting behavior (daily, 7 kept,
    /// default recovery folder).
    /// </summary>
    public AutomaticBackupOptions AutomaticBackupOptions => _automaticBackupOptions;

    /// <summary>
    /// Set when the most recent automatic snapshot had to fall back from the
    /// configured custom directory to the default recovery directory; cleared
    /// once a snapshot succeeds in the configured directory again.
    /// </summary>
    public string? LastAutomaticSnapshotFallbackMessage => _lastAutomaticSnapshotFallbackMessage;

    /// <summary>
    /// Raised once per fallback streak when an automatic snapshot falls back
    /// from the configured custom directory to the default recovery directory.
    /// </summary>
    public event Action? AutomaticSnapshotFallbackDetected;

    public void UpdateAutomaticBackupOptions(AutomaticBackupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _automaticBackupOptions = options;
        if (options.CustomDirectory is null)
        {
            _lastAutomaticSnapshotFallbackMessage = null;
        }
    }

    public DeskBoxDataBackupService()
        : this(
            DeskBoxDataPathService.Current.RootPath,
            DeskBoxDataPathService.Current.RecoveryDirectory)
    {
    }

    internal DeskBoxDataBackupService(string rootPath, string? recoveryRootPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _rootPath = Path.GetFullPath(rootPath);
        _recoveryRootPath = Path.GetFullPath(
            string.IsNullOrWhiteSpace(recoveryRootPath)
                ? Path.Combine(Path.GetDirectoryName(_rootPath) ?? _rootPath, "DeskBox-Recovery")
                : recoveryRootPath);
    }

    private Func<bool>? _isRecoveryOfferPending;

    /// <summary>
    /// Wires the wipe-recovery pending probe. While a recovery decision is
    /// pending (its marker exists), scheduled automatic snapshots stay paused:
    /// every snapshot of the fresh-default profile would occupy a retention
    /// slot and evict the pre-wipe snapshots the recovery offer exists to
    /// serve. Manual "back up now" (forced) snapshots stay available — the
    /// user is already looking at the backup page.
    /// </summary>
    public void SetRecoveryOfferPauseProbe(Func<bool>? isPending) => _isRecoveryOfferPending = isPending;

    private Func<string?>? _recoverySnapshotRetentionPin;

    /// <summary>
    /// Wires the pending-recovery snapshot pin. While a wipe-recovery
    /// decision is pending, the marker-referenced archive is exempt from
    /// retention pruning (it does not consume a retention slot), so manual
    /// "back up now" runs during the pending window cannot evict the
    /// snapshot the offer restores from. The pin ends with the marker, the
    /// same lifecycle <see cref="PrunePreRestoreBackups"/> gives its
    /// safety-archive pin.
    /// </summary>
    public void SetRecoverySnapshotRetentionPin(Func<string?>? pinProvider) =>
        _recoverySnapshotRetentionPin = pinProvider;

    private bool IsRecoveryOfferPauseActive =>
        _isRecoveryOfferPending?.Invoke() == true;

    internal string DataDirectory => Path.Combine(_rootPath, "data");

    /// <summary>
    /// Automatic snapshots are retained outside the app-data root so they
    /// survive a normal direct-install uninstall and can be restored after
    /// reinstall. On the store channel, MSIX AppData write virtualization
    /// places them under Packages/[PFN]/LocalCache instead: they are
    /// deleted with the package on uninstall but kept across updates over
    /// the same PackageFamilyName.
    /// </summary>
    internal string AutomaticSnapshotDirectory => Path.Combine(_recoveryRootPath, "automatic");

    /// <summary>
    /// Directory the next automatic snapshot will be written to: the
    /// configured custom directory when it is usable, otherwise the default
    /// recovery directory. Only the directory shape is validated here; write
    /// access is probed when a snapshot is actually created.
    /// </summary>
    public string EffectiveAutomaticSnapshotDirectory =>
        ResolveAutomaticSnapshotTarget(probeWriteAccess: false).Directory;

    /// <summary>
    /// Folder status for the settings UI: which custom directory is configured
    /// and whether it would be used right now. Missing directories are still
    /// reported as active because they are created on demand.
    /// </summary>
    public AutomaticBackupDirectoryStatus GetAutomaticBackupDirectoryStatus()
    {
        AutomaticSnapshotTarget target = ResolveAutomaticSnapshotTarget(probeWriteAccess: false);
        return new AutomaticBackupDirectoryStatus(
            _automaticBackupOptions.CustomDirectory,
            target.Directory,
            target.Directory != AutomaticSnapshotDirectory);
    }

    /// <summary>
    /// Validates a user-selected folder for automatic snapshots. Folders inside
    /// the app-data root are rejected because snapshots would then back up the
    /// recovery copies of previous snapshots.
    /// </summary>
    public bool IsValidCustomAutomaticBackupDirectory(string path, out string? rejectionReasonKey)
    {
        rejectionReasonKey = null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (IsPathInsideDirectory(fullPath, _rootPath))
            {
                rejectionReasonKey = "Settings.DataBackup.AutomaticBackupDirectory.InvalidInsideDataRoot";
                return false;
            }

            if (DragDrop.StoreVirtualizedPathPolicy.IsWriteBlockedDestination(fullPath))
            {
                rejectionReasonKey = "Widget.DropBlocked.StoreVirtualizedAppData";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            rejectionReasonKey = "Settings.DataBackup.AutomaticBackupDirectory.InvalidPath";
            return false;
        }
    }

    private readonly record struct AutomaticSnapshotTarget(string Directory, bool UsedFallback);

    private AutomaticSnapshotTarget ResolveAutomaticSnapshotTarget(bool probeWriteAccess)
    {
        string? customDirectory = _automaticBackupOptions.CustomDirectory;
        if (string.IsNullOrWhiteSpace(customDirectory))
        {
            return new AutomaticSnapshotTarget(AutomaticSnapshotDirectory, UsedFallback: false);
        }

        try
        {
            string fullPath = Path.GetFullPath(customDirectory.Trim());
            if (IsPathInsideDirectory(fullPath, _rootPath))
            {
                App.Log(
                    $"[DataBackup] Custom backup directory '{fullPath}' is inside the DeskBox data root; " +
                    "using the default recovery directory instead.");
                return new AutomaticSnapshotTarget(AutomaticSnapshotDirectory, UsedFallback: true);
            }

            // A file occupying the path can never become the snapshot directory.
            if (File.Exists(fullPath))
            {
                App.Log(
                    $"[DataBackup] Custom backup directory '{fullPath}' is a file; " +
                    "using the default recovery directory instead.");
                return new AutomaticSnapshotTarget(AutomaticSnapshotDirectory, UsedFallback: true);
            }

            if (probeWriteAccess)
            {
                Directory.CreateDirectory(fullPath);
                // Probe write access so read-only locations fall back to the
                // default directory instead of failing every snapshot attempt.
                string probePath = Path.Combine(
                    fullPath,
                    $".deskbox-backup-probe-{Guid.NewGuid():N}");
                File.WriteAllText(probePath, string.Empty);
                TryDeleteFile(probePath);
            }

            return new AutomaticSnapshotTarget(fullPath, UsedFallback: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            App.Log(
                $"[DataBackup] Custom backup directory '{customDirectory}' is not usable ({ex.Message}); " +
                "using the default recovery directory instead.");
            return new AutomaticSnapshotTarget(AutomaticSnapshotDirectory, UsedFallback: true);
        }
    }

    // Keep snapshots written by builds released before recovery isolation
    // visible and restorable during the transition.
    internal string LegacyAutomaticSnapshotDirectory => Path.Combine(_rootPath, "backups", "automatic");

    internal string PreRestoreBackupDirectory => Path.Combine(_rootPath, "backups", "pre-restore");

    internal string RestoreStagingDirectory => Path.Combine(_rootPath, "restore-staging");

    internal string BackupSnapshotStagingDirectory => Path.Combine(_rootPath, "backup-staging");

    internal string PendingRestoreMarkerPath => Path.Combine(_rootPath, "restore-pending.json");

    public async Task<string?> CreateAutomaticSnapshotIfDueAsync(
        CancellationToken cancellationToken = default)
    {
        return await CreateAutomaticSnapshotAsync(force: false, cancellationToken);
    }

    public async Task<string?> CreateAutomaticSnapshotNowAsync(
        CancellationToken cancellationToken = default)
    {
        return await CreateAutomaticSnapshotAsync(force: true, cancellationToken);
    }

    private async Task<string?> CreateAutomaticSnapshotAsync(
        bool force,
        CancellationToken cancellationToken)
    {
        return (await CreateAutomaticSnapshotResultAsync(force, cancellationToken)).ArchivePath;
    }

    public async Task<LocalBackupResult> CreateAutomaticSnapshotResultAsync(
        bool force,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!force && IsRecoveryOfferPauseActive)
            {
                App.Log("[DataBackup] Skipped the scheduled snapshot: a recovery decision is pending; " +
                        "automatic snapshots stay paused until the user answers the recovery offer.");
                return new(BackupOutcome.Skipped);
            }

            AutomaticBackupOptions options = _automaticBackupOptions;
            // "Back up now" (force) stays available even when the schedule is off.
            if (!options.IsEnabled && !force)
            {
                return new(BackupOutcome.Skipped);
            }

            TimeSpan minInterval = TimeSpan.FromMinutes(Math.Max(1, options.IntervalMinutes));
            if (!force)
            {
                AutomaticSnapshotTarget candidateTarget = ResolveAutomaticSnapshotTarget(probeWriteAccess: false);
                if (HasRecentAutomaticSnapshot(candidateTarget.Directory, minInterval))
                {
                    return new(BackupOutcome.Skipped);
                }
            }

            if (!HasBackupSourceData())
            {
                return new(BackupOutcome.Skipped);
            }

            AutomaticSnapshotTarget target = ResolveAutomaticSnapshotTarget(probeWriteAccess: true);
            Directory.CreateDirectory(target.Directory);
            if (!force && HasRecentAutomaticSnapshot(target.Directory, minInterval))
            {
                return new(BackupOutcome.Skipped);
            }

            string snapshotPath = GetAvailableArchivePath(
                target.Directory,
                string.Create(CultureInfo.InvariantCulture, $"DeskBox-Auto-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
            await CreateArchiveCoreAsync(snapshotPath, "automatic", cancellationToken);
            _cachedLatestAutoSnapshotPathByDir[target.Directory] = snapshotPath;
            // Deep review R15 (F7 audit): the archive is durable at this
            // point — a retention-prune or directory enumeration throwing
            // (custom directory on a slow network share) used to report the
            // WHOLE run as Failed and skip the fallback-status bookkeeping,
            // even though the snapshot itself was fine. Prune and the
            // fallback bookkeeping now degrade to log lines.
            try
            {
                PruneAutomaticSnapshots(
                    target.Directory,
                    options.RetentionCount,
                    _recoverySnapshotRetentionPin?.Invoke());
            }
            catch (Exception pruneEx)
            {
                App.Log($"[DataBackup] Automatic snapshot retention prune failed (snapshot kept): {pruneEx}");
            }
            if (target.UsedFallback)
            {
                string fallbackMessage =
                    $"Custom backup directory '{options.CustomDirectory}' was unavailable; " +
                    $"snapshot saved to '{target.Directory}'.";
                bool firstFallbackInStreak = _lastAutomaticSnapshotFallbackMessage is null;
                _lastAutomaticSnapshotFallbackMessage = fallbackMessage;
                if (firstFallbackInStreak)
                {
                    AutomaticSnapshotFallbackDetected?.Invoke();
                }
            }
            else
            {
                _lastAutomaticSnapshotFallbackMessage = null;
            }

            App.Log($"[DataBackup] Created automatic snapshot '{snapshotPath}'.");
            return new(BackupOutcome.Succeeded, snapshotPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Log($"[DataBackup] Automatic snapshot failed: {ex}");
            return new(BackupOutcome.Failed, Error: ex.Message);
        }
        finally
        {
            ClearStartupMetadataPin();
            _gate.Release();
        }
    }

    public async Task<string> ExportBackupAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default,
        bool includeClipboard = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        destinationDirectory = Path.GetFullPath(destinationDirectory);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!HasBackupSourceData())
            {
                throw new InvalidOperationException("DeskBox data directory is empty.");
            }

            Directory.CreateDirectory(destinationDirectory);
            string backupPath = GetAvailableArchivePath(
                destinationDirectory,
                FormattableString.Invariant($"DeskBox-Backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
            await CreateArchiveCoreAsync(backupPath, "manual", cancellationToken, includeClipboard: includeClipboard);
            App.Log($"[DataBackup] Exported backup '{backupPath}'.");
            return backupPath;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Domain-scoped cloud backup (roadmap §10): archives only the enabled
    /// domains' data files, plus widget-style.json when the WidgetStyle
    /// domain is on. The manifest carries the domain list so the archive
    /// can never be mistaken for a full backup.
    /// </summary>
    /// <param name="widgetStyleProvider">
    /// Supplies the widget-style document bytes when the scope includes
    /// <see cref="CloudBackupDomain.WidgetStyle"/>; the service itself does
    /// not hold a settings reference, so the caller projects live settings.
    /// </param>
    public async Task<string> ExportScopedBackupAsync(
        string destinationDirectory,
        CloudBackupDomain scope,
        Func<CancellationToken, Task<byte[]?>>? widgetStyleProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        destinationDirectory = Path.GetFullPath(destinationDirectory);
        if (scope == CloudBackupDomain.None)
        {
            throw new ArgumentException("At least one backup domain must be enabled.", nameof(scope));
        }

        await _gate.WaitAsync(cancellationToken);
        string? snapshotRoot = null;
        try
        {
            Directory.CreateDirectory(destinationDirectory);
            snapshotRoot = Path.Combine(BackupSnapshotStagingDirectory, $"scoped-{Guid.NewGuid():N}");
            string snapshotDataDirectory = Path.Combine(snapshotRoot, "data");
            Directory.CreateDirectory(snapshotDataDirectory);

            await CreateScopedDataSnapshotAsync(snapshotDataDirectory, scope, cancellationToken);

            IReadOnlyDictionary<string, byte[]>? rootEntries = null;
            if (scope.HasFlag(CloudBackupDomain.WidgetStyle) && widgetStyleProvider is not null)
            {
                byte[]? styleDocument = await widgetStyleProvider(cancellationToken);
                if (styleDocument is { Length: > 0 })
                {
                    rootEntries = new Dictionary<string, byte[]>
                    {
                        [CloudBackupDomains.WidgetStyleEntryName] = styleDocument
                    };
                }
            }

            string backupPath = GetAvailableArchivePath(
                destinationDirectory,
                string.Create(CultureInfo.InvariantCulture, $"DeskBox-CloudBackup-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
            // The manifest must only claim domains that actually shipped —
            // WidgetStyle without a produced document does not count.
            CloudBackupDomain shippedScope = rootEntries is null
                ? scope & ~CloudBackupDomain.WidgetStyle
                : scope;
            if (shippedScope == CloudBackupDomain.None)
            {
                throw new InvalidOperationException(
                    "The scoped backup would be empty — no domain produced content.");
            }
            await CreateArchiveFromSnapshotAsync(
                backupPath,
                CloudBackupDomains.BackupKind,
                snapshotDataDirectory,
                cancellationToken,
                CloudBackupDomains.ToManifestNames(shippedScope),
                rootEntries,
                DeviceIdentity.Id);
            App.Log($"[DataBackup] Exported scoped backup '{backupPath}' (domains: {shippedScope}).");
            return backupPath;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(snapshotRoot))
            {
                TryDeleteDirectory(snapshotRoot);
            }

            _gate.Release();
        }
    }

    /// <summary>
    /// Copies only the enabled file domains' paths into the snapshot
    /// staging dir. No FileSafety metadata and no OperationGate barrier
    /// here: scoped domains never carry settings/history/journal, and
    /// widget stores are not transaction files — the per-file stable copy
    /// is the existing semantic.
    /// </summary>
    private async Task CreateScopedDataSnapshotAsync(
        string snapshotDataDirectory,
        CloudBackupDomain scope,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(DataDirectory))
        {
            return;
        }

        // Ship only todo stores a live widget actually reads. Orphan
        // widgets/<id>/ dirs (deleted widgets, leftovers of earlier unmapped
        // restores) would otherwise ride along in every backup and poison
        // the destination's remap: each foreign id lands as data no widget
        // displays. An empty live set means "cannot tell" — keep everything
        // rather than silently drop data.
        HashSet<string>? liveTodoIds = scope.HasFlag(CloudBackupDomain.TodoData)
            ? await ReadLiveTodoWidgetIdsAsync(cancellationToken)
            : null;
        HashSet<string>? liveCustomIds = scope.HasFlag(CloudBackupDomain.CustomWidgets)
            ? await ReadLiveWidgetIdsByKindAsync(nameof(WidgetKind.Custom), cancellationToken)
            : null;

        foreach (string sourcePath in Directory
                     .EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativePath = Path.GetRelativePath(DataDirectory, sourcePath)
                .Replace(Path.DirectorySeparatorChar, '/');
            if (!CloudBackupDomains.IsInScope(scope, relativePath))
            {
                continue;
            }

            if (liveTodoIds is not null &&
                CloudBackupDomains.TryGetTodoWidgetId(relativePath) is string todoWidgetId &&
                !liveTodoIds.Contains(todoWidgetId))
            {
                continue;
            }

            if (liveCustomIds is not null &&
                CloudBackupDomains.TryGetCustomWidgetId(relativePath) is string customWidgetId &&
                !liveCustomIds.Contains(customWidgetId))
            {
                continue;
            }

            // Definition files are exported from one immutable active
            // snapshot below. Copying the live legacy files here would allow
            // manifest, logic.js, and locales to come from different
            // generations while the pointer/definitions store is omitted.
            if (scope.HasFlag(CloudBackupDomain.CustomWidgets) &&
                CloudBackupDomains.IsCustomWidgetDefinitionPath(relativePath))
            {
                continue;
            }

            App.MarkStartupProgress();
            string destinationPath = Path.Combine(
                snapshotDataDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await CopyStableSnapshotFileAsync(sourcePath, destinationPath, cancellationToken);
        }

        if (scope.HasFlag(CloudBackupDomain.CustomWidgets))
        {
            await MaterializeActiveCustomWidgetDefinitionsAsync(
                snapshotDataDirectory,
                cancellationToken,
                liveCustomIds);
        }
    }

    private async Task MaterializeActiveCustomWidgetDefinitionsAsync(
        string snapshotDataDirectory,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? allowedWidgetIds = null)
    {
        string liveWidgetsDirectory = Path.Combine(DataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (!Directory.Exists(liveWidgetsDirectory))
        {
            return;
        }

        foreach (string liveWidgetDirectory in Directory
                     .EnumerateDirectories(liveWidgetsDirectory)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string widgetId = Path.GetFileName(liveWidgetDirectory);
            if (widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) ||
                widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase) ||
                (allowedWidgetIds is not null && !allowedWidgetIds.Contains(widgetId)))
            {
                continue;
            }

            CustomWidgetDefinitionSnapshot? snapshot =
                await new CustomWidgetDataStore(widgetId, DataDirectory, createDirectory: false)
                    .ReadDefinitionSnapshotAsync()
                    .ConfigureAwait(false);
            if (snapshot is null)
            {
                continue;
            }

            string destinationWidgetDirectory = Path.Combine(
                snapshotDataDirectory,
                CustomWidgetDataStore.SubdirectoryName,
                widgetId);
            Directory.CreateDirectory(destinationWidgetDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(destinationWidgetDirectory, CustomWidgetDataStore.ManifestFileName),
                snapshot.ManifestJson,
                cancellationToken);

            string logicPath = Path.Combine(destinationWidgetDirectory, CustomWidgetDataStore.LogicJsFileName);
            if (snapshot.LogicJs is null)
            {
                TryDeleteFile(logicPath);
            }
            else
            {
                await File.WriteAllTextAsync(logicPath, snapshot.LogicJs, cancellationToken);
            }

            snapshot.Locales.WriteToDirectoryAtomically(
                Path.Combine(destinationWidgetDirectory, CustomWidgetDataStore.LocalesDirectoryName));
        }
    }

    public async Task<DeskBoxRestorePreparation> PrepareRestoreAsync(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        archivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("The selected DeskBox backup does not exist.", archivePath);
        }

        await _gate.WaitAsync(cancellationToken);
        string? stagingRoot = null;
        try
        {
            stagingRoot = Path.Combine(RestoreStagingDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);

            RestoreArchiveInfo archiveInfo = await ExtractAndValidateRestoreArchiveAsync(
                archivePath,
                stagingRoot,
                cancellationToken);
            if (archiveInfo.Manifest.Domains is { Count: > 0 })
            {
                // A scoped cloud backup holds only its domains — the
                // whole-directory swap below would wipe everything else.
                throw new InvalidDataException(
                    "This is a scoped cloud backup; restore it through cloud restore.");
            }

            string stagedDataDirectory = Path.Combine(stagingRoot, "data");
            await RebaseManagedAttachmentPathsAsync(
                stagedDataDirectory,
                archiveInfo.Manifest.SourceDataPath,
                todoWidgetIdRemaps: null,
                cancellationToken);
            // Pre-restore archives are the safety net for restores: they can
            // be created without settings.json, so they must also be
            // restorable without it. Manual/automatic snapshots stay strict.
            bool allowMissingSettings = string.Equals(
                archiveInfo.Manifest.Kind, "pre-restore", StringComparison.Ordinal);
            ValidateRestoreData(
                stagedDataDirectory,
                requireSettings: !allowMissingSettings,
                allowNewerVersionFallback: IsBackupFromNewerApp(archiveInfo.Manifest.AppVersion));

            var marker = new PendingRestoreMarker(
                stagingRoot,
                archivePath,
                DateTimeOffset.UtcNow,
                archiveInfo.Manifest.CreatedAtUtc,
                archiveInfo.Manifest.AppVersion,
                Domains: null,
                AllowMissingSettings: allowMissingSettings,
                SourceDataPath: archiveInfo.Manifest.SourceDataPath);
            // R21-S1-02: drop the previous pending restore only now, after the
            // new archive has been extracted and validated. Doing it up front
            // meant a rejected archive silently cancelled the restore the user
            // had already prepared.
            // R21-V6-04: record what the old marker pointed at, publish the new
            // marker first, and only then delete the old staging tree. Deleting
            // the marker first left a window where a crash (or a failed marker
            // write) cancelled the prepared restore without recording its
            // replacement.
            string? previousStagingRoot = TryReadPendingRestoreMarker()?.StagingRoot;
            await WritePendingRestoreMarkerAtomicallyAsync(
                PendingRestoreMarkerPath,
                marker,
                cancellationToken);
            DeletePreviousPendingRestore(stagingRoot, previousStagingRoot);
            App.Log($"[DataBackup] Prepared restore from '{archivePath}'.");
            return new DeskBoxRestorePreparation(
                archiveInfo.Manifest.CreatedAtUtc,
                archiveInfo.Manifest.AppVersion,
                archiveInfo.FileCount,
                archiveInfo.TotalUncompressedBytes,
                archiveInfo.Manifest.SchemaVersion,
                archiveInfo.Manifest.SchemaVersion >= 2,
                IsFromNewerAppVersion: IsBackupFromNewerApp(archiveInfo.Manifest.AppVersion),
                ArchivePath: archivePath,
                PreparedAtUtc: marker.PreparedAtUtc);
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(stagingRoot))
            {
                TryDeleteDirectory(stagingRoot);
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Scoped cloud restore (roadmap §10): stages a cloud backup and marks
    /// it pending with the domain list. Apply replaces ONLY the staged
    /// domains' files in the live data directory — every other path stays
    /// untouched, and the marker makes a mid-apply crash retry-safe.
    /// </summary>
    /// <param name="requestedDomains">
    /// Domains the user asked to restore; the applied scope is the
    /// intersection with the archive's manifest domains (an archive lacking
    /// a requested domain simply cannot provide it).
    /// </param>
    public async Task<DeskBoxRestorePreparation> PrepareScopedRestoreAsync(
        string archivePath,
        CloudBackupDomain requestedDomains,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        archivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("The selected DeskBox backup does not exist.", archivePath);
        }

        await _gate.WaitAsync(cancellationToken);
        string? stagingRoot = null;
        try
        {
            stagingRoot = Path.Combine(RestoreStagingDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);

            RestoreArchiveInfo archiveInfo = await ExtractAndValidateRestoreArchiveAsync(
                archivePath,
                stagingRoot,
                cancellationToken);

            CloudBackupDomain manifestScope = CloudBackupDomains.FromManifestNames(
                archiveInfo.Manifest.Domains);
            if (manifestScope == CloudBackupDomain.None)
            {
                throw new InvalidDataException(
                    "This is not a scoped cloud backup; use the full restore flow.");
            }

            CloudBackupDomain appliedScope = manifestScope & requestedDomains;
            if (appliedScope == CloudBackupDomain.None)
            {
                throw new InvalidDataException(
                    "The backup does not contain any of the requested domains.");
            }

            bool hasUnknownManifestDomains = archiveInfo.Manifest.Domains is { Count: > 0 } rawDomains &&
                rawDomains.Any(static name => !CloudBackupDomains.TryFromManifestName(name, out _));
            string stagedDataDirectory = Path.Combine(stagingRoot, "data");
            if (Directory.Exists(stagedDataDirectory))
            {
                foreach (string stagedFile in Directory.EnumerateFiles(
                             stagedDataDirectory, "*", SearchOption.AllDirectories))
                {
                    string stagedRelative = Path
                        .GetRelativePath(stagedDataDirectory, stagedFile)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (!CloudBackupDomains.IsInScope(manifestScope, stagedRelative))
                    {
                        if (hasUnknownManifestDomains)
                        {
                            continue;
                        }
                        throw new InvalidDataException(
                            $"Scoped backup entry '{stagedRelative}' is outside the manifest domains.");
                    }
                }
            }
            // Remap order matters: plan source→target ids, move the staged
            // widget dirs, THEN rebase attachment paths — embedded FilePaths
            // carry the source id, so the rebase rewrites widgets/<source>
            // to widgets/<target> while the moved files already sit there.
            TodoRestorePlan todoPlan = appliedScope.HasFlag(CloudBackupDomain.TodoData)
                ? await PlanOrphanedTodoWidgetRemapsAsync(
                    stagingRoot, stagedDataDirectory, cancellationToken)
                : TodoRestorePlan.Empty;
            await ApplyTodoRestorePlanAsync(stagedDataDirectory, todoPlan, cancellationToken);

            // Remaps AND merges are both "source store landed on a live
            // widget" — report them together so the confirm dialog counts
            // every redirected source store.
            IReadOnlyList<DeskBoxTodoWidgetRemap> remaps =
                todoPlan.Merges.Count == 0
                    ? todoPlan.Remaps
                    : todoPlan.Remaps.Concat(todoPlan.Merges).ToList();
            IReadOnlyList<string> unmapped = todoPlan.Unmapped;
            IReadOnlyDictionary<string, string>? todoWidgetIdRemaps =
                todoPlan.Remaps.Count + todoPlan.Merges.Count > 0
                    ? todoPlan.Remaps.Concat(todoPlan.Merges)
                        .ToDictionary(
                            r => r.SourceWidgetId,
                            r => r.TargetWidgetId,
                            StringComparer.Ordinal)
                    : null;
            await RebaseManagedAttachmentPathsAsync(
                stagedDataDirectory, archiveInfo.Manifest.SourceDataPath, todoWidgetIdRemaps, cancellationToken);
            ValidateScopedRestoreData(stagedDataDirectory, appliedScope, IsBackupFromNewerApp(archiveInfo.Manifest.AppVersion));
            IReadOnlyList<DeskBoxDomainItemCount> domainItemCounts =
                CountStagedDomainItems(stagedDataDirectory, appliedScope);
            int attachmentReferences =
                CountStagedAttachmentReferences(stagedDataDirectory, appliedScope);

            var marker = new PendingRestoreMarker(
                stagingRoot,
                archivePath,
                DateTimeOffset.UtcNow,
                archiveInfo.Manifest.CreatedAtUtc,
                archiveInfo.Manifest.AppVersion,
                CloudBackupDomains.ToManifestNames(appliedScope),
                ScopedRestoreConfirmed: false);
            // R21-S1-02: same ordering rule as PrepareRestoreAsync - the
            // previous pending restore survives a rejected archive.
            // R21-V6-04: publish the replacement marker before deleting what the
            // old one pointed at.
            string? previousStagingRoot = TryReadPendingRestoreMarker()?.StagingRoot;
            await WritePendingRestoreMarkerAtomicallyAsync(
                PendingRestoreMarkerPath,
                marker,
                cancellationToken);
            DeletePreviousPendingRestore(stagingRoot, previousStagingRoot);
            App.Log($"[DataBackup] Prepared scoped restore from '{archivePath}' (domains: {appliedScope}).");
            return new DeskBoxRestorePreparation(
                archiveInfo.Manifest.CreatedAtUtc,
                archiveInfo.Manifest.AppVersion,
                archiveInfo.FileCount,
                archiveInfo.TotalUncompressedBytes,
                archiveInfo.Manifest.SchemaVersion,
                archiveInfo.Manifest.SchemaVersion >= 2,
                CloudBackupDomains.ToManifestNames(appliedScope),
                archiveInfo.Manifest.SourceDeviceId,
                remaps,
                unmapped,
                domainItemCounts,
                attachmentReferences,
                IsFromNewerAppVersion: IsBackupFromNewerApp(archiveInfo.Manifest.AppVersion));
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(stagingRoot))
            {
                TryDeleteDirectory(stagingRoot);
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Scoped-archive validation: the staged data dir must hold only files
    /// inside the applied domains (a tampered archive must never reach
    /// non-domain paths), and each domain store file must parse.
    /// </summary>
    private static void ValidateScopedRestoreData(
        string stagedDataDirectory,
        CloudBackupDomain appliedScope,
        bool allowNewerVersionFallback = false)
    {
        foreach (CloudBackupDomain domain in CloudBackupDomains.FileDomains)
        {
            if (appliedScope.HasFlag(domain) && domain == CloudBackupDomain.QuickCaptureData)
            {
                ValidateJsonFileIfPresent<QuickCaptureStoreData>(
                    Path.Combine(stagedDataDirectory, "quick-capture", "quick-capture.json"),
                    s_quickCaptureDataJsonContext.StoreData,
                    allowNewerVersionFallback);
            }
        }

        if (!Directory.Exists(stagedDataDirectory))
        {
            return;
        }

        string widgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
        if (appliedScope.HasFlag(CloudBackupDomain.TodoData) && Directory.Exists(widgetsDirectory))
        {
            foreach (string todoPath in Directory.EnumerateFiles(widgetsDirectory, "todo.json", SearchOption.AllDirectories))
            {
                ValidateJsonFileIfPresent<TodoWidgetData>(todoPath, s_todoDataJsonContext.StoreData, allowNewerVersionFallback);
            }
        }

        string customWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (appliedScope.HasFlag(CloudBackupDomain.CustomWidgets) && Directory.Exists(customWidgetsDirectory))
        {
            ValidateCustomWidgetsDirectory(customWidgetsDirectory, allowNewerVersionFallback);
        }
    }

    /// <summary>
    /// Live-item count per applied item domain, for the restore confirm
    /// dialog: a manifest domain can legally hold zero records (the backup
    /// was taken before any data existed), and restoring it still wipes the
    /// local domain — the preview must say so. Tombstoned items do not
    /// count. A store that fails to parse contributes zero rather than
    /// failing the restore the validation step already accepted.
    /// </summary>
    private static IReadOnlyList<DeskBoxDomainItemCount> CountStagedDomainItems(
        string stagedDataDirectory,
        CloudBackupDomain appliedScope)
    {
        var counts = new List<DeskBoxDomainItemCount>(2);

        if (appliedScope.HasFlag(CloudBackupDomain.TodoData))
        {
            int items = 0;
            string widgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
            if (Directory.Exists(widgetsDirectory))
            {
                foreach (string todoPath in Directory.EnumerateFiles(
                             widgetsDirectory,
                             "todo.json",
                             SearchOption.AllDirectories))
                {
                    items += CountLiveItems<TodoWidgetData>(
                        todoPath,
                        s_todoDataJsonContext.StoreData,
                        data => data.Items?.Count(item => item is { IsDeleted: false }) ?? 0);
                }
            }

            counts.Add(new DeskBoxDomainItemCount(
                CloudBackupDomains.ToManifestName(CloudBackupDomain.TodoData), items));
        }

        if (appliedScope.HasFlag(CloudBackupDomain.QuickCaptureData))
        {
            int items = CountLiveItems<QuickCaptureStoreData>(
                Path.Combine(stagedDataDirectory, "quick-capture", "quick-capture.json"),
                s_quickCaptureDataJsonContext.StoreData,
                data =>
                    (data.Items?.Count(item => item is { IsDeleted: false }) ?? 0) +
                    (data.RecentItems?.Count(item => item is { IsDeleted: false }) ?? 0));
            counts.Add(new DeskBoxDomainItemCount(
                CloudBackupDomains.ToManifestName(CloudBackupDomain.QuickCaptureData), items));
        }

        if (appliedScope.HasFlag(CloudBackupDomain.CustomWidgets))
        {
            int widgetCount = 0;
            string customWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
            if (Directory.Exists(customWidgetsDirectory))
            {
                foreach (string widgetDir in Directory.EnumerateDirectories(customWidgetsDirectory))
                {
                    string widgetId = Path.GetFileName(widgetDir);
                    if (widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) ||
                        widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (File.Exists(Path.Combine(widgetDir, "manifest.json")) ||
                        File.Exists(Path.Combine(widgetDir, "store.json")))
                    {
                        widgetCount++;
                    }
                }
            }

            counts.Add(new DeskBoxDomainItemCount(
                CloudBackupDomains.ToManifestName(CloudBackupDomain.CustomWidgets), widgetCount));
        }

        return counts;
    }

    private static int CountLiveItems<TData>(
        string storePath,
        JsonTypeInfo<TData> typeInfo,
        Func<TData, int> countItems)
    {
        try
        {
            if (!File.Exists(storePath))
            {
                return 0;
            }

            TData? data = JsonSerializer.Deserialize(File.ReadAllText(storePath), typeInfo);
            return data is null ? 0 : countItems(data);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            App.Log($"[DataBackup] Item count skipped for '{storePath}': {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// Distinct attachment/image references inside the staged item data.
    /// Attachment files are excluded from cloud backups by design, so the
    /// confirm dialog uses this count to warn that these references will
    /// dangle on a device that does not hold the files.
    /// </summary>
    private static int CountStagedAttachmentReferences(
        string stagedDataDirectory,
        CloudBackupDomain appliedScope)
    {
        int references = 0;

        if (appliedScope.HasFlag(CloudBackupDomain.TodoData))
        {
            string widgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
            if (Directory.Exists(widgetsDirectory))
            {
                foreach (string todoPath in Directory.EnumerateFiles(
                             widgetsDirectory,
                             "todo.json",
                             SearchOption.AllDirectories))
                {
                    references += CountLiveItems<TodoWidgetData>(
                        todoPath,
                        s_todoDataJsonContext.StoreData,
                        data => (data.Items ?? []).Sum(item =>
                            item is null ? 0 : CountAttachmentPaths(item.Attachments, null)));
                }
            }
        }

        if (appliedScope.HasFlag(CloudBackupDomain.QuickCaptureData))
        {
            references += CountLiveItems<QuickCaptureStoreData>(
                Path.Combine(stagedDataDirectory, "quick-capture", "quick-capture.json"),
                s_quickCaptureDataJsonContext.StoreData,
                data => (data.Items ?? []).Concat(data.RecentItems ?? []).Sum(item =>
                    item is null ? 0 : CountAttachmentPaths(item.Attachments, item.ImagePath)));
        }

        if (appliedScope.HasFlag(CloudBackupDomain.CustomWidgets))
        {
            string customWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
            if (Directory.Exists(customWidgetsDirectory))
            {
                foreach (string storePath in Directory.EnumerateFiles(
                             customWidgetsDirectory,
                             "store.json",
                             SearchOption.AllDirectories))
                {
                    references += CountLiveItems<CustomWidgetStorePayload>(
                        storePath,
                        CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload,
                        CountCustomWidgetAttachmentPaths);
                }
            }
        }

        return references;
    }

    private static int CountAttachmentPaths(
        IEnumerable<TodoAttachment>? attachments,
        string? imagePath)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TodoAttachment attachment in attachments ?? [])
        {
            if (attachment is not null && !string.IsNullOrWhiteSpace(attachment.FilePath))
            {
                paths.Add(attachment.FilePath.Trim());
            }
        }

        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            paths.Add(imagePath.Trim());
        }

        return paths.Count;
    }

    /// <summary>
    /// Todo stores are keyed by widget id, which is device-local. A snapshot
    /// taken on another device — or before the widget was deleted and
    /// recreated — stages widgets/&lt;id&gt;/ dirs the live settings do not
    /// know; restoring them verbatim would wipe the live stores AND leave
    /// the restored data invisible. This is a pure plan: it only decides
    /// source→target id pairs and never touches the file system, so the
    /// caller can move dirs first and then rebase attachment paths with
    /// the remap applied.
    ///
    /// Pairing: orphans map onto free live widgets in id order — when the
    /// snapshot carries more source lists than this device has free widgets,
    /// the leftovers merge by item id into a target that will exist after
    /// the restore rather than landing invisible under a foreign id. Only
    /// a device with no todo widget at all leaves orphans unmapped —
    /// preserved on disk under the source id and reported.
    /// </summary>
    private async Task<TodoRestorePlan> PlanOrphanedTodoWidgetRemapsAsync(
        string stagingRoot,
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        const int MaxOrphanScanDepth = 64;
        string stagedWidgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
        if (!Directory.Exists(stagedWidgetsDirectory))
        {
            return TodoRestorePlan.Empty;
        }

        // Widget dirs that actually carry todo-domain payload in the snapshot.
        var stagedIds = new List<string>();
        foreach (string widgetDir in Directory.EnumerateDirectories(stagedWidgetsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool carriesTodoDomain = Directory
                .EnumerateFiles(widgetDir, "*", SearchOption.AllDirectories)
                .Take(MaxOrphanScanDepth)
                .Select(path => Path.GetRelativePath(stagedDataDirectory, path)
                    .Replace(Path.DirectorySeparatorChar, '/'))
                .Any(rel => CloudBackupDomains.IsInDomain(CloudBackupDomain.TodoData, rel));
            if (carriesTodoDomain)
            {
                stagedIds.Add(Path.GetFileName(widgetDir));
            }
        }

        if (stagedIds.Count == 0)
        {
            return TodoRestorePlan.Empty;
        }

        // The archive's widget-style document names the SOURCE device's live
        // widgets, so staged todo dirs it does not list are the source's own
        // orphan leftovers — not user data — and get dropped from the
        // restore. An absent/unreadable document (or one naming none of the
        // staged ids) means "cannot tell": every staged dir stays a
        // candidate rather than risking real data.
        var authoritativeSet = new HashSet<string>(stagedIds, StringComparer.Ordinal);
        HashSet<string>? sourceLiveIds =
            await ReadSourceLiveTodoWidgetIdsAsync(stagingRoot, cancellationToken);
        if (sourceLiveIds is not null)
        {
            var named = stagedIds.Where(sourceLiveIds.Contains).ToList();
            if (named.Count > 0)
            {
                authoritativeSet.IntersectWith(sourceLiveIds);
            }
        }

        List<string> junk = stagedIds
            .Where(id => !authoritativeSet.Contains(id))
            .ToList();

        HashSet<string> liveTodoIds = await ReadLiveTodoWidgetIdsAsync(cancellationToken)
            ?? new HashSet<string>(StringComparer.Ordinal);
        List<string> orphans = stagedIds
            .Where(id => authoritativeSet.Contains(id) && !liveTodoIds.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        List<string> freeTargets = liveTodoIds
            .Where(id => !authoritativeSet.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        var remaps = new List<DeskBoxTodoWidgetRemap>();
        var merges = new List<DeskBoxTodoWidgetRemap>();
        var unmapped = new List<string>();

        int pairs = Math.Min(orphans.Count, freeTargets.Count);
        for (int index = 0; index < pairs; index++)
        {
            remaps.Add(new DeskBoxTodoWidgetRemap(orphans[index], freeTargets[index]));
        }

        if (orphans.Count > pairs)
        {
            // The merge target must be a widget whose staged store exists
            // after the plan is applied: the first paired target, else the
            // first live widget whose own store is already in the snapshot.
            string? mergeTarget = remaps.Count > 0
                ? remaps[0].TargetWidgetId
                : liveTodoIds
                    .Where(authoritativeSet.Contains)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .FirstOrDefault();
            foreach (string leftover in orphans.Skip(pairs))
            {
                if (mergeTarget is null)
                {
                    unmapped.Add(leftover);
                }
                else
                {
                    merges.Add(new DeskBoxTodoWidgetRemap(leftover, mergeTarget));
                }
            }
        }

        return new TodoRestorePlan(remaps, merges, unmapped, junk);
    }

    /// <summary>
    /// Widget ids the archive's widget-style document lists as live Todo
    /// widgets on the source device — the liveness signal that lets the
    /// restore tell real todo stores apart from the source's orphan debris.
    /// Null when the document is absent, unreadable, or carries no widget
    /// map (callers fall back to treating every staged dir as candidate).
    /// </summary>
    private static async Task<HashSet<string>?> ReadSourceLiveTodoWidgetIdsAsync(
        string stagingRoot,
        CancellationToken cancellationToken)
    {
        string documentPath = Path.Combine(
            stagingRoot, CloudBackupDomains.WidgetStyleEntryName);
        if (!File.Exists(documentPath))
        {
            return null;
        }

        try
        {
            JsonObject? document = JsonNode
                .Parse(await File.ReadAllBytesAsync(documentPath, cancellationToken))
                ?.AsObject();
            // Same shape check the apply path enforces — a foreign document
            // must never decide which staged stores count as live.
            if (document?["kind"] is not JsonValue docKindValue ||
                !docKindValue.TryGetValue(out string? docKind) ||
                !string.Equals(docKind, "widget-style", StringComparison.Ordinal) ||
                document["widgets"] is not JsonObject widgets)
            {
                return null;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string id, JsonNode? style) in widgets)
            {
                if (style is JsonObject styleObject &&
                    styleObject["widgetKind"] is JsonValue kindValue &&
                    kindValue.TryGetValue(out string? kind) &&
                    string.Equals(kind, nameof(WidgetKind.Todo), StringComparison.OrdinalIgnoreCase))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Log($"[DataBackup] Could not read source widget liveness for scoped remap: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Materializes the plan inside the staging directory: junk source dirs
    /// are deleted, remap dirs move onto the target id, and merge sources
    /// append their items into the target store before being deleted. Runs
    /// before attachment-path rebasing: embedded FilePaths carry the source
    /// id, so the rebase rewrites widgets/&lt;source&gt; to
    /// widgets/&lt;target&gt; while the payload already sits there.
    /// </summary>
    private static async Task ApplyTodoRestorePlanAsync(
        string stagedDataDirectory,
        TodoRestorePlan plan,
        CancellationToken cancellationToken)
    {
        string stagedWidgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
        foreach (string junkId in plan.JunkSourceIds)
        {
            TryDeleteDirectory(Path.Combine(stagedWidgetsDirectory, junkId));
            App.Log($"[DataBackup] Scoped restore dropped source-orphan todo store '{junkId}'.");
        }

        foreach (DeskBoxTodoWidgetRemap remap in plan.Remaps)
        {
            // freeTargets excludes staged ids by construction, so the
            // destination directory cannot already exist in the snapshot.
            Directory.Move(
                Path.Combine(stagedWidgetsDirectory, remap.SourceWidgetId),
                Path.Combine(stagedWidgetsDirectory, remap.TargetWidgetId));
            App.Log($"[DataBackup] Scoped restore remapped todo store '{remap.SourceWidgetId}' -> '{remap.TargetWidgetId}'.");
        }

        foreach (IGrouping<string, DeskBoxTodoWidgetRemap> group in plan.Merges
                     .GroupBy(merge => merge.TargetWidgetId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetStore = new TodoWidgetStore(stagedWidgetsDirectory, group.Key);
            TodoWidgetData target = await targetStore.LoadAsync();
            target.Items ??= [];
            var seenIds = new HashSet<string>(
                target.Items.Where(item => item is not null).Select(item => item.Id),
                StringComparer.Ordinal);
            int nextSortOrder = target.Items.Count == 0
                ? 0
                : target.Items.Max(item => item?.SortOrder ?? 0) + 1;
            var mergedSourceIds = new List<string>();

            foreach (DeskBoxTodoWidgetRemap merge in group)
            {
                var orphanStore = new TodoWidgetStore(stagedWidgetsDirectory, merge.SourceWidgetId);
                TodoWidgetData orphan = await orphanStore.LoadAsync();
                bool targetHasDraft = HasQuickAddDraftContent(target.QuickAddDraft);
                bool sourceHasDraft = HasQuickAddDraftContent(orphan.QuickAddDraft);
                if (!targetHasDraft && sourceHasDraft)
                {
                    target.QuickAddDraft = CloneQuickAddDraft(orphan.QuickAddDraft);
                }
                else if (targetHasDraft && sourceHasDraft &&
                         !QuickAddDraftsEqual(target.QuickAddDraft, orphan.QuickAddDraft))
                {
                    throw new InvalidDataException(
                        "Scoped Todo restore found conflicting quick-add drafts for a merged widget; both source stores were retained in staging.");
                }

                int appended = 0;
                foreach (TodoItem item in orphan.Items ?? [])
                {
                    if (item is null ||
                        string.IsNullOrWhiteSpace(item.Text) ||
                        !seenIds.Add(item.Id))
                    {
                        continue;
                    }

                    item.SortOrder = nextSortOrder++;
                    target.Items.Add(item);
                    appended++;
                }

                mergedSourceIds.Add(merge.SourceWidgetId);
                App.Log($"[DataBackup] Scoped restore merged {appended} todo item(s) from '{merge.SourceWidgetId}' into '{merge.TargetWidgetId}'.");
            }

            await targetStore.SaveAsync(target);
            foreach (string sourceId in mergedSourceIds)
            {
                TryDeleteDirectory(Path.Combine(stagedWidgetsDirectory, sourceId));
            }
        }
    }

    /// <summary>
    /// Live todo-widget ids from the data dir. widget-layout.json is the
    /// first authority once it exists — it survives a settings.json loss
    /// independently, and the widgets array may already live there while
    /// settings is gone. settings.json is only the pre-adoption fallback; a
    /// wiped device (the disaster-recovery case) has neither file, and the
    /// empty set just leaves every orphan unmapped, which is the honest
    /// answer.
    /// </summary>
    private Task<HashSet<string>?> ReadLiveTodoWidgetIdsAsync(CancellationToken cancellationToken) =>
        ReadLiveWidgetIdsByKindAsync(nameof(WidgetKind.Todo), cancellationToken);

    private async Task<HashSet<string>?> ReadLiveWidgetIdsByKindAsync(
        string expectedKind,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string layoutPath = Path.Combine(DataDirectory, "widget-layout.json");
        string settingsPath = Path.Combine(DataDirectory, "settings.json");

        try
        {
            JsonArray? widgets;
            if (File.Exists(layoutPath))
            {
                byte[] layoutJson = await File.ReadAllBytesAsync(layoutPath, cancellationToken);
                ReadOnlySpan<byte> utf8 = layoutJson;
                if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
                {
                    utf8 = utf8[3..];
                }
                widgets = JsonNode.Parse(utf8)?["layout"]?["widgets"] as JsonArray;
            }
            else if (File.Exists(settingsPath))
            {
                byte[] json = await File.ReadAllBytesAsync(settingsPath, cancellationToken);
                ReadOnlySpan<byte> utf8 = json;
                if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
                {
                    utf8 = utf8[3..];
                }
                widgets = JsonNode.Parse(utf8)?["widgets"] as JsonArray;
            }
            else
            {
                return null;
            }

            if (widgets is null)
            {
                return null;
            }

            foreach (JsonNode? node in widgets)
            {
                if (node is not JsonObject element ||
                    element["id"] is not JsonValue idValue ||
                    !idValue.TryGetValue(out string? id) ||
                    string.IsNullOrEmpty(id) ||
                    element["widgetKind"] is not JsonValue kindValue ||
                    !kindValue.TryGetValue(out string? kind) ||
                    !string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ids.Add(id);
            }
            return ids;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Log($"[DataBackup] Could not enumerate live '{expectedKind}' widgets: {ex.Message}");
            return null;
        }
    }

    public async Task CancelPendingRestoreAsync(CancellationToken cancellationToken = default)
    {
        // Signal the abort before touching _gate. ApplyPendingRestoreAsync
        // holds the gate for its whole run, so waiting on it here only
        // delivered the cancel after the live data had already been replaced,
        // and a token that fired during the wait threw out of this method
        // while the restore carried on to completion.
        //
        // A token that is already cancelled would throw out of the wait below
        // before any apply could observe the flag, and nothing would clear it:
        // the next apply would then discard a payload the user never
        // cancelled. Check it first, and undo the flag if the wait still
        // throws.
        cancellationToken.ThrowIfCancellationRequested();

        _restoreCancelRequested = true;
        bool gateAcquired;
        try
        {
            gateAcquired = await _gate.WaitAsync(TimeSpan.Zero, cancellationToken);
        }
        catch
        {
            _restoreCancelRequested = false;
            throw;
        }

        if (!gateAcquired)
        {
            // An apply owns the gate; it observes the flag at its next domain
            // boundary and discards the staging payload itself.
            return;
        }

        try
        {
            DeletePendingRestoreCore();
            _restoreCancelRequested = false;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<DeskBoxRestoreApplyResult> ApplyPendingRestoreAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        string? rollbackRoot = null;
        bool swapCompleted = false;
        try
        {
            if (_restoreCancelRequested)
            {
                // The cancel arrived while this apply was queued behind another
                // gate holder. Discard the payload instead of swapping it in.
                DeletePendingRestoreCore();
                App.Log("[DataBackup] Discarded a pending restore the user cancelled.");
                return DeskBoxRestoreApplyResult.NoPendingRestore;
            }

            // A full restore moves the live data aside before it swaps the
            // staged copy in. When the swap and its move-back both fail — or
            // the process dies between them — the live directory is left
            // missing while the only copy sits in restore-rollback/<id>/data.
            // Nothing else in the app reads that directory, so the user's
            // data used to be unreachable: the app just started empty. Put it
            // back before anything else looks at the data.
            TryRecoverStrandedRollback();
            PruneStalePreRecoveryParkedDirectories();

            if (!File.Exists(PendingRestoreMarkerPath))
            {
                return DeskBoxRestoreApplyResult.NoPendingRestore;
            }

            PendingRestoreMarker marker = await ReadPendingRestoreMarkerAsync(cancellationToken);
            string stagingRoot = Path.GetFullPath(marker.StagingRoot);
            if (!IsPathInsideDirectory(stagingRoot, RestoreStagingDirectory))
            {
                throw new InvalidDataException("The pending restore staging path is invalid.");
            }

            if (marker.Domains is { Count: > 0 } &&
                marker.ScopedRestoreConfirmed == false)
            {
                // A crash or timed-out shutdown must never apply a cloud
                // restore while its confirmation dialog was still open.
                DeletePendingRestoreCore();
                App.Log("[DataBackup] Discarded an unconfirmed scoped restore.");
                return DeskBoxRestoreApplyResult.NoPendingRestore;
            }

            if (marker.Domains is not { Count: > 0 } && !marker.FullRestoreConfirmed)
            {
                // Same defense for full restores: the marker predates its
                // confirmation dialog, so an unanswered dialog (hidden
                // settings window, exit, crash) must discard the restore
                // instead of swapping the whole data directory on the next
                // launch.
                DeletePendingRestoreCore();
                App.Log("[DataBackup] Discarded an unconfirmed full restore.");
                return DeskBoxRestoreApplyResult.NoPendingRestore;
            }

            if (marker.Domains is { Count: > 0 } markerDomains)
            {
                return await ApplyScopedRestoreCoreAsync(
                    marker,
                    stagingRoot,
                    CloudBackupDomains.FromManifestNames(markerDomains),
                    cancellationToken);
            }

            string stagedDataDirectory = Path.Combine(stagingRoot, "data");
            ValidateRestoreData(
                stagedDataDirectory,
                requireSettings: !marker.AllowMissingSettings,
                allowNewerVersionFallback: IsBackupFromNewerApp(marker.AppVersion));

            marker = await EnsurePreRestoreSafetyBackupAsync(marker, cancellationToken);

            if (_restoreCancelRequested)
            {
                // The safety backup can take a while on a large data set, so
                // re-check before the swap: past this point the live directory
                // is moved aside and a cancel could no longer be honoured
                // without a rollback.
                throw new OperationCanceledException(
                    "The restore was cancelled by the user.");
            }

            // The staged permission store is part of the incoming payload, not an
            // authority for it. Establish local provenance before any directory swap.
            await PrepareRestoredCustomWidgetTrustAsync(
                stagedDataDirectory, stagedDataDirectory, resetPermissions: true, cancellationToken);

            rollbackRoot = Path.Combine(_rootPath, "restore-rollback", Guid.NewGuid().ToString("N"));
            string rollbackDataDirectory = Path.Combine(rollbackRoot, "data");
            Directory.CreateDirectory(rollbackRoot);
            if (Directory.Exists(DataDirectory))
            {
                Directory.Move(DataDirectory, rollbackDataDirectory);
            }

            try
            {
                Directory.Move(stagedDataDirectory, DataDirectory);
                swapCompleted = true;
                CustomWidgetTrustStore.Shared.InvalidateCache();
            }
            catch
            {
                if (!Directory.Exists(DataDirectory) && Directory.Exists(rollbackDataDirectory))
                {
                    Directory.Move(rollbackDataDirectory, DataDirectory);
                }

                throw;
            }

            await Backup.PortableBackupProcessor.EnsureClipboardProtectedAtRestAsync(DataDirectory).ConfigureAwait(false);

            TryDeleteFile(PendingRestoreMarkerPath);
            TryDeleteDirectory(stagingRoot);
            TryDeleteDirectory(rollbackRoot);
            App.Log($"[DataBackup] Applied pending restore from '{marker.ArchivePath}'.");
            return new DeskBoxRestoreApplyResult(
                true,
                true,
                null,
                DeskBoxRestoreApplyKind.Full,
                marker.SourceDataPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Log($"[DataBackup] Pending restore failed: {ex}");
            // Deep review R15 (F7 audit): when BOTH rename attempts failed,
            // the user's entire data set only exists in the rollback
            // directory — name it explicitly so it can be recovered by hand.
            if (!string.IsNullOrWhiteSpace(rollbackRoot) && Directory.Exists(rollbackRoot))
            {
                App.Log($"[DataBackup] User data preserved at rollback path '{rollbackRoot}'.");
            }

            DeletePendingRestoreCore();
            return new DeskBoxRestoreApplyResult(true, false, ex.Message, DeskBoxRestoreApplyKind.Full);
        }
        finally
        {
            // Only drop the rollback copy when it can no longer be the user's
            // only data: a completed swap makes it redundant, and an empty
            // shell has nothing to preserve. When the swap failed and the old
            // copy is still in there, leave it for
            // TryRecoverStrandedRollback() on the next launch — testing
            // "DataDirectory exists" instead used to delete that copy whenever
            // a concurrent writer re-created the live directory (R16-M2-03).
            if (!string.IsNullOrWhiteSpace(rollbackRoot) &&
                Directory.Exists(rollbackRoot))
            {
                bool holdsOldData = Directory.Exists(Path.Combine(rollbackRoot, "data"));
                if (swapCompleted || !holdsOldData)
                {
                    TryDeleteDirectory(rollbackRoot);
                }
            }

            // Every abort path above has consumed the flag; clearing it here
            // keeps a cancel that raced the final boundary check from leaking
            // into the next restore.
            _restoreCancelRequested = false;
            _gate.Release();
        }
    }

    /// <summary>
    /// Applies a scoped cloud restore: replaces only the marked domains'
    /// files inside the live data directory. Everything outside the domains
    /// — settings.json, FileSafety files, other widget stores — is never
    /// touched. The operation is idempotent (staged files are the source of
    /// truth and are not modified), so a mid-apply crash leaves the marker
    /// in place and the next boot simply retries to convergence.
    /// </summary>
    private async Task<DeskBoxRestoreApplyResult> ApplyScopedRestoreCoreAsync(
        PendingRestoreMarker marker,
        string stagingRoot,
        CloudBackupDomain scope,
        CancellationToken cancellationToken)
    {
        string stagedDataDirectory = Path.Combine(stagingRoot, "data");
        try
        {
            // Full local safety net before ANY restore — same as the
            // classic path.
            marker = await EnsurePreRestoreSafetyBackupAsync(marker, cancellationToken);

            Directory.CreateDirectory(DataDirectory);
            foreach (CloudBackupDomain domain in CloudBackupDomains.FileDomains)
            {
                if (!scope.HasFlag(domain))
                {
                    continue;
                }

                if (_restoreCancelRequested)
                {
                    // Each file replacement is atomic, so stopping here leaves
                    // every live file either untouched or fully replaced. The
                    // flag-only cancel handler below deletes the marker and
                    // staging payload, which turns the cancel into a real abort
                    // instead of a request that the restore outruns.
                    throw new OperationCanceledException(
                        "The restore was cancelled by the user.");
                }

                if (!marker.ReplaceItemData)
                {
                    // Additive merge: staged items fold into the live stores
                    // by item id. Nothing local is ever deleted — a live
                    // store the snapshot does not carry keeps its data.
                    if (Directory.Exists(stagedDataDirectory))
                    {
                        if (domain == CloudBackupDomain.TodoData)
                        {
                            await MergeStagedTodoStoresAsync(
                                stagedDataDirectory, cancellationToken);
                        }
                        else if (domain == CloudBackupDomain.QuickCaptureData)
                        {
                            await MergeStagedQuickCaptureStoreAsync(
                                stagedDataDirectory, cancellationToken);
                        }
                        else if (domain == CloudBackupDomain.CustomWidgets)
                        {
                            await MergeStagedCustomWidgetsAsync(
                                stagedDataDirectory, cancellationToken);
                        }
                    }

                    continue;
                }

                // Validate the staging root before any replace path can
                // interpret a missing subtree as an intentionally empty
                // snapshot. In particular, Custom Widgets would otherwise
                // clear every live definition when the marker outlives its
                // staging payload. An existing root with an absent domain is
                // still a valid empty snapshot and retains replace semantics.
                if (!Directory.Exists(stagedDataDirectory))
                {
                    throw new InvalidDataException(
                        "The staged restore payload is missing; the live data was left untouched.");
                }

                if (domain == CloudBackupDomain.CustomWidgets)
                {
                    // A custom definition is one immutable bundle. Applying
                    // manifest, logic.js, and locales through the generic
                    // per-file loop would recreate the torn-generation
                    // failure the versioned store is designed to prevent.
                    await ApplyCustomWidgetsReplaceAsync(
                        stagedDataDirectory,
                        cancellationToken);
                    continue;
                }

                // Snapshot-faithful domain replace: live domain files absent
                // from the staged snapshot are deleted, then staged files
                // are copied in. Non-domain paths are never enumerated.
                string? preservedLiveMirrorFolderPath = null;
                if (domain == CloudBackupDomain.QuickCaptureData)
                {
                    string liveQcStoreDir = Path.Combine(DataDirectory, "quick-capture");
                    if (File.Exists(Path.Combine(liveQcStoreDir, "quick-capture.json")) ||
                        File.Exists(ResilientJsonStore.GetBackupPath(Path.Combine(liveQcStoreDir, "quick-capture.json"))))
                    {
                        try
                        {
                            QuickCaptureStoreData liveQcData = await new QuickCaptureStore(liveQcStoreDir).LoadAsync();
                            preservedLiveMirrorFolderPath = liveQcData.MirrorFolderPath;
                        }
                        catch (Exception ex)
                        {
                            App.Log($"[DataBackup] Could not read live QuickCapture MirrorFolderPath before scoped replace: {ex.Message}");
                        }
                    }
                }

                //
                // Nothing may be deleted until the staged payload for THIS
                // domain is proven to exist. A wiped or half-extracted
                // staging directory — or a marker whose staging was cleaned
                // up after an abandoned attempt while the marker survived —
                // used to take the live store with it and then report
                // success, because the copy phase silently skipped the
                // missing directory.
                string[] stagedFiles = Directory
                    .EnumerateFiles(stagedDataDirectory, "*", SearchOption.AllDirectories)
                    .Where(stagedFile => CloudBackupDomains.IsInDomain(
                        domain,
                        Path.GetRelativePath(stagedDataDirectory, stagedFile)
                            .Replace(Path.DirectorySeparatorChar, '/')))
                    .ToArray();

                if (stagedFiles.Length == 0)
                {
                    // A manifest domain can legally ship zero files (the
                    // backup was taken before any data existed). Overwrite
                    // mode promises to replace the domain with the
                    // snapshot's content, so the live domain must be
                    // emptied — skipping it left stale local data behind
                    // while the restore reported success. Falling through
                    // with an empty staged set does exactly that: the
                    // delete loop below removes every live file the
                    // snapshot does not carry, and no staged file is
                    // written.
                    App.Log(
                        $"[DataBackup] Scoped restore empties domain {domain}: the staged " +
                        "snapshot carries no files for it.");
                }

                // R20-S1-02: stage every file next to its destination and move it
                // into place, then delete only the live files the snapshot does
                // not carry. The previous order (delete the whole live domain,
                // then copy) could be interrupted between the two loops — by the
                // apply-token cancellation or by an IO failure — leaving the live
                // store with files deleted and not yet copied, and the retry
                // budget could not undo that. Each individual replacement is now
                // atomic, so any interruption leaves every live file either
                // untouched or fully replaced.
                var stagedRelativePaths = new HashSet<string>(
                    stagedFiles.Select(stagedFile => Path
                        .GetRelativePath(stagedDataDirectory, stagedFile)
                        .Replace(Path.DirectorySeparatorChar, '/')),
                    StringComparer.OrdinalIgnoreCase);

                if (domain == CloudBackupDomain.CustomWidgets)
                {
                    await PrepareRestoredCustomWidgetTrustAsync(
                        stagedDataDirectory, DataDirectory, resetPermissions: false, cancellationToken);
                }

                foreach (string stagedFile in stagedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string stagedRelative = Path
                        .GetRelativePath(stagedDataDirectory, stagedFile)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    string destinationPath = Path.Combine(
                        DataDirectory,
                        stagedRelative.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                    // V1-08: keep the ".tmp" tail so the backup/domain filters
            // (ShouldIncludeInBackup) already exclude a staged file left behind
            // by an interrupted restore instead of shipping it in the next
            // snapshot.
            string temporaryPath = destinationPath + ".restore.tmp";
                    File.Copy(stagedFile, temporaryPath, overwrite: true);
                    File.Move(temporaryPath, destinationPath, overwrite: true);
                }

                foreach (string liveFile in Directory
                             .EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories)
                             .ToArray())
                {
                    string liveRelative = Path
                        .GetRelativePath(DataDirectory, liveFile)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    if (CloudBackupDomains.IsInDomain(domain, liveRelative) &&
                        !stagedRelativePaths.Contains(liveRelative))
                    {
                        File.Delete(liveFile);
                    }
                }
                if (domain == CloudBackupDomain.QuickCaptureData)
                {
                    string restoredQcStoreDir = Path.Combine(DataDirectory, "quick-capture");
                    if (File.Exists(Path.Combine(restoredQcStoreDir, "quick-capture.json")))
                    {
                        var liveQcStore = new QuickCaptureStore(restoredQcStoreDir);
                        QuickCaptureStoreData restoredQcData = await liveQcStore.LoadAsync();
                        if (!string.Equals(restoredQcData.MirrorFolderPath, preservedLiveMirrorFolderPath, StringComparison.Ordinal))
                        {
                            restoredQcData.MirrorFolderPath = preservedLiveMirrorFolderPath;
                            await liveQcStore.SaveAsync(restoredQcData);
                        }
                    }
                }
            }

            if (scope.HasFlag(CloudBackupDomain.WidgetStyle))
            {
                string styleDocumentPath = Path.Combine(
                    stagingRoot,
                    CloudBackupDomains.WidgetStyleEntryName);
                if (File.Exists(styleDocumentPath))
                {
                    byte[] documentBytes = await File.ReadAllBytesAsync(
                        styleDocumentPath,
                        cancellationToken);
                    WidgetStyleBackupProjection.ApplyResult styleResult =
                        await WidgetStyleBackupProjection.ApplyAsync(
                            documentBytes,
                            Path.Combine(DataDirectory, "settings.json"),
                            Path.Combine(DataDirectory, "widget-layout.json"),
                            cancellationToken);
                    App.Log(
                        $"[DataBackup] Widget style restore: applied={styleResult.Applied}, " +
                        $"shell={styleResult.ShellFieldsPatched}, widgets={styleResult.WidgetsPatched}" +
                        (styleResult.SkippedReason is null ? "." : $", skipped={styleResult.SkippedReason}."));
                }
            }

            if (scope.HasFlag(CloudBackupDomain.CustomWidgets))
            {
                await EnsureRestoredCustomWidgetsRegisteredInLayoutAsync(
                    stagedDataDirectory,
                    cancellationToken);
            }

            TryDeleteFile(PendingRestoreMarkerPath);
            TryDeleteDirectory(stagingRoot);
            App.Log($"[DataBackup] Applied scoped restore from '{marker.ArchivePath}' (domains: {scope}).");
            return new DeskBoxRestoreApplyResult(true, true, null, DeskBoxRestoreApplyKind.Scoped);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (_restoreCancelRequested)
        {
            // A mid-apply cancel arrives as a flag, not a token, so the OCE the
            // domain boundary throws lands here instead of the rethrow above.
            // The retry handler below would count it as a failed attempt and keep
            // the marker, so the next launch would happily apply what the user
            // just cancelled. Drop the payload like the full path does.
            TryDeleteFile(PendingRestoreMarkerPath);
            TryDeleteDirectory(stagingRoot);
            App.Log("[DataBackup] Discarded the scoped restore the user cancelled.");
            return new DeskBoxRestoreApplyResult(
                true,
                false,
                null,
                DeskBoxRestoreApplyKind.Scoped);
        }
        catch (Exception ex)
        {
            // The marker and staging stay in place → next boot retries;
            // the pre-restore zip is the manual recovery net. Retries are
            // bounded: a deterministically failing archive would otherwise
            // block every scheduled upload forever.
            int attempts = marker.ApplyAttemptCount + 1;
            if (attempts >= MaxScopedRestoreApplyAttempts)
            {
                App.Log(
                    $"[DataBackup] Scoped restore abandoned after {attempts} attempts: {ex.Message}");
                TryDeleteFile(PendingRestoreMarkerPath);
                TryDeleteDirectory(stagingRoot);
                return new DeskBoxRestoreApplyResult(
                    true,
                    false,
                    $"Restore failed on {attempts} launches and was abandoned: {ex.Message}",
                    DeskBoxRestoreApplyKind.Scoped);
            }

            App.Log(
                $"[DataBackup] Scoped restore failed (will retry on next launch, " +
                $"attempt {attempts}/{MaxScopedRestoreApplyAttempts}): {ex}");
            try
            {
                // The counter must persist even when the apply token is
                // already cancelled — losing it would restart the budget.
                await WritePendingRestoreMarkerAtomicallyAsync(
                    PendingRestoreMarkerPath,
                    marker with { ApplyAttemptCount = attempts },
                    CancellationToken.None);
            }
            catch (Exception writeEx)
            {
                App.Log($"[DataBackup] Failed to persist restore attempt count: {writeEx.Message}");
            }

            return new DeskBoxRestoreApplyResult(true, false, ex.Message, DeskBoxRestoreApplyKind.Scoped);
        }
    }

    /// <summary>
    /// Records the item-restore mode chosen in the confirm dialog onto the
    /// pending marker — additive merge (default) vs snapshot-faithful
    /// replace. The choice is made after PrepareScopedRestoreAsync wrote
    /// the marker, so it is rewritten atomically; returns false when
    /// nothing is pending.
    /// </summary>
    internal async Task<bool> SetPendingRestoreItemReplaceModeAsync(
        bool replaceItemData,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(PendingRestoreMarkerPath))
            {
                return false;
            }

            PendingRestoreMarker marker = await ReadPendingRestoreMarkerAsync(cancellationToken);
            await WritePendingRestoreMarkerAtomicallyAsync(
                PendingRestoreMarkerPath,
                marker with
                {
                    ReplaceItemData = replaceItemData,
                    ScopedRestoreConfirmed = marker.Domains is { Count: > 0 }
                        ? true
                        : marker.ScopedRestoreConfirmed
                },
                cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Persists the user's "restore" answer onto a pending FULL restore
    /// marker. The marker is written before its confirmation dialog opens,
    /// so this call is what authorizes the next launch to apply it; until
    /// then the startup gate discards the marker. Returns false when
    /// nothing is pending or the pending restore is scoped (scoped
    /// restores confirm through their own item-mode call).
    /// </summary>
    internal async Task<bool> ConfirmPendingFullRestoreAsync(
        string? expectedArchivePath = null,
        DateTimeOffset? expectedPreparedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(PendingRestoreMarkerPath))
            {
                return false;
            }

            PendingRestoreMarker marker = await ReadPendingRestoreMarkerAsync(cancellationToken);
            if (marker.Domains is { Count: > 0 })
            {
                return false;
            }

            // R20-S3-03: refuse to confirm a transaction the caller did not
            // prepare. The marker is shared state; without this check a second
            // prepare (another snapshot row, a double click) could swap the
            // archive between "the user read the dialog" and "the user clicked
            // restore", and the confirmed restore would replace live data with
            // an archive nobody was warned about.
            if (!string.IsNullOrWhiteSpace(expectedArchivePath) &&
                !string.Equals(
                    Path.GetFullPath(marker.ArchivePath),
                    Path.GetFullPath(expectedArchivePath),
                    StringComparison.OrdinalIgnoreCase))
            {
                App.Log(
                    $"[DataBackup] Refusing to confirm a restore prepared for '{marker.ArchivePath}' " +
                    $"when the caller expected '{expectedArchivePath}'.");
                return false;
            }

            if (expectedPreparedAtUtc is { } expectedPreparedAt &&
                marker.PreparedAtUtc != expectedPreparedAt)
            {
                App.Log(
                    $"[DataBackup] Refusing to confirm a restore prepared at {marker.PreparedAtUtc:O} " +
                    $"when the caller expected {expectedPreparedAt:O}.");
                return false;
            }

            await WritePendingRestoreMarkerAtomicallyAsync(
                PendingRestoreMarkerPath,
                marker with { FullRestoreConfirmed = true },
                cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Snapshot-faithful replace for Custom Widgets. Definitions are published
    /// as complete generations; stable stores remain in the portable root
    /// shape and attachments are intentionally preserved.
    /// </summary>
    private async Task ApplyCustomWidgetsReplaceAsync(
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        string stagedWidgetsDirectory = Path.Combine(
            stagedDataDirectory,
            CustomWidgetDataStore.SubdirectoryName);
        string liveWidgetsDirectory = Path.Combine(
            DataDirectory,
            CustomWidgetDataStore.SubdirectoryName);
        var stagedIds = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(stagedWidgetsDirectory))
        {
            foreach (string directory in Directory.EnumerateDirectories(stagedWidgetsDirectory))
            {
                string widgetId = Path.GetFileName(directory);
                if (!widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) &&
                    !widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
                {
                    stagedIds.Add(widgetId);
                }
            }
        }

        var liveIds = new HashSet<string>(stagedIds, StringComparer.Ordinal);
        if (Directory.Exists(liveWidgetsDirectory))
        {
            foreach (string directory in Directory.EnumerateDirectories(liveWidgetsDirectory))
            {
                string widgetId = Path.GetFileName(directory);
                if (!widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) &&
                    !widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
                {
                    liveIds.Add(widgetId);
                }
            }
        }

        var trustStore = new CustomWidgetTrustStore(DataDirectory);
        foreach (string widgetId in liveIds.OrderBy(id => id, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string stagedWidgetDirectory = Path.Combine(stagedWidgetsDirectory, widgetId);
            string liveWidgetDirectory = Path.Combine(liveWidgetsDirectory, widgetId);
            var liveStore = new CustomWidgetDataStore(widgetId, DataDirectory, createDirectory: true);
            CustomWidgetDefinitionSnapshot? previous =
                await liveStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);

            CustomWidgetDefinitionSnapshot? published = null;
            string stagedManifestPath = Path.Combine(
                stagedWidgetDirectory,
                CustomWidgetDataStore.ManifestFileName);
            if (File.Exists(stagedManifestPath))
            {
                string manifest = await File.ReadAllTextAsync(stagedManifestPath, cancellationToken);
                string? logic = await ReadCustomWidgetSurfaceFileAsync(
                    Path.Combine(stagedWidgetDirectory, CustomWidgetDataStore.LogicJsFileName),
                    cancellationToken);
                CustomWidgetLocaleCatalog locales = CustomWidgetLocaleCatalog.LoadFromDirectory(
                    Path.Combine(stagedWidgetDirectory, CustomWidgetDataStore.LocalesDirectoryName));
                published = await liveStore.PublishDefinitionBundleAsync(
                    manifest,
                    logic,
                    locales,
                    origin: this).ConfigureAwait(false);
            }
            else
            {
                await liveStore.ClearDefinitionAsync(origin: this).ConfigureAwait(false);
            }

            if (published is not null || previous is not null)
            {
                RecordRestoredCustomWidgetSurface(
                    trustStore,
                    widgetId,
                    published?.ManifestJson,
                    published?.LogicJs,
                    previous?.ManifestJson,
                    previous?.LogicJs);
            }
            await ReplaceCustomWidgetStableFilesAsync(
                stagedWidgetDirectory,
                liveWidgetDirectory,
                cancellationToken);
        }
    }

    private static async Task ReplaceCustomWidgetStableFilesAsync(
        string stagedWidgetDirectory,
        string liveWidgetDirectory,
        CancellationToken cancellationToken)
    {
        string[] stableFileNames =
        [
            "store.json",
            CustomWidgetStudioSessionStore.BriefFileName,
            CustomWidgetStudioSessionStore.RevisionsFileName
        ];
        foreach (string fileName in stableFileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string stagedPath = Path.Combine(stagedWidgetDirectory, fileName);
            string livePath = Path.Combine(liveWidgetDirectory, fileName);
            if (!File.Exists(stagedPath))
            {
                TryDeleteFile(livePath);
                continue;
            }

            Directory.CreateDirectory(liveWidgetDirectory);
            string temporaryPath = livePath + ".restore.tmp";
            File.Copy(stagedPath, temporaryPath, overwrite: true);
            File.Move(temporaryPath, livePath, overwrite: true);
        }
    }

    private async Task MergeStagedTodoStoresAsync(
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        string stagedWidgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
        if (!Directory.Exists(stagedWidgetsDirectory))
        {
            return;
        }

        string liveWidgetsDirectory = Path.Combine(DataDirectory, "widgets");
        foreach (string stagedTodoPath in Directory.EnumerateFiles(
                     stagedWidgetsDirectory, "todo.json", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string widgetId = Path.GetFileName(Path.GetDirectoryName(stagedTodoPath)!);
            var stagedStore = new TodoWidgetStore(stagedWidgetsDirectory, widgetId);
            var liveStore = new TodoWidgetStore(liveWidgetsDirectory, widgetId);
            TodoWidgetData stagedData = await stagedStore.LoadAsync();
            TodoWidgetData liveData = await liveStore.LoadAsync();
            liveData.Items ??= [];
            bool liveHasDraft = HasQuickAddDraftContent(liveData.QuickAddDraft);
            bool stagedHasDraft = HasQuickAddDraftContent(stagedData.QuickAddDraft);
            if (!liveHasDraft && stagedHasDraft)
            {
                liveData.QuickAddDraft = CloneQuickAddDraft(stagedData.QuickAddDraft);
            }
            else if (liveHasDraft && stagedHasDraft &&
                     !QuickAddDraftsEqual(liveData.QuickAddDraft, stagedData.QuickAddDraft))
            {
                App.Log($"[DataBackup] Kept the live Todo quick-add draft while merging staged data for '{widgetId}'.");
            }

            var liveIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < liveData.Items.Count; index++)
            {
                if (liveData.Items[index] is { } existing)
                {
                    liveIndexById.TryAdd(existing.Id, index);
                }
            }

            int added = 0;
            int updated = 0;
            foreach (TodoItem item in stagedData.Items ?? [])
            {
                if (item is null)
                {
                    continue;
                }

                if (item.Id is null)
                {
                    // DEF-106: a staged record without an id would escape the
                    // dictionary lookup below as a bare ArgumentNullException;
                    // surface it through the readable invalid-data channel.
                    throw new InvalidDataException("Todo backup data contains an item without an id.")
                    {
                        Data = { [BackupManifestInvalidDataKey] = true }
                    };
                }

                if (!liveIndexById.TryGetValue(item.Id, out int index))
                {
                    liveIndexById[item.Id] = liveData.Items.Count;
                    liveData.Items.Add(item);
                    added++;
                }
                else if (liveData.Items[index] is { } local &&
                         ShouldRemoteItemWin(
                             item.IsDeleted,
                             item.UpdatedAt,
                             local.IsDeleted,
                             local.UpdatedAt))
                {
                    liveData.Items[index] = item;
                    updated++;
                }
            }

            await liveStore.SaveAsync(liveData);
            App.Log($"[DataBackup] Merged staged todo store '{widgetId}': +{added} item(s), {updated} updated.");
        }
    }

    /// <summary>
    /// Merge-mode apply for the quick-capture domain: staged Items and
    /// RecentItems union into the live store by item id under the same
    /// no-delete rule. CurrentView is device-local UI state and stays.
    /// </summary>
    private async Task MergeStagedQuickCaptureStoreAsync(
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        string stagedStoreDirectory = Path.Combine(stagedDataDirectory, "quick-capture");
        if (!File.Exists(Path.Combine(stagedStoreDirectory, "quick-capture.json")))
        {
            return;
        }

        var stagedStore = new QuickCaptureStore(stagedStoreDirectory);
        var liveStore = new QuickCaptureStore(Path.Combine(DataDirectory, "quick-capture"));
        QuickCaptureStoreData stagedData = await stagedStore.LoadAsync();
        QuickCaptureStoreData liveData = await liveStore.LoadAsync();
        liveData.Items ??= [];
        liveData.RecentItems ??= [];
        (int added, int updated) = (0, 0);
        MergeList(liveData.Items, stagedData.Items);
        MergeList(liveData.RecentItems, stagedData.RecentItems);
        await liveStore.SaveAsync(liveData);

        void MergeList(List<QuickCaptureItem> liveList, List<QuickCaptureItem>? stagedList)
        {
            var liveIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < liveList.Count; index++)
            {
                if (liveList[index] is { } existing)
                {
                    liveIndexById.TryAdd(existing.Id, index);
                }
            }

            foreach (QuickCaptureItem item in stagedList ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is null)
                {
                    continue;
                }

                if (item.Id is null)
                {
                    // DEF-106: same readable-surface rule as the todo merge —
                    // a staged record without an id must not escape as a bare
                    // ArgumentNullException.
                    throw new InvalidDataException("Quick Capture backup data contains an item without an id.")
                    {
                        Data = { [BackupManifestInvalidDataKey] = true }
                    };
                }

                if (!liveIndexById.TryGetValue(item.Id, out int index))
                {
                    liveIndexById[item.Id] = liveList.Count;
                    liveList.Add(item);
                    added++;
                }
                else if (liveList[index] is { } local &&
                         ShouldRemoteItemWin(
                             item.IsDeleted,
                             item.UpdatedAt,
                             local.IsDeleted,
                             local.UpdatedAt))
                {
                    liveList[index] = item;
                    updated++;
                }
            }
        }
        App.Log($"[DataBackup] Merged staged quick-capture store: +{added} item(s), {updated} updated.");
    }

    /// <summary>
    /// Item-level merge conflict rule shared by the todo and quick-capture
    /// merge paths: the staged record wins only when it is strictly newer
    /// AND is not a tombstone covering a live local record — a merge must
    /// never reduce what the local device can see.
    /// </summary>
    private static bool ShouldRemoteItemWin(
        bool remoteIsDeleted,
        DateTimeOffset remoteUpdatedAt,
        bool localIsDeleted,
        DateTimeOffset localUpdatedAt)
    {
        return !(remoteIsDeleted && !localIsDeleted) && remoteUpdatedAt > localUpdatedAt;
    }

    private async Task MergeStagedCustomWidgetsAsync(
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        string stagedWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (!Directory.Exists(stagedWidgetsDirectory))
        {
            return;
        }

        string liveWidgetsDirectory = Path.Combine(DataDirectory, CustomWidgetDataStore.SubdirectoryName);
        var trustStore = new CustomWidgetTrustStore(DataDirectory);
        foreach (string stagedWidgetDir in Directory.EnumerateDirectories(stagedWidgetsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string widgetId = Path.GetFileName(stagedWidgetDir);
            if (widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) ||
                widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string liveWidgetDir = Path.Combine(liveWidgetsDirectory, widgetId);
            string stagedManifestPath = Path.Combine(stagedWidgetDir, "manifest.json");
            string stagedLogicPath = Path.Combine(stagedWidgetDir, "logic.js");
            string? stagedManifestJson = await ReadCustomWidgetSurfaceFileAsync(stagedManifestPath, cancellationToken);
            string? stagedLogic = await ReadCustomWidgetSurfaceFileAsync(stagedLogicPath, cancellationToken);
            var definitionStore = new CustomWidgetDataStore(widgetId, DataDirectory, createDirectory: true);
            CustomWidgetDefinitionSnapshot? liveSnapshot =
                await definitionStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
            string? liveManifestJson = liveSnapshot?.ManifestJson;
            bool stagedManifestWon = stagedManifestJson is not null &&
                (liveManifestJson is null || ShouldRemoteCustomManifestWin(stagedManifestJson, liveManifestJson));
            CustomWidgetDefinitionSnapshot? published = null;
            if (stagedManifestWon)
            {
                CustomWidgetLocaleCatalog stagedLocales = CustomWidgetLocaleCatalog.LoadFromDirectory(
                    Path.Combine(stagedWidgetDir, CustomWidgetDataStore.LocalesDirectoryName));
                published = await definitionStore.PublishDefinitionBundleAsync(
                    stagedManifestJson!,
                    stagedLogic,
                    stagedLocales,
                    origin: this).ConfigureAwait(false);
                RecordRestoredCustomWidgetSurface(
                    trustStore,
                    widgetId,
                    published.ManifestJson,
                    published.LogicJs,
                    liveSnapshot?.ManifestJson,
                    liveSnapshot?.LogicJs);
            }

            string stagedBriefPath = Path.Combine(stagedWidgetDir, CustomWidgetStudioSessionStore.BriefFileName);
            string liveBriefPath = Path.Combine(liveWidgetDir, CustomWidgetStudioSessionStore.BriefFileName);
            if (File.Exists(stagedBriefPath) && (stagedManifestWon || !File.Exists(liveBriefPath)))
            {
                Directory.CreateDirectory(liveWidgetDir);
                CustomWidgetStorageFileOps.CopyFileOverwrite(stagedBriefPath, liveBriefPath);
            }

            string stagedRevisionsPath = Path.Combine(stagedWidgetDir, CustomWidgetStudioSessionStore.RevisionsFileName);
            string liveRevisionsPath = Path.Combine(liveWidgetDir, CustomWidgetStudioSessionStore.RevisionsFileName);
            if (File.Exists(stagedRevisionsPath) && (stagedManifestWon || !File.Exists(liveRevisionsPath)))
            {
                Directory.CreateDirectory(liveWidgetDir);
                CustomWidgetStorageFileOps.CopyFileOverwrite(stagedRevisionsPath, liveRevisionsPath);
            }

            string stagedStorePath = Path.Combine(stagedWidgetDir, "store.json");
            string liveStorePath = Path.Combine(liveWidgetDir, "store.json");
            if (!File.Exists(stagedStorePath))
            {
                continue;
            }

            Directory.CreateDirectory(liveWidgetDir);
            if (!File.Exists(liveStorePath))
            {
                CustomWidgetStorageFileOps.CopyFileOverwrite(stagedStorePath, liveStorePath);
                continue;
            }

            CustomWidgetStorePayload stagedStore = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(stagedStorePath, cancellationToken),
                CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload) ?? new CustomWidgetStorePayload();
            CustomWidgetStorePayload liveStore = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(liveStorePath, cancellationToken),
                CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload) ?? new CustomWidgetStorePayload();

            foreach ((string key, string value) in stagedStore.Settings)
            {
                if (stagedManifestWon || !liveStore.Settings.ContainsKey(key))
                {
                    liveStore.Settings[key] = value;
                }
            }

            foreach ((string key, string value) in stagedStore.State)
            {
                if (stagedManifestWon || !liveStore.State.ContainsKey(key))
                {
                    liveStore.State[key] = value;
                    if (stagedStore.StateJson.TryGetValue(key, out JsonElement stagedEl) &&
                        stagedEl.ValueKind != JsonValueKind.Undefined)
                    {
                        liveStore.StateJson[key] = stagedEl.Clone();
                    }
                }
            }

            int added = 0;
            int updated = 0;
            foreach ((string collectionName, List<CustomWidgetRecord>? stagedRecords) in stagedStore.Collections)
            {
                if (stagedRecords is null)
                {
                    continue;
                }

                if (!liveStore.Collections.TryGetValue(collectionName, out List<CustomWidgetRecord>? liveRecords) ||
                    liveRecords is null)
                {
                    liveRecords = [];
                    liveStore.Collections[collectionName] = liveRecords;
                }

                var liveIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int index = 0; index < liveRecords.Count; index++)
                {
                    if (liveRecords[index] is { } existing && !string.IsNullOrEmpty(existing.Id))
                    {
                        liveIndexById.TryAdd(existing.Id, index);
                    }
                }

                foreach (CustomWidgetRecord record in stagedRecords)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (record is null || string.IsNullOrEmpty(record.Id))
                    {
                        continue;
                    }

                    if (!liveIndexById.TryGetValue(record.Id, out int index))
                    {
                        liveIndexById[record.Id] = liveRecords.Count;
                        liveRecords.Add(record);
                        added++;
                    }
                    else if (liveRecords[index] is { } local &&
                             ShouldRemoteItemWin(
                                 record.IsDeleted,
                                 UtcOffsetFromTicks(record.EffectiveUpdatedAtUtcTicks),
                                 local.IsDeleted,
                                 UtcOffsetFromTicks(local.EffectiveUpdatedAtUtcTicks)))
                    {
                        liveRecords[index] = record;
                        updated++;
                    }
                }
            }

            CustomWidgetStorageFileOps.ReplaceTextFileAtomically(
                liveStorePath,
                JsonSerializer.Serialize(liveStore, CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload));
            App.Log($"[DataBackup] Merged staged custom widget '{widgetId}': +{added} record(s), {updated} updated.");
        }
    }

    private static DateTimeOffset UtcOffsetFromTicks(long ticks)
    {
        long clamped = Math.Clamp(ticks, DateTimeOffset.MinValue.UtcTicks, DateTimeOffset.MaxValue.UtcTicks);
        return new DateTimeOffset(clamped, TimeSpan.Zero);
    }

    private static bool ShouldRemoteCustomManifestWin(string remoteManifestJson, string localManifestJson)
    {
        CustomWidgetParseResult remoteParsed = CustomWidgetManifestParser.Parse(remoteManifestJson);
        CustomWidgetParseResult localParsed = CustomWidgetManifestParser.Parse(localManifestJson);
        if (remoteParsed.Manifest is null)
        {
            return false;
        }

        if (localParsed.Manifest is null)
        {
            return true;
        }

        // Never allow a remote manifest to escalate a locally-sandboxed community widget to trusted origin.
        if (string.Equals(localParsed.Manifest.Origin, CustomWidgetOriginKinds.Community, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(remoteParsed.Manifest.Origin, CustomWidgetOriginKinds.Community, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (localParsed.Manifest.IsCustomized && !remoteParsed.Manifest.IsCustomized)
        {
            return false;
        }

        if (remoteParsed.Manifest.IsCustomized && !localParsed.Manifest.IsCustomized)
        {
            return true;
        }

        bool hasRemoteTime = DateTimeOffset.TryParse(remoteParsed.Manifest.UpdatedAtUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTimeOffset remoteTime);
        bool hasLocalTime = DateTimeOffset.TryParse(localParsed.Manifest.UpdatedAtUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTimeOffset localTime);
        if (hasRemoteTime && hasLocalTime)
        {
            return remoteTime > localTime;
        }

        return hasRemoteTime && !hasLocalTime;
    }

    private async Task EnsureRestoredCustomWidgetsRegisteredInLayoutAsync(
        string stagedDataDirectory,
        CancellationToken cancellationToken)
    {
        string stagedWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (!Directory.Exists(stagedWidgetsDirectory))
        {
            return;
        }

        var restoredIds = new List<string>();
        foreach (string stagedWidgetDir in Directory.EnumerateDirectories(stagedWidgetsDirectory))
        {
            string widgetId = Path.GetFileName(stagedWidgetDir);
            if (widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) ||
                widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var liveStore = new CustomWidgetDataStore(widgetId, DataDirectory, createDirectory: false);
            CustomWidgetDefinitionSnapshot? liveDefinition =
                await liveStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
            if (liveDefinition is not null || File.Exists(liveStore.StorePath))
            {
                restoredIds.Add(widgetId);
            }
        }

        if (restoredIds.Count == 0)
        {
            return;
        }

        string layoutPath = Path.Combine(DataDirectory, "widget-layout.json");
        string settingsPath = Path.Combine(DataDirectory, "settings.json");

        if (File.Exists(layoutPath) || !File.Exists(settingsPath))
        {
            WidgetLayoutDocument doc;
            if (File.Exists(layoutPath))
            {
                ResilientJsonLoadResult<WidgetLayoutDocument> loaded =
                    await ResilientJsonStore.LoadWithResultAsync(
                        layoutPath,
                        static json => WidgetLayoutStore.ParseLayoutDocument(json),
                        static () => new WidgetLayoutDocument { Layout = new WidgetLayoutSettingsSlice() },
                        "CustomWidgetsRestore");
                doc = loaded.Value;
                if (doc.SchemaVersion > WidgetLayoutStore.CurrentSchemaVersion)
                {
                    App.Log($"[DataBackup] Skipped custom widget layout registration: schema {doc.SchemaVersion} is newer.");
                    return;
                }
            }
            else
            {
                doc = new WidgetLayoutDocument { Layout = new WidgetLayoutSettingsSlice() };
            }

            bool changed = await RegisterRestoredCustomWidgetsInSliceAsync(
                doc.Layout, restoredIds).ConfigureAwait(false);
            if (changed)
            {
                await ResilientJsonStore.SaveAsync(
                    layoutPath,
                    JsonSerializer.Serialize(doc, WidgetLayoutJsonContext.Default.WidgetLayoutDocument));
            }

            return;
        }

        string originalSettingsJson = await File.ReadAllTextAsync(settingsPath, cancellationToken);
        if (JsonNode.Parse(originalSettingsJson) is not JsonObject settingsDom)
        {
            return;
        }

        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        if (settingsDom["widgets"] is not JsonArray widgetsArray)
        {
            widgetsArray = [];
            settingsDom["widgets"] = widgetsArray;
        }

        foreach (JsonNode? node in widgetsArray)
        {
            if (node is JsonObject obj &&
                obj["id"] is JsonValue idVal &&
                idVal.TryGetValue(out string? existingId) &&
                !string.IsNullOrEmpty(existingId))
            {
                existingIds.Add(existingId);
            }
        }

        bool settingsChanged = false;
        if (settingsDom["deletedWidgetIds"] is JsonArray deletedArray)
        {
            for (int i = deletedArray.Count - 1; i >= 0; i--)
                if (deletedArray[i] is JsonValue dv && dv.TryGetValue(out string? delId) && restoredIds.Contains(delId, StringComparer.Ordinal))
                { deletedArray.RemoveAt(i); settingsChanged = true; }
        }
        int cascadeIndex = existingIds.Count;
        foreach (string widgetId in restoredIds)
        {
            if (!existingIds.Add(widgetId))
            {
                continue;
            }

            WidgetConfig config = await BuildRestoredCustomWidgetConfigAsync(
                widgetId, cascadeIndex++).ConfigureAwait(false);
            var tempSlice = new WidgetLayoutSettingsSlice { Widgets = [config] };
            JsonNode? configNode = JsonSerializer.SerializeToNode(
                tempSlice,
                WidgetLayoutJsonContext.Default.WidgetLayoutSettingsSlice)?["widgets"]?.AsArray().FirstOrDefault();
            if (configNode is not null)
            {
                widgetsArray.Add(configNode.DeepClone());
                settingsChanged = true;
            }
        }

        if (settingsChanged)
        {
            if (settingsDom["featureWidgetEnabledStates"] is not JsonObject statesObj)
            {
                statesObj = new JsonObject();
                settingsDom["featureWidgetEnabledStates"] = statesObj;
            }

            statesObj[nameof(WidgetKind.Custom)] = true;
            await ResilientJsonStore.SaveAsync(
                settingsPath,
                settingsDom.ToJsonString(s_indentedJsonOptions));
        }
    }

    private async Task<bool> RegisterRestoredCustomWidgetsInSliceAsync(
        WidgetLayoutSettingsSlice layout,
        IReadOnlyList<string> restoredIds)
    {
        layout.Widgets ??= [];
        layout.DeletedWidgetIds ??= [];
        layout.FeatureWidgetEnabledStates ??= new Dictionary<string, bool>(StringComparer.Ordinal);

        var existingIds = new HashSet<string>(
            layout.Widgets.Where(w => w is not null && !string.IsNullOrEmpty(w.Id)).Select(w => w.Id),
            StringComparer.Ordinal);

        bool changed = false;
        int cascadeIndex = existingIds.Count;
        foreach (string widgetId in restoredIds)
        {
            if (layout.DeletedWidgetIds.RemoveAll(id => string.Equals(id, widgetId, StringComparison.Ordinal)) > 0)
            {
                changed = true;
            }

            if (existingIds.Add(widgetId))
            {
                layout.Widgets.Add(await BuildRestoredCustomWidgetConfigAsync(
                    widgetId, cascadeIndex++).ConfigureAwait(false));
                changed = true;
            }
        }

        if (restoredIds.Count > 0 &&
            (!layout.FeatureWidgetEnabledStates.TryGetValue(nameof(WidgetKind.Custom), out bool enabled) || !enabled))
        {
            layout.FeatureWidgetEnabledStates[nameof(WidgetKind.Custom)] = true;
            changed = true;
        }

        return changed;
    }

    private static async Task PrepareRestoredCustomWidgetTrustAsync(
        string stagedDataDirectory,
        string targetDataDirectory,
        bool resetPermissions,
        CancellationToken cancellationToken)
    {
        if (resetPermissions)
        {
            // Even a matching self-reported surface hash in an incoming permission
            // file cannot authorize incoming code. Deletion errors must abort the swap.
            File.Delete(Path.Combine(targetDataDirectory, "widget-permissions.json"));
        }

        string[] stagedWidgetDirectories;
        try
        {
            stagedWidgetDirectories = Directory.GetDirectories(
                Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName));
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        var trustStore = new CustomWidgetTrustStore(targetDataDirectory);
        foreach (string stagedWidgetDirectory in stagedWidgetDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string widgetId = Path.GetFileName(stagedWidgetDirectory);
            var stagedStore = new CustomWidgetDataStore(
                widgetId,
                stagedDataDirectory,
                createDirectory: false);
            CustomWidgetDefinitionSnapshot? stagedSnapshot =
                await stagedStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
            CustomWidgetDefinitionSnapshot? previousSnapshot = null;
            if (!resetPermissions)
            {
                var targetStore = new CustomWidgetDataStore(
                    widgetId,
                    targetDataDirectory,
                    createDirectory: false);
                previousSnapshot = await targetStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
            }
            RecordRestoredCustomWidgetSurface(
                trustStore,
                widgetId,
                stagedSnapshot?.ManifestJson,
                stagedSnapshot?.LogicJs,
                previousSnapshot?.ManifestJson,
                previousSnapshot?.LogicJs);
        }
    }

    private static void RecordRestoredCustomWidgetSurface(
        CustomWidgetTrustStore trustStore, string widgetId,
        string? manifest, string? logic, string? previousManifest, string? previousLogic)
    {
        // Compare the actual payload too: a prior attempt may have persisted the
        // final hash and crashed before replacing both executable files.
        bool executableFilesChanged = !string.Equals(
            CustomWidgetTrustStore.ComputeExecutableSurfaceHash(previousManifest, previousLogic),
            CustomWidgetTrustStore.ComputeExecutableSurfaceHash(manifest, logic),
            StringComparison.Ordinal);
        trustStore.RecordExecutableSurfaceAfterWrite(
            widgetId, manifest, logic, trustedLocalAuthoring: false,
            requirePersistence: true, revokePrivilegedOverrides: executableFilesChanged);
        CustomWidgetTrustStore.Shared.InvalidateCache();
    }

    private static async Task<string?> ReadCustomWidgetSurfaceFileAsync(
        string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private async Task<WidgetConfig> BuildRestoredCustomWidgetConfigAsync(
        string widgetId,
        int cascadeIndex)
    {
        CustomWidgetManifest? manifest = null;
        var widgetStore = new CustomWidgetDataStore(widgetId, DataDirectory, createDirectory: false);
        CustomWidgetDefinitionSnapshot? snapshot =
            await widgetStore.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(snapshot?.ManifestJson))
        {
            try
            {
                manifest = CustomWidgetManifestParser.Parse(snapshot.ManifestJson).Manifest;
            }
            catch
            {
                manifest = null;
            }
        }

        string templateId = !string.IsNullOrWhiteSpace(manifest?.Id) ? manifest!.Id : widgetId;
        string culture = LocalizationService.ResolveAmbientCultureName();
        CustomWidgetLocaleCatalog locales = snapshot?.Locales ?? CustomWidgetLocaleCatalog.Empty;
        bool isBuiltIn = CustomWidgetTemplates.IsKnownBuiltInTemplate(templateId) && !string.Equals(manifest?.Origin, CustomWidgetOriginKinds.Community, StringComparison.OrdinalIgnoreCase);
        if (locales.IsEmpty && isBuiltIn) locales = CustomWidgetTemplates.ResolveEffectiveTemplateBundle(templateId, culture).Locales;
        string? localizedName = (manifest is not null && locales is { IsEmpty: false } ? manifest.WithLocales(locales) : manifest)?.ResolveLocalizedName(culture);
        if ((string.IsNullOrWhiteSpace(localizedName) || localizedName.Contains("${", StringComparison.Ordinal)) && isBuiltIn)
        { localizedName = CustomWidgetTemplates.ResolveOfficialLocalizedName(templateId, culture); }
        bool hasLocalizedTitle = !string.IsNullOrWhiteSpace(localizedName) && !localizedName.Contains("${", StringComparison.Ordinal);
        var config = new WidgetConfig
        {
            Id = widgetId,
            Name = hasLocalizedTitle ? localizedName! : widgetId,
            IsDefaultTitle = isBuiltIn && hasLocalizedTitle,
            WidgetKind = WidgetKind.Custom,
            BoundsCoordinateVersion = WidgetConfig.CurrentBoundsCoordinateVersion,
            X = 120 + ((cascadeIndex % 6) * 28),
            Y = 120 + ((cascadeIndex % 6) * 28),
            Width = manifest?.DefaultSize.Width ?? 360,
            Height = manifest?.DefaultSize.Height ?? 460,
            ViewMode = ViewMode.Icon,
            IsVisible = true,
            IsDisabled = false,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ViewModels.CustomWidgetViewModel.TemplateMetadataKey] = templateId
            }
        };

        if (CustomWidgetTemplates.IsEmojiIcon(manifest?.Icon))
        {
            WidgetTitleIconCustomization.SetEmojiOverride(config, manifest!.Icon.Trim());
        }

        return config;
    }

    private async Task<RestoreArchiveInfo> ExtractAndValidateRestoreArchiveAsync(
        string archivePath,
        string stagingRoot,
        CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            archivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        // A non-zip or truncated archive throws here — that's the common
        // "user picked the wrong file" case, so it gets the same localized
        // "not a valid backup" surface as a missing manifest.
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new InvalidDataException("The selected file is not a readable backup archive.", ex)
            {
                Data = { [BackupManifestInvalidDataKey] = true }
            };
        }

        using (archive)
        {
            RestoreArchiveInfo info = await ExtractAndValidateManifestAsync(archive, stagingRoot, cancellationToken);
            Backup.PortableBackupProcessor.StripMachineBoundSecretsIfUntrustedRestore(
                Path.Combine(stagingRoot, "data"),
                archivePath,
                _recoveryRootPath,
                info.Manifest.Kind,
                PreRestoreBackupDirectory,
                LegacyAutomaticSnapshotDirectory,
                ResolveAutomaticSnapshotTarget(probeWriteAccess: false).Directory);
            return info;
        }
    }

    private async Task<RestoreArchiveInfo> ExtractAndValidateManifestAsync(
        ZipArchive archive,
        string stagingRoot,
        CancellationToken cancellationToken)
    {
        DeskBoxBackupManifest manifest;
        try
        {
            // DEF-104: duplicate manifest entries are crafted-archive
            // territory; SingleOrDefault would escape as a bare
            // InvalidOperationException that the readable-message mapping
            // never sees. Discriminate explicitly so a duplicate surfaces
            // through the same InvalidDataException channel as every other
            // manifest defect.
            List<ZipArchiveEntry> manifestEntries = archive.Entries
                .Where(entry => string.Equals(entry.FullName, "manifest.json", StringComparison.Ordinal))
                .ToList();
            if (manifestEntries.Count > 1)
            {
                throw new InvalidDataException("The backup archive contains more than one manifest entry.")
                {
                    Data = { [BackupManifestInvalidDataKey] = true }
                };
            }

            ZipArchiveEntry? manifestEntry = manifestEntries.Count == 1 ? manifestEntries[0] : null;
            if (manifestEntry is null)
            {
                throw new InvalidDataException("The backup manifest is missing.")
                {
                    Data = { [BackupManifestInvalidDataKey] = true }
                };
            }

            if (manifestEntry.Length > 1024 * 1024)
            {
                throw new InvalidDataException("The backup manifest is too large.")
                {
                    Data = { [BackupManifestInvalidDataKey] = true }
                };
            }

            await using (Stream manifestStream = manifestEntry.Open())
            {
                // The declared Length is only the cheap pre-check — cap the
                // actual inflated bytes so a crafted entry cannot expand
                // unboundedly into the JSON parser.
                var manifestBytes = new MemoryStream();
                await CopyAndHashAsync(
                    manifestStream,
                    manifestBytes,
                    cancellationToken,
                    maxBytes: 1024 * 1024);
                manifestBytes.Position = 0;
                manifest = await JsonSerializer.DeserializeAsync(
                               manifestBytes,
                               BackupJsonContext.Default.BackupManifest,
                               cancellationToken) ??
                           throw new InvalidDataException("The backup manifest is invalid.")
                           {
                               Data = { [BackupManifestInvalidDataKey] = true }
                           };
            }
        }
        catch (Exception ex) when (
            (ex is InvalidDataException or JsonException or NotSupportedException) &&
            !ex.Data.Contains(BackupManifestInvalidDataKey))
        {
            // Malformed manifest JSON, unsupported compression, truncated
            // entries — same user-facing story as a missing manifest.
            throw new InvalidDataException("The backup manifest is unreadable.", ex)
            {
                Data = { [BackupManifestInvalidDataKey] = true }
            };
        }

        if (manifest.SchemaVersion < MinimumSupportedBackupSchemaVersion ||
            manifest.SchemaVersion > CurrentBackupSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported DeskBox backup schema version {manifest.SchemaVersion}.")
            {
                Data = { [BackupSchemaVersionDataKey] = manifest.SchemaVersion }
            };
        }

        // Newer-app backups are NOT rejected: the schema gate above is the
        // real format contract, and a hard version block strands every
        // device that has not updated yet during a staggered rollout. The
        // preparation record carries IsFromNewerAppVersion so both restore
        // dialogs can warn that newer-version-only data may not survive.

        string destinationRoot = EnsureTrailingDirectorySeparator(
            Path.GetFullPath(Path.Combine(stagingRoot, "data")));
        var extractedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extractedFiles = new Dictionary<string, DeskBoxBackupFileManifest>(StringComparer.OrdinalIgnoreCase);
        DeskBoxBackupFileManifest? extractedWidgetStyle = null;
        int fileCount = 0;
        long totalUncompressedBytes = 0;
        // Remaining ACTUAL-byte budget: separate from the declared-length
        // sum because a malformed entry can under-report its true size.
        long totalExtractedBudget = MaxRestoreTotalSizeBytes;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(entry.FullName, "manifest.json", StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.FullName.Contains('\\') ||
                (!entry.FullName.StartsWith("data/", StringComparison.Ordinal) &&
                 !string.Equals(entry.FullName, "data", StringComparison.Ordinal) &&
                 !string.Equals(
                     entry.FullName,
                     CloudBackupDomains.WidgetStyleEntryName,
                     StringComparison.Ordinal)))
            {
                throw new InvalidDataException($"Unexpected backup entry '{entry.FullName}'.");
            }

            string destinationPath = Path.GetFullPath(
                Path.Combine(stagingRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            string dataRootPath = destinationRoot.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            bool isWidgetStyleEntry = string.Equals(
                entry.FullName,
                CloudBackupDomains.WidgetStyleEntryName,
                StringComparison.Ordinal);
            if (!string.Equals(destinationPath, dataRootPath, StringComparison.OrdinalIgnoreCase) &&
                !destinationPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase) &&
                !(isWidgetStyleEntry &&
                  string.Equals(
                      destinationPath,
                      Path.Combine(stagingRoot, CloudBackupDomains.WidgetStyleEntryName),
                      StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException($"Unsafe backup entry '{entry.FullName}'.");
            }

            bool isDirectory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
            if (isDirectory)
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            if (string.Equals(entry.FullName, "data", StringComparison.Ordinal))
            {
                throw new InvalidDataException("The backup data root entry must be a directory.");
            }

            if (isWidgetStyleEntry)
            {
                // The style entry bypasses the per-file manifest but not the
                // safety budget: it is a small JSON document by construction,
                // so a dedicated cap stops a crafted archive from expanding
                // unboundedly before the DOM parse.
                if (entry.Length > MaxWidgetStyleEntryBytes)
                {
                    throw new InvalidDataException("The backup widget-style document is oversized.");
                }
            }
            else
            {
                fileCount++;
                if (fileCount > MaxRestoreFileCount || entry.Length > MaxRestoreFileSizeBytes)
                {
                    throw new InvalidDataException("The backup contains too many files or an oversized file.");
                }
            }

            totalUncompressedBytes = checked(totalUncompressedBytes + entry.Length);
            if (totalUncompressedBytes > MaxRestoreTotalSizeBytes)
            {
                throw new InvalidDataException("The expanded backup is too large.");
            }

            if (!extractedPaths.Add(destinationPath))
            {
                throw new InvalidDataException($"Duplicate backup entry '{entry.FullName}'.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using Stream source = entry.Open();
            await using var destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);
            // The declared entry.Length checks above are only the cheap early
            // reject; the hard caps are enforced on the bytes the deflate
            // stream actually produces, capped at whichever budget runs out
            // first — the per-file limit or the remaining total budget.
            long extractedBudget = isWidgetStyleEntry
                ? MaxWidgetStyleEntryBytes
                : MaxRestoreFileSizeBytes;
            (long extractedLength, string sha256) = await CopyAndHashAsync(
                source,
                destination,
                cancellationToken,
                Math.Min(extractedBudget, totalExtractedBudget));
            totalExtractedBudget -= extractedLength;
            if (isWidgetStyleEntry)
            {
                extractedWidgetStyle = new DeskBoxBackupFileManifest(
                    entry.FullName,
                    extractedLength,
                    sha256);
            }
            else
            {
                string relativePath = entry.FullName["data/".Length..];
                extractedFiles[relativePath] = new DeskBoxBackupFileManifest(
                    relativePath,
                    extractedLength,
                    sha256);
            }
        }

        // A scoped snapshot can legally carry zero data entries (the domain
        // existed in the manifest but held no files when the backup was
        // taken). Materialize the data root unconditionally so the apply
        // stage can tell "this payload is empty" apart from "the staging
        // tree was wiped after the marker survived" — the latter must keep
        // failing loudly instead of emptying the live domain.
        Directory.CreateDirectory(destinationRoot);

        bool isScopedArchive = manifest.Domains is { Count: > 0 };
        if (fileCount == 0 && !isScopedArchive)
        {
            throw new InvalidDataException("The backup contains no DeskBox data files.");
        }

        // Validate whenever the manifest actually declares files: a scoped
        // archive whose manifest lists entries but whose data/ tree yielded
        // nothing is corrupt, and skipping the check there would let the apply
        // stage empty the live domain on the strength of a truncated payload.
        // Only a scoped archive that legitimately declares no files may skip.
        bool hasDeclaredFiles = manifest.Files is { Count: > 0 };
        if (manifest.SchemaVersion >= 2 &&
            (extractedFiles.Count > 0 || hasDeclaredFiles || !isScopedArchive))
        {
            ValidateIntegrityManifest(manifest.Files, extractedFiles);
        }

        // Verify root-level widget-style.json integrity when declared in the manifest.
        if (manifest.WidgetStyleFile is { } expectedStyle)
        {
            if (extractedWidgetStyle is null ||
                expectedStyle.Length != extractedWidgetStyle.Length ||
                !string.Equals(
                    expectedStyle.Sha256,
                    extractedWidgetStyle.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The backup widget-style document failed integrity validation.");
            }
        }

        if (!isScopedArchive)
        {
            ValidateRestoreData(
                Path.Combine(stagingRoot, "data"),
                requireSettings: !string.Equals(
                    manifest.Kind, "pre-restore", StringComparison.Ordinal),
                allowNewerVersionFallback: IsBackupFromNewerApp(manifest.AppVersion));
        }

        return new RestoreArchiveInfo(manifest, fileCount, totalUncompressedBytes);
    }

    private static void ValidateRestoreData(
        string dataDirectory,
        bool requireSettings = true,
        bool allowNewerVersionFallback = false)
    {
        if (!Directory.Exists(dataDirectory) ||
            !Directory.EnumerateFiles(dataDirectory, "*", SearchOption.AllDirectories).Any())
        {
            throw new InvalidDataException("The backup data directory is empty.");
        }

        string settingsPath = Path.Combine(dataDirectory, "settings.json");
        if (requireSettings && !File.Exists(settingsPath))
        {
            throw new InvalidDataException("The backup is missing settings.json.");
        }

        ValidateJsonFileIfPresent<AppSettings>(settingsPath, s_settingsDataJsonContext.AppSettings, allowNewerVersionFallback);
        ValidateJsonFileIfPresent<QuickCaptureStoreData>(Path.Combine(dataDirectory, "quick-capture", "quick-capture.json"), s_quickCaptureDataJsonContext.StoreData, allowNewerVersionFallback);
        ValidateJsonFileIfPresent<DesktopOrganizationHistoryData>(Path.Combine(dataDirectory, "desktop-organization-history.json"), DesktopOrganizationHistoryJsonContext.Default.DesktopOrganizationHistoryData, allowNewerVersionFallback);
        ValidateJsonFileIfPresent<WidgetLayoutDocument>(Path.Combine(dataDirectory, "widget-layout.json"), WidgetLayoutJsonContext.Default.WidgetLayoutDocument, allowNewerVersionFallback);
        ValidateJsonFileIfPresent<ClipboardStoreDocument>(Path.Combine(dataDirectory, "clipboard", "clipboard.json"), ClipboardJsonContext.Default.ClipboardStoreDocument, allowNewerVersionFallback);

        string glanceWidgetsDirectory = Path.Combine(dataDirectory, "glance", "widgets");
        if (Directory.Exists(glanceWidgetsDirectory))
        {
            foreach (string glancePath in Directory.EnumerateFiles(glanceWidgetsDirectory, "*.json", SearchOption.TopDirectoryOnly))
            {
                ValidateJsonFileIfPresent<GlanceWidgetData>(glancePath, GlancePreferencesJsonContext.Default.Preferences, allowNewerVersionFallback);
            }
        }

        string widgetsDirectory = Path.Combine(dataDirectory, "widgets");
        if (Directory.Exists(widgetsDirectory))
        {
            foreach (string todoPath in Directory.EnumerateFiles(widgetsDirectory, "todo.json", SearchOption.AllDirectories))
            {
                ValidateJsonFileIfPresent<TodoWidgetData>(todoPath, s_todoDataJsonContext.StoreData, allowNewerVersionFallback);
            }
        }

        string customWidgetsDirectory = Path.Combine(dataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (Directory.Exists(customWidgetsDirectory))
        {
            ValidateCustomWidgetsDirectory(customWidgetsDirectory, allowNewerVersionFallback);
        }
    }

    private static void ValidateCustomWidgetsDirectory(string widgetsDirectory, bool allowNewerVersionFallback = false)
    {
        foreach (string widgetDir in Directory.EnumerateDirectories(widgetsDirectory))
        {
            string widgetId = Path.GetFileName(widgetDir);
            if (widgetId.Equals("_studio-draft", StringComparison.OrdinalIgnoreCase) ||
                widgetId.StartsWith("__studio_template_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string manifestPath = Path.Combine(widgetDir, "manifest.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidDataException("Backup custom widget manifest.json must be a JSON object.");
                    }
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("Backup data file 'manifest.json' is invalid.", ex);
                }
            }

            string storePath = Path.Combine(widgetDir, "store.json");
            if (File.Exists(storePath))
            {
                ValidateJsonFileIfPresent<CustomWidgetStorePayload>(
                    storePath,
                    CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload,
                    allowNewerVersionFallback);
            }

            string localesDir = Path.Combine(widgetDir, CustomWidgetDataStore.LocalesDirectoryName);
            if (Directory.Exists(localesDir))
            {
                foreach (string localePath in Directory.EnumerateFiles(localesDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(localePath));
                        if (doc.RootElement.ValueKind != JsonValueKind.Object)
                        {
                            throw new InvalidDataException(
                                $"Backup custom widget locale file '{Path.GetFileName(localePath)}' must be a JSON object.");
                        }
                    }
                    catch (JsonException ex)
                    {
                        throw new InvalidDataException(
                            $"Backup data file '{Path.GetFileName(localePath)}' is invalid.",
                            ex);
                    }
                }
            }

            string revisionsPath = Path.Combine(widgetDir, CustomWidgetStudioSessionStore.RevisionsFileName);
            if (File.Exists(revisionsPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(revisionsPath));
                    if (doc.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    {
                        throw new InvalidDataException("Backup custom widget revisions.json must be a JSON object or array.");
                    }
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("Backup data file 'revisions.json' is invalid.", ex);
                }
            }
        }
    }

    private static void ValidateJsonFileIfPresent<T>(
        string path,
        JsonTypeInfo<T> jsonTypeInfo,
        bool allowNewerVersionFallback = false)
    {
        if (!File.Exists(path))
        {
            return;
        }

        string json = File.ReadAllText(path);
        try
        {
            if (JsonSerializer.Deserialize(json, jsonTypeInfo) is null)
            {
                throw new JsonException("The JSON document contains null.");
            }
        }
        catch (JsonException) when (allowNewerVersionFallback ||
            (ResilientJsonStore.TryReadSchemaVersion(json, out int rawVer) && rawVer > GetMaxCurrentSchemaVersion(typeof(T))))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"Backup data file '{Path.GetFileName(path)}' is invalid.");
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Backup data file '{Path.GetFileName(path)}' is invalid.", ex);
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new InvalidDataException($"Backup data file '{Path.GetFileName(path)}' is invalid.", ex);
        }
    }

    private static int GetMaxCurrentSchemaVersion(Type type) =>
        type == typeof(AppSettings) ? SettingsMigrationPipeline.CurrentSchemaVersion :
        type == typeof(QuickCaptureStoreData) ? 4 :
        type == typeof(TodoWidgetData) ? TodoWidgetData.CurrentVersion :
        type == typeof(GlanceWidgetData) ? GlanceWidgetData.CurrentVersion :
        type == typeof(WidgetLayoutDocument) ? WidgetLayoutStore.CurrentSchemaVersion : 1;

    private static bool HasQuickAddDraftContent(TodoWidgetQuickAddDraft? draft) =>
        draft is not null &&
        (!string.IsNullOrEmpty(draft.Text) ||
         draft.IsImportant ||
         draft.DueDate is not null ||
         draft.HasDueTime ||
         draft.UserManuallyOverrodeDue ||
         draft.UserManuallyOverrodeRecurrence ||
         !string.Equals(
             TodoRecurrenceMode.Normalize(draft.RecurrenceMode),
             TodoRecurrenceMode.None,
             StringComparison.Ordinal));

    private static bool QuickAddDraftsEqual(
        TodoWidgetQuickAddDraft? left,
        TodoWidgetQuickAddDraft? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        return left is not null && right is not null &&
               string.Equals(left.Text, right.Text, StringComparison.Ordinal) &&
               left.IsImportant == right.IsImportant &&
               Nullable.Equals(left.DueDate, right.DueDate) &&
               left.HasDueTime == right.HasDueTime &&
               string.Equals(
                   TodoRecurrenceMode.Normalize(left.RecurrenceMode),
                   TodoRecurrenceMode.Normalize(right.RecurrenceMode),
                   StringComparison.Ordinal) &&
               left.UserManuallyOverrodeDue == right.UserManuallyOverrodeDue &&
               left.UserManuallyOverrodeRecurrence == right.UserManuallyOverrodeRecurrence;
    }

    private static TodoWidgetQuickAddDraft CloneQuickAddDraft(TodoWidgetQuickAddDraft? draft) =>
        draft is null
            ? new TodoWidgetQuickAddDraft()
            : new TodoWidgetQuickAddDraft
            {
                Text = draft.Text ?? string.Empty,
                IsImportant = draft.IsImportant,
                DueDate = draft.DueDate,
                HasDueTime = draft.HasDueTime,
                RecurrenceMode = TodoRecurrenceMode.Normalize(draft.RecurrenceMode),
                UserManuallyOverrodeDue = draft.UserManuallyOverrodeDue,
                UserManuallyOverrodeRecurrence = draft.UserManuallyOverrodeRecurrence
            };

    private async Task RebaseManagedAttachmentPathsAsync(
        string stagedDataDirectory,
        string? sourceDataPath,
        IReadOnlyDictionary<string, string>? todoWidgetIdRemaps,
        CancellationToken cancellationToken)
    {
        string quickCapturePath = Path.Combine(
            stagedDataDirectory,
            "quick-capture",
            "quick-capture.json");
        if (File.Exists(quickCapturePath))
        {
            await RebaseQuickCaptureFileAsync(
                quickCapturePath,
                stagedDataDirectory,
                sourceDataPath,
                cancellationToken);
            string backupPath = ResilientJsonStore.GetBackupPath(quickCapturePath);
            if (File.Exists(backupPath))
            {
                try
                {
                    await RebaseQuickCaptureFileAsync(
                        backupPath,
                        stagedDataDirectory,
                        sourceDataPath,
                        cancellationToken);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    App.Log($"[DataBackup] Skipped invalid Quick Capture backup store: {ex.Message}");
                }
            }
        }

        string widgetsDirectory = Path.Combine(stagedDataDirectory, "widgets");
        if (Directory.Exists(widgetsDirectory))
        {
            foreach (string todoPath in Directory.EnumerateFiles(
                         widgetsDirectory,
                         "todo.json",
                         SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RebaseTodoFileAsync(
                    todoPath,
                    stagedDataDirectory,
                    sourceDataPath,
                    todoWidgetIdRemaps,
                    cancellationToken);
                string backupPath = ResilientJsonStore.GetBackupPath(todoPath);
                if (File.Exists(backupPath))
                {
                    try
                    {
                        await RebaseTodoFileAsync(
                            backupPath,
                            stagedDataDirectory,
                            sourceDataPath,
                            todoWidgetIdRemaps,
                            cancellationToken);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException)
                    {
                        App.Log($"[DataBackup] Skipped invalid Todo backup store: {ex.Message}");
                    }
                }
            }
        }

        string customWidgetsDirectory = Path.Combine(stagedDataDirectory, CustomWidgetDataStore.SubdirectoryName);
        if (Directory.Exists(customWidgetsDirectory))
        {
            foreach (string storePath in Directory.EnumerateFiles(
                         customWidgetsDirectory,
                         "store.json",
                         SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RebaseCustomWidgetStoreFileAsync(
                    storePath,
                    stagedDataDirectory,
                    sourceDataPath,
                    cancellationToken);
                string backupPath = ResilientJsonStore.GetBackupPath(storePath);
                if (File.Exists(backupPath))
                {
                    try
                    {
                        await RebaseCustomWidgetStoreFileAsync(
                            backupPath,
                            stagedDataDirectory,
                            sourceDataPath,
                            cancellationToken);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException)
                    {
                        App.Log($"[DataBackup] Skipped invalid CustomWidget backup store: {ex.Message}");
                    }
                }
            }
        }

        string glanceWidgetsDirectory = Path.Combine(stagedDataDirectory, "glance", "widgets");
        if (Directory.Exists(glanceWidgetsDirectory) &&
            TryGetCrossProfileRebaseRoots(sourceDataPath, out string glanceSourceProfile, out string glanceTargetProfile))
        {
            foreach (string glancePath in Directory.EnumerateFiles(
                         glanceWidgetsDirectory,
                         "*.json",
                         SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RebaseGlanceFileAsync(
                    glancePath,
                    glanceSourceProfile,
                    glanceTargetProfile,
                    cancellationToken);
                string backupPath = ResilientJsonStore.GetBackupPath(glancePath);
                if (File.Exists(backupPath))
                {
                    try
                    {
                        await RebaseGlanceFileAsync(
                            backupPath,
                            glanceSourceProfile,
                            glanceTargetProfile,
                            cancellationToken);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException)
                    {
                        App.Log($"[DataBackup] Skipped invalid Glance backup store: {ex.Message}");
                    }
                }
            }
        }

        await Backup.PortableBackupProcessor.RebaseClipboardPathsAsync(stagedDataDirectory, sourceDataPath, DataDirectory, cancellationToken);
    }

    private bool TryGetCrossProfileRebaseRoots(
        string? sourceDataPath,
        out string sourceProfileRoot,
        out string targetProfileRoot)
    {
        sourceProfileRoot = string.Empty;
        targetProfileRoot = string.Empty;
        string? derivedSource = RestoreMachineLocalPathRebase.TryDeriveSourceProfileRoot(sourceDataPath);
        if (string.IsNullOrWhiteSpace(derivedSource))
        {
            return false;
        }

        string? derivedTarget = RestoreMachineLocalPathRebase.TryDeriveSourceProfileRoot(DataDirectory);
        if (string.IsNullOrWhiteSpace(derivedTarget))
        {
            derivedTarget = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(derivedTarget))
        {
            return false;
        }

        try
        {
            sourceProfileRoot = Path.GetFullPath(derivedSource.Trim());
            targetProfileRoot = Path.GetFullPath(derivedTarget.Trim());
        }
        catch
        {
            return false;
        }

        return !string.Equals(sourceProfileRoot, targetProfileRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RebaseGlanceFileAsync(
        string path,
        string sourceProfileRoot,
        string targetProfileRoot,
        CancellationToken cancellationToken)
    {
        string rawGlance = await File.ReadAllTextAsync(path, cancellationToken);
        GlanceWidgetData? data;
        try
        {
            data = JsonSerializer.Deserialize(rawGlance, GlancePreferencesJsonContext.Default.Preferences);
        }
        catch (JsonException) when (ResilientJsonStore.TryReadSchemaVersion(rawGlance, out int v) && v > GlanceWidgetData.CurrentVersion)
        {
            return;
        }

        if (data is null)
        {
            throw new InvalidDataException("Glance backup data is invalid.");
        }
        bool changed = false;
        if (RestoreMachineLocalPathRebase.TryRebaseProfilePath(
                data.LocalFolderPath,
                sourceProfileRoot,
                targetProfileRoot,
                out string rebasedFolderPath))
        {
            data.LocalFolderPath = rebasedFolderPath;
            changed = true;
        }

        if (data.LocalImagePaths is { Count: > 0 })
        {
            for (int i = 0; i < data.LocalImagePaths.Count; i++)
            {
                if (RestoreMachineLocalPathRebase.TryRebaseProfilePath(
                        data.LocalImagePaths[i],
                        sourceProfileRoot,
                        targetProfileRoot,
                        out string rebasedImagePath))
                {
                    data.LocalImagePaths[i] = rebasedImagePath;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            await File.WriteAllTextAsync(
                path,
                JsonSerializer.Serialize(data, GlancePreferencesJsonContext.Default.Preferences),
                cancellationToken);
        }
    }

    private static int CountCustomWidgetAttachmentPaths(CustomWidgetStorePayload data)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (List<CustomWidgetRecord>? records in data.Collections.Values)
        {
            foreach (CustomWidgetRecord record in records ?? [])
            {
                if (record is null || record.IsDeleted)
                {
                    continue;
                }

                foreach (string value in record.Fields.Values)
                {
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }

                    string normalized = value.Trim().Replace('\\', '/');
                    if (normalized.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase) ||
                        normalized.Contains("/attachments/", StringComparison.OrdinalIgnoreCase))
                    {
                        paths.Add(normalized);
                    }
                }
            }
        }

        return paths.Count;
    }

    private async Task RebaseCustomWidgetStoreFileAsync(
        string path,
        string stagedDataDirectory,
        string? sourceDataPath,
        CancellationToken cancellationToken)
    {
        CustomWidgetStorePayload data = JsonSerializer.Deserialize(
                                            await File.ReadAllTextAsync(path, cancellationToken),
                                            CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload) ??
                                        throw new InvalidDataException("Custom widget backup data is invalid.");
        string widgetDir = Path.GetDirectoryName(path)!;
        string widgetId = Path.GetFileName(widgetDir);
        string storeRelative = Path.GetRelativePath(stagedDataDirectory, widgetDir)
            .Replace(Path.DirectorySeparatorChar, '/');
        bool changed = false;

        string? TryConvertToPortableOrRebased(string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return null;
            }

            string normalized = rawValue.Replace('\\', '/');
            if (normalized.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string marker = $"/{CustomWidgetDataStore.SubdirectoryName}/{widgetId}/attachments/";
            int markerIdx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx >= 0)
            {
                string tail = normalized[(markerIdx + marker.Length)..].TrimStart('/');
                if (tail.Length > 0 && !tail.Split('/').Any(seg => seg is "." or ".."))
                {
                    return $"attachments/{tail}";
                }
            }

            string? rebased = TryRebaseManagedPath(
                rawValue,
                sourceDataPath,
                stagedDataDirectory,
                [storeRelative]);
            if (rebased is not null)
            {
                string liveAttachmentsRoot = EnsureTrailingDirectorySeparator(
                    Path.GetFullPath(Path.Combine(DataDirectory, CustomWidgetDataStore.SubdirectoryName, widgetId, "attachments")));
                if (rebased.StartsWith(liveAttachmentsRoot, StringComparison.OrdinalIgnoreCase))
                {
                    string relInsideAttachments = rebased[liveAttachmentsRoot.Length..].Replace('\\', '/').TrimStart('/');
                    if (relInsideAttachments.Length > 0)
                    {
                        return $"attachments/{relInsideAttachments}";
                    }
                }

                return rebased;
            }

            return null;
        }

        foreach (List<CustomWidgetRecord>? records in data.Collections.Values)
        {
            foreach (CustomWidgetRecord record in records ?? [])
            {
                if (record is null)
                {
                    continue;
                }

                foreach (string fieldKey in record.Fields.Keys.ToArray())
                {
                    if (TryConvertToPortableOrRebased(record.Fields[fieldKey]) is string updated)
                    {
                        record.Fields[fieldKey] = updated;
                        changed = true;
                    }
                }
            }
        }

        foreach (string key in data.State.Keys.ToArray())
        {
            if (TryConvertToPortableOrRebased(data.State[key]) is string updated)
            {
                data.State[key] = updated;
                changed = true;
            }
        }

        foreach (string key in data.Settings.Keys.ToArray())
        {
            if (TryConvertToPortableOrRebased(data.Settings[key]) is string updated)
            {
                data.Settings[key] = updated;
                changed = true;
            }
        }

        if (changed)
        {
            await File.WriteAllTextAsync(
                path,
                JsonSerializer.Serialize(data, CustomWidgetStoreJsonContext.Default.CustomWidgetStorePayload),
                cancellationToken);
        }
    }

    private async Task RebaseQuickCaptureFileAsync(
        string path,
        string stagedDataDirectory,
        string? sourceDataPath,
        CancellationToken cancellationToken)
    {
        string rawQc = await File.ReadAllTextAsync(path, cancellationToken);
        QuickCaptureStoreData? data;
        try { data = JsonSerializer.Deserialize(rawQc, s_quickCaptureDataJsonContext.StoreData); }
        catch (JsonException) when (ResilientJsonStore.TryReadSchemaVersion(rawQc, out int v) && v > 4) { return; }
        if (data is null) throw new InvalidDataException("Quick Capture backup data is invalid.");
        bool changed = false;
        foreach (QuickCaptureItem item in (data.Items ?? []).Concat(data.RecentItems ?? []))
        {
            var rebasedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (TodoAttachment attachment in (item.Attachments ?? []).Where(attachment =>
                         attachment is not null && attachment.IsManagedCopy))
            {
                string? rebasedPath = TryRebaseManagedPath(
                    attachment.FilePath,
                    sourceDataPath,
                    stagedDataDirectory,
                    ["quick-capture"]);
                if (rebasedPath is not null && !string.Equals(rebasedPath, attachment.FilePath, StringComparison.Ordinal))
                {
                    rebasedPaths[attachment.FilePath] = rebasedPath;
                    attachment.FilePath = rebasedPath;
                    changed = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(item.ImagePath))
            {
                if (rebasedPaths.TryGetValue(item.ImagePath, out string? rebasedImagePath))
                {
                    item.ImagePath = rebasedImagePath;
                    changed = true;
                }
                else if (TryRebaseManagedPath(item.ImagePath, sourceDataPath, stagedDataDirectory, ["quick-capture"]) is { } nextImg &&
                         !string.Equals(nextImg, item.ImagePath, StringComparison.Ordinal))
                {
                    item.ImagePath = nextImg;
                    changed = true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(data.MirrorFolderPath) &&
            TryGetCrossProfileRebaseRoots(sourceDataPath, out string qcSourceProfile, out string qcTargetProfile) &&
            RestoreMachineLocalPathRebase.TryRebaseProfilePath(
                data.MirrorFolderPath,
                qcSourceProfile,
                qcTargetProfile,
                out string rebasedMirrorPath))
        {
            string? parentDir = Path.GetDirectoryName(
                rebasedMirrorPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            data.MirrorFolderPath = !string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir)
                ? rebasedMirrorPath
                : null;
            changed = true;
        }

        if (changed)
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(data, s_quickCaptureDataJsonContext.StoreData), cancellationToken);
        }
    }

    private async Task RebaseTodoFileAsync(
        string path,
        string stagedDataDirectory,
        string? sourceDataPath,
        IReadOnlyDictionary<string, string>? widgetIdRemaps,
        CancellationToken cancellationToken)
    {
        string rawTodo = await File.ReadAllTextAsync(path, cancellationToken);
        TodoWidgetData? data;
        try { data = JsonSerializer.Deserialize(rawTodo, s_todoDataJsonContext.StoreData); }
        catch (JsonException) when (ResilientJsonStore.TryReadSchemaVersion(rawTodo, out int v) &&
                                    v > TodoWidgetData.CurrentVersion) { return; }
        if (data is null) throw new InvalidDataException("Todo backup data is invalid.");
        string currentWidgetId = Path.GetFileName(Path.GetDirectoryName(path)!);
        var storeRelativePaths = new List<string>
        {
            Path.GetRelativePath(stagedDataDirectory, Path.GetDirectoryName(path)!)
                .Replace(Path.DirectorySeparatorChar, '/')
        };
        if (widgetIdRemaps is { Count: > 0 })
        {
            foreach (KeyValuePair<string, string> remap in widgetIdRemaps)
            {
                if (string.Equals(remap.Value, currentWidgetId, StringComparison.Ordinal) &&
                    !storeRelativePaths.Contains($"widgets/{remap.Key}", StringComparer.Ordinal))
                {
                    storeRelativePaths.Add($"widgets/{remap.Key}");
                }
            }
        }

        bool changed = false;
        foreach (TodoAttachment attachment in (data.Items ?? [])
                     .SelectMany(item => item.Attachments ?? [])
                     .Where(attachment => attachment is not null && attachment.IsManagedCopy))
        {
            if (TryRebaseManagedPath(attachment.FilePath, sourceDataPath, stagedDataDirectory, storeRelativePaths, widgetIdRemaps) is { } nextPath &&
                !string.Equals(nextPath, attachment.FilePath, StringComparison.Ordinal))
            {
                attachment.FilePath = nextPath;
                changed = true;
            }
        }

        if (changed)
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(data, s_todoDataJsonContext.StoreData), cancellationToken);
        }
    }

    private string? TryRebaseManagedPath(
        string? originalPath,
        string? sourceDataPath,
        string stagedDataDirectory,
        IReadOnlyList<string> fallbackStoreRelativePaths,
        IReadOnlyDictionary<string, string>? widgetIdRemaps = null)
    {
        if (string.IsNullOrWhiteSpace(originalPath))
        {
            return null;
        }

        string? relativePath = null;
        if (!string.IsNullOrWhiteSpace(sourceDataPath) &&
            TryGetRelativePathInsideDirectory(originalPath, sourceDataPath, out string sourceRelativePath))
        {
            relativePath = sourceRelativePath;
        }

        foreach (string fallbackStoreRelativePath in fallbackStoreRelativePaths)
        {
            relativePath ??= TryGetStoreRelativePath(originalPath, fallbackStoreRelativePath);
        }
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        // Embedded paths carry the source widget id; after a remap move the
        // payload lives under the target id — rewrite the leading segment.
        if (widgetIdRemaps is { Count: > 0 })
        {
            string normalized = relativePath.Replace('\\', '/');
            const string widgetsPrefix = "widgets/";
            if (normalized.StartsWith(widgetsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                int idEnd = normalized.IndexOf('/', widgetsPrefix.Length);
                if (idEnd > widgetsPrefix.Length &&
                    widgetIdRemaps.TryGetValue(
                        normalized[widgetsPrefix.Length..idEnd],
                        out string? targetId))
                {
                    relativePath = (widgetsPrefix + targetId + normalized[idEnd..])
                        .Replace('/', Path.DirectorySeparatorChar);
                }
            }
        }

        string stagedPath = Path.GetFullPath(Path.Combine(stagedDataDirectory, relativePath));
        if (!IsPathInsideDirectory(stagedPath, stagedDataDirectory) || !File.Exists(stagedPath))
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(DataDirectory, relativePath));
    }

    private static JsonSerializerOptions CreateDataJsonOptions() => new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static string? TryGetStoreRelativePath(string originalPath, string storeRelativePath)
    {
        string normalizedOriginal = originalPath.Replace('\\', '/');
        string normalizedStore = storeRelativePath.Trim('/').Replace('\\', '/');
        int storeIndex = normalizedOriginal.IndexOf(
            $"/{normalizedStore}/",
            StringComparison.OrdinalIgnoreCase);
        if (storeIndex < 0)
        {
            return null;
        }

        return normalizedOriginal[(storeIndex + 1)..].Replace('/', Path.DirectorySeparatorChar);
    }

    private static bool TryGetRelativePathInsideDirectory(
        string path,
        string directory,
        out string relativePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            string fullDirectory = Path.GetFullPath(directory);
            if (IsPathInsideDirectory(fullPath, fullDirectory))
            {
                relativePath = Path.GetRelativePath(fullDirectory, fullPath);
                return true;
            }
        }
        catch
        {
        }

        relativePath = string.Empty;
        return false;
    }

    private async Task<PendingRestoreMarker> ReadPendingRestoreMarkerAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            string json = await File.ReadAllTextAsync(PendingRestoreMarkerPath, cancellationToken);
            return JsonSerializer.Deserialize(
                       json,
                       BackupJsonContext.Default.PendingRestoreMarker) ??
                   throw new InvalidDataException("The pending restore marker is invalid.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The pending restore marker is invalid.", ex);
        }
    }

    /// <summary>
    /// Restores a live data directory that a failed or interrupted full
    /// restore moved into <c>restore-rollback</c> and never moved back. The
    /// rollback copy is the user's only remaining data at that point and
    /// nothing else in the app reads it, so without this the next launch
    /// simply starts with an empty data directory.
    ///
    /// Acts only while the live directory holds no user documents (the
    /// stores create their own empty subdirectories long before this runs),
    /// and parks such a directory instead of deleting it, so it can never
    /// destroy data the app is actually using.
    /// </summary>
    private void TryRecoverStrandedRollback()
    {
        string rollbackRoot = Path.Combine(_rootPath, "restore-rollback");
        if (!Directory.Exists(rollbackRoot))
        {
            return;
        }

        if (HasUserDocuments(DataDirectory))
        {
            return;
        }

        try
        {
            string? candidate = Directory
                .EnumerateDirectories(rollbackRoot)
                .Where(root => Directory.Exists(Path.Combine(root, "data")))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (candidate is null)
            {
                return;
            }

            App.LogVerbose(
                $"[DataBackup] Interrupted-restore rollback found at '{candidate}'; " +
                $"live data has no user documents, recovering.");

            if (Directory.Exists(DataDirectory))
            {
                // The stores created their empty folders already; keep them
                // out of the way instead of deleting anything.
                string parked = string.Create(CultureInfo.InvariantCulture, $"{DataDirectory}-pre-recovery-{DateTime.Now:yyyyMMdd-HHmmss}");
                PersistenceFileMutations.MoveDirectory(DataDirectory, parked);
                App.Log(
                    $"[DataBackup] Moved the app-created empty data directory aside: '{parked}'.");
            }

            Directory.CreateDirectory(_rootPath);
            PersistenceFileMutations.MoveDirectory(Path.Combine(candidate, "data"), DataDirectory);
            TryDeleteDirectory(candidate);
            App.Log(
                $"[DataBackup] Recovered live data left behind by an interrupted restore: " +
                $"'{candidate}' → '{DataDirectory}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(
                $"[DataBackup] Could not recover data left behind by an interrupted restore: {ex.Message}");
        }
    }

    /// <summary>
    /// Interrupted-revert parking directories (`&lt;data&gt;-pre-recovery-*`) are
    /// only ever created for a data directory that held no user documents
    /// (the app-created scaffolding moved aside before a rollback recovery),
    /// and nothing ever reads them again. Prune stale ones so they cannot
    /// accumulate forever; anything that has somehow gained user documents
    /// is kept — deletion requires that the payload is provably worthless.
    /// </summary>
    private void PruneStalePreRecoveryParkedDirectories()
    {
        try
        {
            string? parent = Path.GetDirectoryName(DataDirectory);
            if (parent is null || !Directory.Exists(parent))
            {
                return;
            }

            foreach (string parked in Directory.EnumerateDirectories(
                         parent,
                         Path.GetFileName(DataDirectory) + "-pre-recovery-*"))
            {
                if ((DateTimeOffset.UtcNow - Directory.GetLastWriteTimeUtc(parked)).TotalDays < 7)
                {
                    continue;
                }

                if (HasUserDocuments(parked))
                {
                    App.LogVerbose(
                        $"[DataBackup] Keeping a pre-recovery parked directory that now holds user documents: '{parked}'.");
                    continue;
                }

                TryDeleteDirectory(parked);
                App.Log($"[DataBackup] Pruned a stale empty pre-recovery parked directory: '{parked}'.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log($"[DataBackup] Pre-recovery parked directory pruning failed: {ex.Message}");
        }
    }

    /// <summary>
    /// True when the data directory holds something a restore could destroy:
    /// any file the backup pipeline would carry, i.e. anything
    /// <see cref="ShouldIncludeInBackup"/> does not classify as a disposable or
    /// machine-local artifact. Empty store folders do not count.
    /// </summary>
    /// <remarks>
    /// R18-S1-003: the previous hand-written list (settings.json,
    /// widget-layout.json, widgets/**, quick-capture/attachments/**) missed
    /// quick-capture.json, the desktop-organization history / suppressions /
    /// recovery journals, glance|music|pomodoro|screenshot settings and
    /// search-history.json — a data directory whose only user documents were
    /// those files was reported as empty, parked aside by an interrupted-restore
    /// recovery and pruned seven days later. Backup inclusion is this repo's
    /// single definition of "user data", so reuse it instead of maintaining a
    /// second list that can drift again.
    ///
    /// Enumeration failures answer "yes" (conservative): both callers use a
    /// true result to avoid touching the directory at all.
    /// </remarks>
    private static bool HasUserDocuments(string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory))
        {
            return false;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(
                         dataDirectory,
                         "*",
                         SearchOption.AllDirectories))
            {
                string relative = Path
                    .GetRelativePath(dataDirectory, file)
                    .Replace('\\', '/');
                if (ShouldIncludeInBackup(relative))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.LogVerbose(
                $"[DataBackup] Could not enumerate '{dataDirectory}' while checking for user documents: {ex.Message}");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the pending-restore marker once, for both cancellation paths.
    /// Keeping a single read site matters: the JSON serialization inventory
    /// contract freezes the number of <see cref="JsonSerializer"/> call sites
    /// in this file (R21-S1-02 follow-up).
    /// </summary>
    private PendingRestoreMarker? TryReadPendingRestoreMarker()
    {
        if (!File.Exists(PendingRestoreMarkerPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(PendingRestoreMarkerPath);
            return JsonSerializer.Deserialize(
                json,
                BackupJsonContext.Default.PendingRestoreMarker);
        }
        catch (Exception ex)
        {
            App.Log($"[DataBackup] Failed to read pending restore while cancelling: {ex.Message}");
            return null;
        }
    }

    private void DeletePendingRestoreCore()
    {
        PendingRestoreMarker? marker = TryReadPendingRestoreMarker();
        if (marker is not null &&
            IsPathInsideDirectory(marker.StagingRoot, RestoreStagingDirectory))
        {
            TryDeleteDirectory(marker.StagingRoot);
        }

        TryDeleteFile(PendingRestoreMarkerPath);
        TryDeleteDirectory(RestoreStagingDirectory);
    }

    /// <summary>
    /// Cancels the previously prepared restore without touching the staging
    /// directory the current preparation just extracted into (R21-S1-02):
    /// <see cref="DeletePendingRestoreCore"/> wipes the whole staging root,
    /// which would delete the new payload it is about to be replaced by.
    /// </summary>
    private void DeletePreviousPendingRestore(
        string keepStagingRoot,
        string? previousStagingRoot)
    {
        // R21-V6-04: the replacement marker is already published at this point,
        // so only the old staging tree is removed - deleting the marker file here
        // would throw away the restore this preparation just recorded.
        if (previousStagingRoot is not null &&
            IsPathInsideDirectory(previousStagingRoot, RestoreStagingDirectory))
        {
            TryDeleteDirectory(previousStagingRoot);
        }

        // Sweep orphaned staging directories left by earlier crashes, keeping
        // only the one this preparation owns.
        try
        {
            if (Directory.Exists(RestoreStagingDirectory))
            {
                string keep = Path.GetFullPath(keepStagingRoot);
                foreach (string directory in Directory.EnumerateDirectories(RestoreStagingDirectory))
                {
                    if (!string.Equals(
                        Path.GetFullPath(directory),
                        keep,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteDirectory(directory);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log($"[DataBackup] Failed to sweep staging directories: {ex.Message}");
        }
    }

    private static async Task WritePendingRestoreMarkerAtomicallyAsync(
        string path,
        PendingRestoreMarker marker,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(
                tempPath,
                JsonSerializer.Serialize(
                    marker,
                    BackupJsonContext.Default.PendingRestoreMarker),
                cancellationToken);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private bool HasRecentAutomaticSnapshot(string directory, TimeSpan minInterval)
    {
        if (_cachedLatestAutoSnapshotPathByDir.TryGetValue(directory, out string? cachedPath) &&
            !string.IsNullOrEmpty(cachedPath))
        {
            if (File.Exists(cachedPath))
            {
                DateTime cachedWriteUtc = File.GetLastWriteTimeUtc(cachedPath);
                if (DateTime.UtcNow - cachedWriteUtc < minInterval)
                {
                    return true;
                }
            }
            else
            {
                _cachedLatestAutoSnapshotPathByDir.TryRemove(directory, out _);
            }
        }

        if (!Directory.Exists(directory))
        {
            return false;
        }

        Interlocked.Increment(ref _automaticSnapshotDirectoryScanCount);
        string? newestPath = null;
        DateTime newestWriteUtc = DateTime.MinValue;
        foreach (string candidatePath in Directory.EnumerateFiles(directory, "DeskBox-Auto-*.zip"))
        {
            DateTime candidateWriteUtc = File.GetLastWriteTimeUtc(candidatePath);
            if (newestPath is null || candidateWriteUtc > newestWriteUtc)
            {
                newestPath = candidatePath;
                newestWriteUtc = candidateWriteUtc;
            }
        }

        if (newestPath is null)
        {
            _cachedLatestAutoSnapshotPathByDir.TryRemove(directory, out _);
            return false;
        }

        _cachedLatestAutoSnapshotPathByDir[directory] = newestPath;
        return DateTime.UtcNow - newestWriteUtc < minInterval;
    }

    private bool HasBackupSourceData()
    {
        // "Source data" means data the archive filter would actually keep:
        // a data directory holding only device.id, sync/ protocol state or
        // cache/ produces an empty snapshot whose validation would fail —
        // and that failure would block the restore the net protects.
        return Directory.Exists(DataDirectory) &&
            Directory.EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories)
                .Any(path => ShouldIncludeInBackup(
                    Path.GetRelativePath(DataDirectory, path)
                        .Replace(Path.DirectorySeparatorChar, '/')));
    }

    private async Task CreateArchiveCoreAsync(
        string archivePath,
        string backupKind,
        CancellationToken cancellationToken,
        bool requireSettings = true,
        bool includeClipboard = true)
    {
        string snapshotRoot = Path.Combine(
            BackupSnapshotStagingDirectory,
            Guid.NewGuid().ToString("N"));
        string snapshotDataDirectory = Path.Combine(snapshotRoot, "data");
        try
        {
            await CreateDataSnapshotAsync(
                snapshotDataDirectory, cancellationToken, requireSettings, backupKind, includeClipboard);
            ValidateRestoreData(snapshotDataDirectory, requireSettings);
            await CreateArchiveFromSnapshotAsync(
                archivePath,
                backupKind,
                snapshotDataDirectory,
                cancellationToken);
        }
        finally
        {
            TryDeleteDirectory(snapshotRoot);
            TryDeleteEmptyDirectory(BackupSnapshotStagingDirectory);
        }
    }

    /// <summary>
    /// R01-S1-01: the snapshot directories are visible in Explorer and the
    /// automatic one can be a user-chosen folder, so matching "*.zip" alone
    /// treated a user's own archive as a DeskBox snapshot — and "delete
    /// snapshot" removed it permanently. Only DeskBox-written archive names
    /// qualify for listing and deletion.
    /// </summary>
    internal static bool IsManagedSnapshotFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
        fileName.StartsWith("DeskBox-", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<DeskBoxBackupSnapshotInfo>> GetSnapshotInventoryAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Snapshots are intentionally not migrated when the custom folder
            // changes, so both the configured and the default directories can
            // hold restorable copies at the same time.
            var paths = new[]
                {
                    (Directory: EffectiveAutomaticSnapshotDirectory, Kind: "automatic"),
                    (Directory: AutomaticSnapshotDirectory, Kind: "automatic"),
                    (Directory: LegacyAutomaticSnapshotDirectory, Kind: "automatic"),
                    (Directory: PreRestoreBackupDirectory, Kind: "pre-restore")
                }
                .Where(item => Directory.Exists(item.Directory))
                .DistinctBy(item => item.Directory, StringComparer.OrdinalIgnoreCase)
                .SelectMany(item => Directory.EnumerateFiles(item.Directory, "*.zip")
                    .Where(path => IsManagedSnapshotFileName(Path.GetFileName(path)))
                    .Select(path => (path, item.Kind)))
                .OrderByDescending(item => File.GetLastWriteTimeUtc(item.path))
                .ToList();

            var snapshots = new List<DeskBoxBackupSnapshotInfo>(paths.Count);
            foreach ((string path, string kind) in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileInfo file = new(path);
                SnapshotManifestSummary summary = await ReadSnapshotManifestSummaryAsync(path, cancellationToken);
                snapshots.Add(new DeskBoxBackupSnapshotInfo(
                    path,
                    kind,
                    summary.CreatedAtUtc ?? file.LastWriteTimeUtc,
                    file.Length,
                    summary.IsReadable,
                    summary.AppVersion,
                    summary.SchemaVersion));
            }

            return snapshots;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Finds the newest readable snapshot stored outside the app-data root.
    /// This is used after a reinstall when the local settings file no longer
    /// exists, so DeskBox can point the user to a safe recovery copy.
    /// </summary>
    public async Task<DeskBoxBackupSnapshotInfo?> GetLatestRecoverySnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Directory.Exists(AutomaticSnapshotDirectory))
            {
                return null;
            }

            foreach (string path in Directory
                         .EnumerateFiles(AutomaticSnapshotDirectory, "DeskBox-Auto-*.zip")
                         .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileInfo file = new(path);
                SnapshotManifestSummary summary = await ReadSnapshotManifestSummaryAsync(path, cancellationToken);
                if (!summary.IsReadable)
                {
                    continue;
                }

                return new DeskBoxBackupSnapshotInfo(
                    path,
                    "automatic",
                    summary.CreatedAtUtc ?? file.LastWriteTimeUtc,
                    file.Length,
                    true,
                    summary.AppVersion,
                    summary.SchemaVersion);
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// True when any automatic recovery snapshot predates
    /// <paramref name="notAfterUtc"/> — the cheap existence probe the
    /// wipe-recovery detection uses before suppressing the startup snapshot
    /// on a fresh-default launch.
    /// </summary>
    internal async Task<bool> HasRecoverySnapshotNotAfterAsync(
        DateTimeOffset notAfterUtc,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return EnumerateRecoverySnapshotFiles()
                .Any(path => File.GetLastWriteTimeUtc(path) <= notAfterUtc);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Newest automatic recovery snapshot that predates this process and
    /// passes the wipe-recovery content gates (readable manifest and settings,
    /// resolved initial setup, live widgets, a settings schema this build can
    /// own). Newest-first with per-archive peek validation: the archive
    /// created moments after a wipe captures fresh defaults rather than the
    /// lost profile, so file time alone must never pick the candidate.
    /// </summary>
    internal async Task<RecoverySnapshotCandidate?> GetLatestValidRecoverySnapshotAsync(
        DateTimeOffset notAfterUtc,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (string path in EnumerateRecoverySnapshotFiles()
                         .Where(path => File.GetLastWriteTimeUtc(path) <= notAfterUtc)
                         .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                cancellationToken.ThrowIfCancellationRequested();
                RecoverySnapshotPeek peek = await PeekRecoverySnapshotAsync(path, cancellationToken);
                if (RecoverySnapshotCandidatePolicy.Evaluate(peek) !=
                    RecoverySnapshotCandidateVerdict.Valid)
                {
                    continue;
                }

                return new RecoverySnapshotCandidate(
                    path,
                    peek.CreatedAtUtc ?? File.GetLastWriteTimeUtc(path),
                    peek.AppVersion,
                    peek.BackupSchemaVersion,
                    peek.LiveWidgetCount,
                    IsBackupFromNewerApp(peek.AppVersion));
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private IEnumerable<string> EnumerateRecoverySnapshotFiles()
    {
        string[] directories =
        [
            EffectiveAutomaticSnapshotDirectory,
            AutomaticSnapshotDirectory,
            LegacyAutomaticSnapshotDirectory
        ];
        foreach (string directory in directories
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(Directory.Exists))
        {
            foreach (string path in Directory.EnumerateFiles(directory, "DeskBox-Auto-*.zip"))
            {
                yield return path;
            }
        }
    }

    private static async Task<RecoverySnapshotPeek> PeekRecoverySnapshotAsync(
        string snapshotPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var input = new FileStream(
                snapshotPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 81920,
                useAsync: true);
            using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
            return RecoverySnapshotPeekReader.Read(archive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return RecoverySnapshotPeek.Unreadable;
        }
    }

    public async Task<bool> DeleteSnapshotAsync(
        string snapshotPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotPath);
        snapshotPath = Path.GetFullPath(snapshotPath);

        if (!IsManagedSnapshotFileName(Path.GetFileName(snapshotPath)) ||
            (!IsPathInsideDirectory(snapshotPath, EffectiveAutomaticSnapshotDirectory) &&
             !IsPathInsideDirectory(snapshotPath, AutomaticSnapshotDirectory) &&
             !IsPathInsideDirectory(snapshotPath, LegacyAutomaticSnapshotDirectory) &&
             !IsPathInsideDirectory(snapshotPath, PreRestoreBackupDirectory)))
        {
            throw new InvalidOperationException("The selected backup snapshot is not managed by DeskBox.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(snapshotPath))
            {
                return false;
            }

            File.Delete(snapshotPath);
            string? deletedSnapshotDirectory = Path.GetDirectoryName(snapshotPath);
            if (!string.IsNullOrEmpty(deletedSnapshotDirectory))
            {
                _cachedLatestAutoSnapshotPathByDir.TryRemove(deletedSnapshotDirectory, out _);
            }
            App.Log($"[DataBackup] Deleted snapshot '{snapshotPath}'.");
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<SnapshotManifestSummary> ReadSnapshotManifestSummaryAsync(
        string snapshotPath,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var input = new FileStream(
                snapshotPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 81920,
                useAsync: true);
            using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
            // R19-S1-02: a duplicated manifest.json entry used to throw
            // InvalidOperationException out of SingleOrDefault and fail the whole
            // backup inventory page; keep the first entry and record the anomaly.
            List<ZipArchiveEntry> manifestEntries = archive.Entries
                .Where(entry => string.Equals(entry.FullName, "manifest.json", StringComparison.Ordinal))
                .ToList();
            if (manifestEntries.Count > 1)
            {
                App.Log(
                    $"[DataBackup] Archive '{snapshotPath}' contains {manifestEntries.Count} manifest.json entries; using the first.");
            }

            ZipArchiveEntry? manifestEntry = manifestEntries.Count == 0 ? null : manifestEntries[0];
            if (manifestEntry is null || manifestEntry.Length > 1024 * 1024)
            {
                return SnapshotManifestSummary.Unreadable;
            }

            await using Stream manifestStream = manifestEntry.Open();
            // The declared Length is only the cheap pre-check — a malformed
            // entry can inflate past it, so cap the actual bytes read.
            var manifestBytes = new MemoryStream();
            await CopyAndHashAsync(
                manifestStream,
                manifestBytes,
                cancellationToken,
                maxBytes: 1024 * 1024);
            manifestBytes.Position = 0;
            DeskBoxBackupManifest? manifest = await JsonSerializer.DeserializeAsync(
                manifestBytes,
                BackupJsonContext.Default.BackupManifest,
                cancellationToken);
            return manifest is null
                ? SnapshotManifestSummary.Unreadable
                : new SnapshotManifestSummary(
                    true,
                    manifest.CreatedAtUtc,
                    manifest.AppVersion,
                    manifest.SchemaVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return SnapshotManifestSummary.Unreadable;
        }
    }

    private async Task CreateDataSnapshotAsync(
        string snapshotDataDirectory,
        CancellationToken cancellationToken,
        bool requireSettings = true,
        string backupKind = "manual",
        bool includeClipboard = true)
    {
        string settingsPath = Path.Combine(DataDirectory, "settings.json");
        if (requireSettings && !File.Exists(settingsPath))
        {
            throw new InvalidOperationException("DeskBox settings are not available for backup.");
        }

        (string SourcePath, string RelativePath)[] sourceFiles = Directory
            .EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories)
            .Select(path => (
                SourcePath: path,
                RelativePath: Path.GetRelativePath(DataDirectory, path)
                    .Replace(Path.DirectorySeparatorChar, '/')))
            .Where(file => ShouldIncludeInBackup(file.RelativePath, includeClipboard, backupKind))
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Directory.CreateDirectory(snapshotDataDirectory);

        HashSet<string> metadataSet = await WriteSnapshotMetadataFilesAsync(
            snapshotDataDirectory,
            backupKind,
            cancellationToken);
        foreach ((string sourcePath, string relativePath) in sourceFiles)
        {
            if (metadataSet.Contains(relativePath)) continue;
            App.MarkStartupProgress();
            cancellationToken.ThrowIfCancellationRequested();
            string destinationPath = Path.Combine(
                snapshotDataDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await CopyStableSnapshotFileAsync(sourcePath, destinationPath, cancellationToken);
        }

        // Custom Widget definitions are versioned on disk. The portable
        // archive intentionally keeps the legacy root shape, populated from
        // the one active generation rather than copied file-by-file.
        await MaterializeActiveCustomWidgetDefinitionsAsync(
            snapshotDataDirectory,
            cancellationToken);

        if (string.Equals(backupKind, "manual", StringComparison.OrdinalIgnoreCase) && includeClipboard)
        {
            await Backup.PortableBackupProcessor.MaterializePortableClipboardSnapshotAsync(snapshotDataDirectory, cancellationToken);
        }
    }

    private async Task CreateArchiveFromSnapshotAsync(
        string archivePath,
        string backupKind,
        string snapshotDataDirectory,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? manifestDomains = null,
        IReadOnlyDictionary<string, byte[]>? rootEntries = null,
        string? sourceDeviceId = null)
    {
        (string SourcePath, string RelativePath)[] sourceFiles = Directory
            .EnumerateFiles(snapshotDataDirectory, "*", SearchOption.AllDirectories)
            .Select(path => (
                SourcePath: path,
                RelativePath: Path.GetRelativePath(snapshotDataDirectory, path)
                    .Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string tempArchivePath = $"{archivePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var output = new FileStream(
                             tempArchivePath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 81920,
                             useAsync: true))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var fileManifest = new List<DeskBoxBackupFileManifest>(sourceFiles.Length);
                    foreach ((string sourcePath, string relativePath) in sourceFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ZipArchiveEntry entry = archive.CreateEntry($"data/{relativePath}", CompressionLevel.Fastest);
                        await using var source = new FileStream(
                            sourcePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.Read,
                            bufferSize: 81920,
                            useAsync: true);
                        await using Stream destination = entry.Open();
                        (long length, string sha256) = await CopyAndHashAsync(
                            source,
                            destination,
                            cancellationToken);
                        fileManifest.Add(new DeskBoxBackupFileManifest(relativePath, length, sha256));
                    }

                    // Root-level entries (e.g. widget-style.json) live beside
                    // manifest.json — they are backup artifacts, not data
                    // files, and scoped restore reads them from staging root.
                    DeskBoxBackupFileManifest? widgetStyleManifest = null;
                    if (rootEntries is not null)
                    {
                        foreach ((string entryName, byte[] content) in rootEntries)
                        {
                            ZipArchiveEntry rootEntry = archive.CreateEntry(
                                entryName,
                                CompressionLevel.Fastest);
                            await using Stream entryStream = rootEntry.Open();
                            await entryStream.WriteAsync(content, cancellationToken);
                            if (string.Equals(
                                    entryName,
                                    CloudBackupDomains.WidgetStyleEntryName,
                                    StringComparison.Ordinal))
                            {
                                widgetStyleManifest = new DeskBoxBackupFileManifest(
                                    entryName,
                                    content.Length,
                                    Convert.ToHexString(SHA256.HashData(content)));
                            }
                        }
                    }

                    int archiveSchemaVersion = manifestDomains is not null &&
                        manifestDomains.Contains(
                            CloudBackupDomains.ToManifestName(CloudBackupDomain.CustomWidgets),
                            StringComparer.OrdinalIgnoreCase)
                        ? ScopedCustomWidgetsBackupSchemaVersion
                        : BackupSchemaVersion;
                    var manifest = new DeskBoxBackupManifest(
                        archiveSchemaVersion,
                        backupKind,
                        DateTimeOffset.UtcNow,
                        typeof(DeskBoxDataBackupService).Assembly.GetName().Version?.ToString() ?? "unknown",
                        DataDirectory,
                        fileManifest,
                        manifestDomains,
                        sourceDeviceId,
                        widgetStyleManifest);
                    ZipArchiveEntry manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Fastest);
                    await using (Stream manifestStream = manifestEntry.Open())
                    {
                        await JsonSerializer.SerializeAsync(
                            manifestStream,
                            manifest,
                            BackupJsonContext.Default.BackupManifest,
                            cancellationToken);
                    }
                }

                await output.FlushAsync(cancellationToken);
            }

            // The final rename commits the archive. Cancellation is accepted
            // before it; after it succeeds the completed backup is retained.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempArchivePath, archivePath, overwrite: false);
        }
        finally
        {
            TryDeleteFile(tempArchivePath);
        }
    }

    private static async Task CopyStableSnapshotFileAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= MaxSnapshotCopyAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDeleteFile(destinationPath);

            try
            {
                var before = new FileInfo(sourcePath);
                long expectedLength = before.Length;
                DateTime expectedLastWriteUtc = before.LastWriteTimeUtc;

                long copiedLength;
                await using (var source = new FileStream(
                                 sourcePath,
                                 FileMode.Open,
                                 FileAccess.Read,
                                 FileShare.ReadWrite | FileShare.Delete,
                                 bufferSize: 81920,
                                 useAsync: true))
                await using (var destination = new FileStream(
                                 destinationPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 bufferSize: 81920,
                                 useAsync: true))
                {
                    (copiedLength, _) = await CopyAndHashAsync(source, destination, cancellationToken);
                    await destination.FlushAsync(cancellationToken);
                }

                var after = new FileInfo(sourcePath);
                if (after.Exists &&
                    copiedLength == expectedLength &&
                    after.Length == expectedLength &&
                    after.LastWriteTimeUtc == expectedLastWriteUtc)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == MaxSnapshotCopyAttempts)
                {
                    break;
                }
            }

            if (attempt < MaxSnapshotCopyAttempts)
            {
                await Task.Yield();
            }
        }

        TryDeleteFile(destinationPath);
        throw new IOException($"DeskBox data file changed while creating a backup snapshot: '{sourcePath}'.");
    }

    private void PruneAutomaticSnapshots(
        string directory,
        int retentionCount,
        string? pinnedPath = null)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        int kept = 0;
        foreach (string candidatePath in Directory
                     .EnumerateFiles(directory, "DeskBox-Auto-*.zip")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (pinnedPath is not null &&
                string.Equals(candidatePath, pinnedPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (++kept > Math.Max(1, retentionCount))
            {
                TryDeleteFile(candidatePath);
            }
        }
    }

    /// <summary>
    /// Creates the pre-restore safety net once per pending-restore
    /// transaction. A scoped restore retries on every launch until it
    /// converges; creating a fresh archive per attempt would stack
    /// post-restore states and eventually prune the FIRST snapshot — the
    /// only one that actually holds pre-restore data. The pinned path is
    /// written into the marker BEFORE the archive is created so a crash
    /// can never leave an unbounded accumulation, and the pin exempts the
    /// archive from pruning while the marker lives.
    /// </summary>
    private async Task<PendingRestoreMarker> EnsurePreRestoreSafetyBackupAsync(
        PendingRestoreMarker marker,
        CancellationToken cancellationToken)
    {
        if (marker.SafetyBackupPath is { } pinned && File.Exists(pinned))
        {
            return marker;
        }

        if (!HasBackupSourceData())
        {
            return marker;
        }

        Directory.CreateDirectory(PreRestoreBackupDirectory);
        string preRestorePath = GetAvailableArchivePath(
            PreRestoreBackupDirectory,
            string.Create(CultureInfo.InvariantCulture, $"DeskBox-PreRestore-{DateTime.Now:yyyyMMdd-HHmmss}.zip"));
        await WritePendingRestoreMarkerAtomicallyAsync(
            PendingRestoreMarkerPath,
            marker with { SafetyBackupPath = preRestorePath },
            cancellationToken);
        await CreateArchiveCoreAsync(
            preRestorePath, "pre-restore", cancellationToken,
            requireSettings: false);
        PrunePreRestoreBackups(preRestorePath);
        App.Log($"[DataBackup] Created pre-restore backup '{preRestorePath}'.");
        // The pinned path must flow back to the caller's marker instance:
        // the retry-attempt rewrite below does `marker with {...}` and would
        // otherwise clobber the pin from the disk copy, stacking one safety
        // archive per failed launch.
        return marker with { SafetyBackupPath = preRestorePath };
    }

    private void PrunePreRestoreBackups(string? pinnedPath = null)
    {
        int kept = 0;
        foreach (string candidatePath in Directory
                     .EnumerateFiles(PreRestoreBackupDirectory, "DeskBox-PreRestore-*.zip")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (pinnedPath is not null &&
                string.Equals(candidatePath, pinnedPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (++kept > MaxPreRestoreBackupCount)
            {
                TryDeleteFile(candidatePath);
            }
        }
    }

    private static string GetAvailableArchivePath(string directory, string fileName)
    {
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int suffix = 2; ; suffix++)
        {
            candidate = Path.Combine(directory, $"{stem}-{suffix}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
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
        catch
        {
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
        catch
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static bool IsPathInsideDirectory(string path, string directory)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            string directoryPrefix = EnsureTrailingDirectorySeparator(Path.GetFullPath(directory));
            return fullPath.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// ResilientJsonStore sidecars only ever sit next to a DeskBox *.json
    /// store: "&lt;store&gt;.json.bak" and
    /// "&lt;store&gt;.json.corrupt-&lt;timestamp&gt;-&lt;guid&gt;". Scoped to
    /// that exact namespace so user files under attachments/ (which keep
    /// their original names) are never filtered out.
    /// </summary>
    private static bool IsInternalStoreRecoveryArtifact(string relativePath) =>
        relativePath.EndsWith(".json.bak", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains(".future-v", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains(".json.corrupt-", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldIncludeInBackup(
        string relativePath,
        bool includeClipboard = true,
        string backupKind = "automatic")
    {
        bool isManualExport = string.Equals(backupKind, "manual", StringComparison.OrdinalIgnoreCase);
        if (isManualExport &&
            (string.Equals(relativePath, "widget-permissions.key", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(relativePath, "widget-permissions.json", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(relativePath, "widget-secrets.json", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(relativePath, "ai-credentials.json", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(relativePath, "clipboard/hmac-key.bin", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!includeClipboard && relativePath.StartsWith("clipboard/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (CloudBackupDomains.IsCustomWidgetDefinitionPath(relativePath) ||
            CloudBackupDomains.IsCustomWidgetInternalPath(relativePath))
        {
            return false;
        }
        // Settings/layout transaction files are recovery internals. They can
        // disappear while an archive is being assembled and must never be
        // restored as user data; recovery should replay only the live pair.
        if (string.Equals(relativePath, ".settings-layout-transaction.json", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith(".settings-layout-transactions/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // Exclude disposable caches, derived thumbnails/exports, device.id, and device-local sync cursors.
        if (relativePath.StartsWith("quick-capture/thumbnails/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("quick-capture/exports/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("clipboard/thumbnails/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("clipboard/exports/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("cache/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("sync/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("custom-widgets/_studio-draft/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("custom-widgets/__studio_template_", StringComparison.OrdinalIgnoreCase) ||
            (relativePath.StartsWith("custom-widgets/", StringComparison.OrdinalIgnoreCase) &&
             (relativePath.EndsWith("/studio-chat.json", StringComparison.OrdinalIgnoreCase) ||
              relativePath.EndsWith("/studio-draft.json", StringComparison.OrdinalIgnoreCase))) ||
            string.Equals(relativePath, "weather-cache.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relativePath, "device.id", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Managed attachments are user data with their ORIGINAL filenames —
        // no extension or sidecar heuristic may ever drop them (a user file
        // literally named "config.json.bak" or "file.tmp" must still be
        // backed up, or restore leaves dangling attachment metadata).
        if (IsAttachmentPath(relativePath))
        {
            return true;
        }

        // Exclude .tmp files, ResilientJsonStore sidecars, style-restore journals, and session offer markers.
        if (relativePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            relativePath.Contains(".style-restore.", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(relativePath, RecoveryOfferStore.MarkerFileName, StringComparison.OrdinalIgnoreCase) ||
            IsInternalStoreRecoveryArtifact(relativePath))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Managed attachment directories hold user files under their original
    /// names — "attachments/" as a path segment anywhere under the data
    /// root marks user content (widgets/&lt;id&gt;/attachments/,
    /// quick-capture/attachments/, ...), which must never be filtered by
    /// extension or store-sidecar heuristics.
    /// </summary>
    private static bool IsAttachmentPath(string relativePath)
    {
        string normalized = relativePath.Replace('\\', '/');
        return normalized.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/attachments/", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(long Length, string Sha256)> CopyAndHashAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken,
        long maxBytes = long.MaxValue)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long totalBytes = 0;
        long bytesSinceProgressMark = 0;
        const long progressMarkIntervalBytes = 32L * 1024 * 1024;
        while (true)
        {
            int bytesRead = await source.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            // Enforce the byte budget on what the stream ACTUALLY yields —
            // the zip central directory's declared Length is attacker-
            // controlled and cannot be trusted to bound inflation.
            if (totalBytes + bytesRead > maxBytes)
            {
                throw new InvalidDataException(
                    "The backup contains too many files or an oversized file.");
            }

            hash.AppendData(buffer, 0, bytesRead);
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            totalBytes = checked(totalBytes + bytesRead);
            // A single multi-gigabyte file can outlast the startup watchdog's
            // stall window on slow storage; mark progress per chunk so the
            // copy itself proves the process is alive.
            bytesSinceProgressMark += bytesRead;
            if (bytesSinceProgressMark >= progressMarkIntervalBytes)
            {
                bytesSinceProgressMark = 0;
                App.MarkStartupProgress();
            }
        }

        return (totalBytes, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static void ValidateIntegrityManifest(
        IReadOnlyList<DeskBoxBackupFileManifest>? expectedFiles,
        IReadOnlyDictionary<string, DeskBoxBackupFileManifest> extractedFiles)
    {
        if (expectedFiles is null || expectedFiles.Count == 0)
        {
            throw new InvalidDataException("The backup integrity manifest is missing or empty.");
        }

        var expectedByPath = new Dictionary<string, DeskBoxBackupFileManifest>(StringComparer.OrdinalIgnoreCase);
        foreach (DeskBoxBackupFileManifest expected in expectedFiles)
        {
            if (expected is null ||
                string.IsNullOrWhiteSpace(expected.Path) ||
                expected.Path.Contains('\\') ||
                expected.Path.StartsWith("/", StringComparison.Ordinal) ||
                expected.Path.Split('/').Any(segment => segment is "" or "." or "..") ||
                !expectedByPath.TryAdd(expected.Path, expected))
            {
                throw new InvalidDataException("The backup integrity manifest contains an invalid path.");
            }

            if (expected.Length < 0 ||
                string.IsNullOrWhiteSpace(expected.Sha256) ||
                expected.Sha256.Length != 64 ||
                !expected.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(
                    $"The backup integrity entry for '{expected.Path}' is invalid.");
            }
        }

        if (expectedByPath.Count != extractedFiles.Count)
        {
            throw new InvalidDataException("The backup file list does not match its integrity manifest.");
        }

        foreach ((string path, DeskBoxBackupFileManifest actual) in extractedFiles)
        {
            if (!expectedByPath.TryGetValue(path, out DeskBoxBackupFileManifest? expected) ||
                expected.Length != actual.Length ||
                !string.Equals(expected.Sha256, actual.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Backup integrity validation failed for '{path}'.");
            }
        }
    }

    private static bool IsBackupFromNewerApp(string? backupVersion)
    {
        string? currentVersion = typeof(DeskBoxDataBackupService).Assembly.GetName().Version?.ToString();
        return TryParseVersion(backupVersion, out Version? backup) &&
               TryParseVersion(currentVersion, out Version? current) &&
               backup > current;
    }

    private static bool TryParseVersion(string? value, out Version? version)
    {
        string normalized = (value ?? string.Empty).Split(['-', '+'], 2)[0];
        return Version.TryParse(normalized, out version);
    }

    private static string EnsureTrailingDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) ||
               path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    private sealed record DeskBoxBackupManifest(
        int SchemaVersion,
        string Kind,
        DateTimeOffset CreatedAtUtc,
        string AppVersion,
        string? SourceDataPath = null,
        IReadOnlyList<DeskBoxBackupFileManifest>? Files = null,
        // Cloud-backup domain names (CloudBackupDomains.ToManifestName).
        // Absent on classic full backups; a non-empty list means the archive
        // holds ONLY those domains and must go through the scoped restore —
        // a whole-directory swap would wipe everything else. Null stays
        // unwritten so classic manifests keep their canonical key set.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<string>? Domains = null,
        // Scoped cloud backups only: the full device id that produced the
        // archive (the file name only carries the 8-char suffix). Surfaced
        // in the restore confirmation; never used to gate restores — a
        // wiped device regenerates its id and still owns its backups.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? SourceDeviceId = null,
        // Integrity entry for the root-level widget-style.json — it lives
        // outside data/ so it cannot ride in Files. Optional: archives
        // written before this field existed simply skip the check.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        DeskBoxBackupFileManifest? WidgetStyleFile = null);

    private sealed record DeskBoxBackupFileManifest(
        string Path,
        long Length,
        string Sha256);

    private sealed record RestoreArchiveInfo(
        DeskBoxBackupManifest Manifest,
        int FileCount,
        long TotalUncompressedBytes);

    private sealed record PendingRestoreMarker(
        string StagingRoot,
        string ArchivePath,
        DateTimeOffset PreparedAtUtc,
        DateTimeOffset BackupCreatedAtUtc,
        string AppVersion,
        // Non-empty → scoped cloud restore: replace only the listed domains'
        // files instead of swapping the whole data directory. Null stays
        // unwritten so classic markers keep their canonical key set.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<string>? Domains = null,
        // A "pre-restore" safety archive legitimately lacks settings.json —
        // it captured whatever survived on a device that lost it. Refusing
        // to restore it would strand the very data it exists to protect.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool AllowMissingSettings = false,
        // The safety archive belongs to this pending-restore transaction,
        // not to a single apply attempt: retries reuse the FIRST snapshot
        // (the only one holding pre-restore data) and pruning must never
        // age it out while the marker lives.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? SafetyBackupPath = null,
        // Scoped restores only: the item-restore mode the user picked in
        // the confirm dialog. True = snapshot-faithful domain replace;
        // false/absent = additive merge (nothing local is deleted). The
        // Existing markers without a confirmation field keep their original
        // additive-merge fallback for compatibility.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool ReplaceItemData = false,
        // Bounded retries: a deterministically failing scoped restore
        // (e.g. an archive from a future schema) must not retry on every
        // boot forever — the pending marker also blocks scheduled uploads.
        // Rewritten atomically on each failed apply.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        int ApplyAttemptCount = 0,
        // New scoped markers are explicitly unconfirmed until the user
        // chooses an item mode. Null means a pre-existing marker or full
        // restore and retains its historical apply behavior.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        bool? ScopedRestoreConfirmed = null,
        // Full restores are likewise unconfirmed until the user answers the
        // restore dialog: the marker is written before that dialog opens, so
        // a crash, hidden window, or exit in between must never let the next
        // launch swap the whole data directory. Markers from versions
        // without this field deserialize as false and are discarded — the
        // safe direction, since the user simply re-runs the restore.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        bool FullRestoreConfirmed = false,
        // Full restores only: the source machine's data directory recorded
        // by the backup manifest. The apply swap moves only files, so after
        // it lands this is the sole trace of where the archived settings'
        // machine-local paths (managed storage root, custom snapshot
        // folder) originally lived — the post-restore recovery step derives
        // the source user profile from it. Null on scoped markers and on
        // markers written before this field existed; those launches simply
        // skip the rebase.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? SourceDataPath = null);

    [JsonSourceGenerationOptions(
        GenerationMode = JsonSourceGenerationMode.Metadata,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true)]
    [JsonSerializable(
        typeof(DeskBoxBackupManifest),
        TypeInfoPropertyName = "BackupManifest")]
    [JsonSerializable(
        typeof(DeskBoxBackupFileManifest),
        TypeInfoPropertyName = "BackupFileManifest")]
    [JsonSerializable(
        typeof(PendingRestoreMarker),
        TypeInfoPropertyName = "PendingRestoreMarker")]
    private sealed partial class BackupJsonContext : JsonSerializerContext
    {
    }
}

public sealed record DeskBoxBackupSnapshotInfo(
    string Path,
    string Kind,
    DateTimeOffset CreatedAtUtc,
    long SizeBytes,
    bool IsReadable,
    string? AppVersion,
    int SchemaVersion);

/// <summary>
/// Effective automatic-snapshot folder state for the settings UI. A configured
/// directory that is not active means snapshots currently fall back to the
/// default recovery directory.
/// </summary>
public sealed record AutomaticBackupDirectoryStatus(
    string? ConfiguredDirectory,
    string EffectiveDirectory,
    bool IsCustomDirectoryActive);

internal sealed record SnapshotManifestSummary(
    bool IsReadable,
    DateTimeOffset? CreatedAtUtc,
    string? AppVersion,
    int SchemaVersion)
{
    public static SnapshotManifestSummary Unreadable { get; } = new(false, null, null, 0);
}

public sealed record DeskBoxRestorePreparation(
    DateTimeOffset BackupCreatedAtUtc,
    string AppVersion,
    int FileCount,
    long TotalUncompressedBytes,
    int BackupSchemaVersion,
    bool HasIntegrityManifest,
    // Non-empty on scoped cloud restores — the domains that will be applied.
    IReadOnlyList<string>? Domains = null,
    // Scoped cloud restores only: full device id recorded in the archive
    // manifest (informational — never a restore gate).
    string? SourceDeviceId = null,
    // Scoped restores only: staged todo stores whose source widget id does
    // not exist on this device were remapped onto live todo widgets so the
    // restored data stays visible.
    IReadOnlyList<DeskBoxTodoWidgetRemap>? TodoWidgetRemaps = null,
    // Source widget ids that could not be remapped (no free todo widget on
    // this device). Their files are still restored under the source id —
    // preserved on disk even though no widget currently reads them.
    IReadOnlyList<string>? UnmappedTodoWidgetIds = null,
    // Scoped cloud restores only: live-item count per applied item domain
    // (todo-data, quick-capture-data), so the confirm dialog can say "this
    // domain holds 0 items" instead of letting an empty domain silently
    // wipe local data. WidgetStyle is a settings projection, not item
    // data, and never appears here.
    IReadOnlyList<DeskBoxDomainItemCount>? DomainItemCounts = null,
    // Scoped restores only: attachment/image references inside the staged
    // item data. Attachment FILES never ship in a cloud backup, so the
    // confirm dialog warns that these references dangle after a
    // cross-device restore.
    int AttachmentReferenceCount = 0,
    // True when the archive was written by a newer DeskBox build. Restore
    // is allowed — the schema version is the real compatibility gate — but
    // the confirm dialog warns that newer-version-only fields may not
    // survive being saved again by this older build.
    bool IsFromNewerAppVersion = false,
    // R20-S3-03: identity of the pending-restore transaction this preparation
    // created. The caller must hand both values back to
    // ConfirmPendingFullRestoreAsync so a confirmation can never authorize a
    // marker that another prepare rewrote in the meantime.
    string? ArchivePath = null,
    DateTimeOffset? PreparedAtUtc = null);

/// <summary>One todo-store directory remapped from source to target widget id.</summary>
public sealed record DeskBoxTodoWidgetRemap(string SourceWidgetId, string TargetWidgetId);

/// <summary>
/// Planned staging mutations for a scoped todo restore: directory remaps,
/// item-level merges (source store folded into a target when the snapshot
/// has more lists than this device has free widgets), source ids that could
/// not land on any live widget, and staged dirs the archive's own style
/// document does not list as live on the source device (orphan debris).
/// </summary>
internal sealed record TodoRestorePlan(
    IReadOnlyList<DeskBoxTodoWidgetRemap> Remaps,
    IReadOnlyList<DeskBoxTodoWidgetRemap> Merges,
    IReadOnlyList<string> Unmapped,
    IReadOnlyList<string> JunkSourceIds)
{
    internal static TodoRestorePlan Empty { get; } = new(
        Array.Empty<DeskBoxTodoWidgetRemap>(),
        Array.Empty<DeskBoxTodoWidgetRemap>(),
        Array.Empty<string>(),
        Array.Empty<string>());
}

/// <summary>
/// Live-item count for one applied item domain in a scoped restore —
/// <paramref name="Domain"/> is the manifest name
/// (<see cref="CloudBackupDomains.ToManifestName"/>), <paramref name="Items"/>
/// the non-deleted entries the domain will actually restore.
/// </summary>
public sealed record DeskBoxDomainItemCount(string Domain, int Items);

internal enum DeskBoxRestoreApplyKind
{
    None = 0,
    Full,
    Scoped,
}

internal sealed record DeskBoxRestoreApplyResult(
    bool HadPendingRestore,
    bool Succeeded,
    string? ErrorMessage,
    DeskBoxRestoreApplyKind Kind = DeskBoxRestoreApplyKind.None,
    string? SourceDataPath = null)
{
    public static DeskBoxRestoreApplyResult NoPendingRestore { get; } = new(false, true, null);
}
