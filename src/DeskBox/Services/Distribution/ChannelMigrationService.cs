using System.Globalization;
using System.Text;
using System.Text.Json;
using DeskBox.Models;
using DeskBox.Platform;

namespace DeskBox.Services.Distribution;

internal enum ChannelMigrationOutcomeKind
{
    None = 0,
    MigratedFromLegacyStoreLocalCache = 1,
    MigratedFromDirectToStoreInitial = 2,
    MigratedFromDirectToStoreNewer = 3,
    ImportedFromStoreToDirect = 4,
    DeclinedByUser = 5,
    SkippedNewerSchema = 6,
}

internal sealed record ChannelMigrationOutcome(
    ChannelMigrationOutcomeKind Kind,
    bool OtherChannelInstalled = false,
    string? BackupDirectory = null,
    bool NotifiedPreUi = false)
{
    internal static ChannelMigrationOutcome None { get; } = new(ChannelMigrationOutcomeKind.None);
}

/// <summary>
/// Orchestrates primary-instance-only, bidirectional, non-destructive data
/// migration between the Direct installer edition (<c>%LOCALAPPDATA%\DeskBox</c>)
/// and the Microsoft Store edition (<c>%USERPROFILE%\DeskBox\.appdata</c>).
/// Runs strictly AFTER primary single-instance lock acquisition so a secondary
/// launch never freezes a stale snapshot or writes migration sentinels while
/// the other edition is still running.
/// </summary>
internal static class ChannelMigrationService
{
    internal const string DirectSyncWatermarkFileName = ".direct-sync-watermark.v1";
    internal const string DirectImportInProgressMarkerFileName = ".direct-import-in-progress.v1";
    internal const string StoreImportDeclinedMarkerFileName = ".store-import-declined.v1";
    private const string StoreImportDeferredMarkerValue = "v1:deferred\n";
    private const string StoreImportAcceptedMarkerValue = "v2:accepted\n";
    private const string DirectImportAcceptedMarkerValuePrefix = "v3:accepted:";
    private static readonly TimeSpan NewerSourceSkewTolerance = TimeSpan.FromSeconds(60);

    internal static bool EnsureStoreProfileReady(DeskBoxDataPathService dataPaths, Action<string>? log = null)
    {
        if (dataPaths.IsDevelopmentRoot)
        {
            return true;
        }

        string dataDirectory = Path.Combine(dataPaths.RootPath, "data");
        if (!dataPaths.IsMicrosoftStoreRoot)
        {
            string durableStoreDataDirectory = Path.Combine(dataPaths.StoreDurableRoot, "data");
            if (!StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                    dataPaths.StoreDurableRoot,
                    dataPaths.StoreDurableRecoveryDirectory,
                    out bool requiresStoreMigrationResume))
            {
                log?.Invoke("[ChannelMigration] Profile import recovery is incomplete; startup is blocked.");
                return false;
            }

            if (File.Exists(Path.Combine(dataPaths.StoreDurableRoot, DirectImportInProgressMarkerFileName)))
            {
                log?.Invoke("[ChannelMigration] A Direct-to-Store import is pending completion; startup is blocked.");
                return false;
            }

            string deferredMarker = Path.Combine(dataPaths.RootPath, StoreImportDeferredMarkerFileName);
            if (File.Exists(deferredMarker) &&
                (!StoreUserAssetMigrationFileOps.TryReadTextFile(deferredMarker, out string deferredMarkerValue) ||
                 string.Equals(deferredMarkerValue, StoreImportAcceptedMarkerValue, StringComparison.Ordinal)))
            {
                log?.Invoke("[ChannelMigration] An accepted Store import is incomplete; startup is blocked.");
                return false;
            }

            if (!FinalizeCommittedDirectoryCopyIfPresent(durableStoreDataDirectory) ||
                !FinalizeCommittedDirectoryCopyIfPresent(dataPaths.StoreDurableRecoveryDirectory) ||
                !FinalizeCommittedDirectoryCopyIfPresent(dataDirectory) ||
                !StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                    dataPaths.StoreDurableRoot,
                    dataPaths.StoreDurableRecoveryDirectory,
                    out requiresStoreMigrationResume) ||
                requiresStoreMigrationResume ||
                StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(dataDirectory) ||
                StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(durableStoreDataDirectory) ||
                StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(dataPaths.StoreDurableRecoveryDirectory))
            {
                log?.Invoke("[ChannelMigration] Profile import recovery is incomplete; startup is blocked.");
                return false;
            }

            return true;
        }

        if (!dataPaths.EnsureStoreDurableRootInitialized())
        {
            log?.Invoke("[ChannelMigration] Store durable profile recovery or migration is incomplete; startup is blocked.");
            return false;
        }

        string recoveryDirectory = dataPaths.StoreDurableRecoveryDirectory;
        if (!StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                dataPaths.StoreDurableRoot,
                recoveryDirectory,
                out bool requiresMigrationResume))
        {
            log?.Invoke("[ChannelMigration] Store profile has an incomplete migration transaction; startup is blocked.");
            return false;
        }

        if (File.Exists(Path.Combine(dataPaths.StoreDurableRoot, DirectImportInProgressMarkerFileName)))
        {
            log?.Invoke("[ChannelMigration] A Direct-to-Store import is pending completion; startup is blocked.");
            return false;
        }

        string storeDataDirectory = Path.Combine(dataPaths.StoreDurableRoot, "data");
        if (!FinalizeCommittedDirectoryCopyIfPresent(storeDataDirectory) ||
            !FinalizeCommittedDirectoryCopyIfPresent(recoveryDirectory) ||
            !StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                dataPaths.StoreDurableRoot,
                recoveryDirectory,
                out requiresMigrationResume) ||
            requiresMigrationResume)
        {
            log?.Invoke("[ChannelMigration] Store profile has an incomplete migration transaction; startup is blocked.");
            return false;
        }
        if (StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(dataDirectory) ||
            StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(recoveryDirectory))
        {
            log?.Invoke("[ChannelMigration] Store durable profile still has an unfinished directory transaction; startup is blocked.");
            return false;
        }

        return true;
    }

    private static bool FinalizeCommittedDirectoryCopyIfPresent(string targetDirectory)
    {
        if (!StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(targetDirectory))
        {
            return true;
        }

        return StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(
                   targetDirectory,
                   out StoreUserAssetMigrationFileOps.CommittedDirectoryCopyTransaction? transaction) &&
               transaction is not null &&
               StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(transaction);
    }

    private static bool PathsEqual(string firstPath, string secondPath)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(firstPath),
                Path.GetFullPath(secondPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static ChannelMigrationOutcome RunStartupChannelMigration(
        DeskBoxDataPathService dataPaths,
        AppDistributionChannel currentChannel,
        bool isInteractiveLaunch,
        string? cultureName = null,
        Func<string, string, bool>? confirmPrompt = null,
        Func<bool>? otherChannelInstalledProbe = null,
        Func<string, string?>? physicalPathResolver = null,
        Action<string>? log = null,
        Action<string, string>? infoNotice = null,
        int maxSupportedSchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion)
    {
        if (dataPaths.IsDevelopmentRoot)
        {
            return ChannelMigrationOutcome.None;
        }

        string storeDurableRoot = currentChannel == AppDistributionChannel.MicrosoftStore
            ? dataPaths.RootPath
            : ChannelCoexistenceService.GetStoreDurableDataRoot(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string primarySettingsPath = currentChannel == AppDistributionChannel.MicrosoftStore
            ? Path.Combine(dataPaths.RootPath, "data", "settings.json")
            : Path.Combine(storeDurableRoot, "data", "settings.json");
        string fallbackSettingsPath = currentChannel == AppDistributionChannel.MicrosoftStore
            ? Path.Combine(dataPaths.LegacyLocalAppDataRoot, "data", "settings.json")
            : Path.Combine(dataPaths.RootPath, "data", "settings.json");

        string? lazyEffectiveCulture = string.IsNullOrWhiteSpace(cultureName) ? null : cultureName;
        string ResolveEffectiveCulture() =>
            lazyEffectiveCulture ??= ResolveMigrationCulture(null, primarySettingsPath, fallbackSettingsPath);
        Func<string, string, bool> prompt = confirmPrompt ??
            ((title, message) => SingleInstanceAndActivationInterop.ShowPreUiConfirmation(
                title,
                message,
                yesNo: true,
                isRtl: CustomWidgetLocaleCatalog.IsRightToLeftCulture(ResolveEffectiveCulture())));
        Action<string, string> notice = infoNotice ??
            ((title, message) => SingleInstanceAndActivationInterop.ShowPreUiConfirmation(
                title,
                message,
                yesNo: false,
                isRtl: CustomWidgetLocaleCatalog.IsRightToLeftCulture(ResolveEffectiveCulture())));
        Func<string, string?> resolveFinalPath = physicalPathResolver ?? TryResolvePhysicalPath;

        return currentChannel == AppDistributionChannel.MicrosoftStore
            ? RunStoreStartupMigration(
                dataPaths.LegacyLocalAppDataRoot,
                dataPaths.RootPath,
                dataPaths.LegacyRecoveryRoot,
                dataPaths.RecoveryDirectory,
                isInteractiveLaunch,
                lazyEffectiveCulture,
                prompt,
                otherChannelInstalledProbe ?? (() => ChannelCoexistenceService.DetectOtherChannelInstalled(isCurrentMicrosoftStore: true).OtherChannelInstalled),
                resolveFinalPath,
                log,
                notice,
                maxSupportedSchemaVersion)
            : RunDirectStartupImportFromStore(
                dataPaths.RootPath,
                storeDurableRoot,
                isInteractiveLaunch,
                lazyEffectiveCulture,
                prompt,
                otherChannelInstalledProbe ?? (() => ChannelCoexistenceService.DetectOtherChannelInstalled(isCurrentMicrosoftStore: false).OtherChannelInstalled),
                log,
                notice,
                maxSupportedSchemaVersion);
    }

    internal static ChannelMigrationOutcome RunStoreStartupMigration(
        string directOrLegacyRoot,
        string storeDurableRoot,
        string legacyRecoveryRoot,
        string storeRecoveryRoot,
        bool isInteractiveLaunch,
        string? cultureName,
        Func<string, string, bool> confirmPrompt,
        Func<bool> otherChannelInstalledProbe,
        Func<string, string?> resolveFinalPath,
        Action<string>? log = null,
        Action<string, string>? infoNotice = null,
        int maxSupportedSchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion)
    {
        string legacyDataDir = Path.Combine(directOrLegacyRoot, "data");
        string storeDataDir = Path.Combine(storeDurableRoot, "data");
        string legacySettingsPath = Path.Combine(legacyDataDir, "settings.json");
        string storeSettingsPath = Path.Combine(storeDataDir, "settings.json");
        string inProgressMarker = Path.Combine(storeDurableRoot, StoreUserAssetMigrationFileOps.MigrationInProgressMarkerFileName);
        string directImportInProgressMarker = Path.Combine(storeDurableRoot, DirectImportInProgressMarkerFileName);

        if (!StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                storeDurableRoot,
                storeRecoveryRoot,
                out bool requiresStoreMigrationResume))
        {
            log?.Invoke("[ChannelMigration] Store transaction recovery failed; profile migration is blocked.");
            return ChannelMigrationOutcome.None;
        }

        bool hasPendingDirectImport = File.Exists(directImportInProgressMarker);
        string directImportMarkerValue = string.Empty;
        if (hasPendingDirectImport &&
            (!StoreUserAssetMigrationFileOps.TryReadTextFile(
                 directImportInProgressMarker,
                 out directImportMarkerValue) ||
             !IsAcceptedDirectImportMarkerValue(directImportMarkerValue)))
        {
            log?.Invoke("[ChannelMigration] Direct import marker is invalid; preserving both profiles.");
            return ChannelMigrationOutcome.None;
        }

        if (hasPendingDirectImport &&
            StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(storeDataDir))
        {
            if (!StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(
                    storeDataDir,
                    out StoreUserAssetMigrationFileOps.CommittedDirectoryCopyTransaction? pendingImport) ||
                pendingImport is null ||
                !PathsEqual(pendingImport.SourceDirectory, legacyDataDir))
            {
                log?.Invoke("[ChannelMigration] Pending Direct-to-Store journal conflicts with the source profile; preserving both profiles.");
                return ChannelMigrationOutcome.None;
            }

            if (TryParseDirectImportSourceStamp(
                    directImportMarkerValue,
                    out DateTime pendingSourceStamp))
            {
                if (!WriteDirectWatermarkUtc(storeDurableRoot, pendingSourceStamp))
                {
                    log?.Invoke("[ChannelMigration] Published Direct import could not update its source watermark; retaining recovery state.");
                    return ChannelMigrationOutcome.None;
                }
            }
            else if (string.Equals(
                         directImportMarkerValue,
                         StoreImportAcceptedMarkerValue,
                         StringComparison.Ordinal))
            {
                log?.Invoke("[ChannelMigration] Resuming a legacy accepted Direct import without a saved source timestamp; no watermark will be written.");
            }
            else
            {
                log?.Invoke("[ChannelMigration] Published Direct import has no recoverable source watermark; retaining recovery state.");
                return ChannelMigrationOutcome.None;
            }

            StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(directImportInProgressMarker);
            if (File.Exists(directImportInProgressMarker) ||
                !StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(pendingImport))
            {
                log?.Invoke("[ChannelMigration] Published Direct import still needs finalization; retaining its journal.");
                return ChannelMigrationOutcome.None;
            }

            log?.Invoke("[ChannelMigration] Resumed a published Direct-to-Store import from its verified journal.");
            return new ChannelMigrationOutcome(ChannelMigrationOutcomeKind.MigratedFromDirectToStoreNewer);
        }

        if (!File.Exists(directImportInProgressMarker) &&
            !File.Exists(inProgressMarker) &&
            StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(storeDataDir))
        {
            if (!StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(
                    storeDataDir,
                    out StoreUserAssetMigrationFileOps.CommittedDirectoryCopyTransaction? completedImport) ||
                completedImport is null ||
                !PathsEqual(completedImport.SourceDirectory, legacyDataDir) ||
                !StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(completedImport))
            {
                log?.Invoke("[ChannelMigration] A published Store import has unresolved recovery state; startup is blocked.");
                return ChannelMigrationOutcome.None;
            }

            log?.Invoke(ReadDirectWatermarkUtc(storeDurableRoot) is null
                ? "[ChannelMigration] Finalized a published Direct-to-Store import without a watermark; future sync checks will use profile timestamps."
                : "[ChannelMigration] Finalized a previously published Direct-to-Store import.");
            return new ChannelMigrationOutcome(ChannelMigrationOutcomeKind.MigratedFromDirectToStoreNewer);
        }

        bool legacySettingsExists = File.Exists(legacySettingsPath);
        bool storeSettingsExists = File.Exists(storeSettingsPath);
        // Probe settings.json itself (not legacyDataDir): under Win10 MSIX bindflt
        // merge semantics, an empty LocalCache\Local\DeskBox\data directory resolves
        // to LocalCache even when settings.json falls through to Direct's real
        // %LOCALAPPDATA%\DeskBox\data\settings.json.
        bool sourceIsLegacyLocalCache = legacySettingsExists && IsLegacyStoreLocalCachePath(legacySettingsPath, resolveFinalPath);

        if (!storeSettingsExists || File.Exists(inProgressMarker) || requiresStoreMigrationResume)
        {
            if (legacySettingsExists &&
                !sourceIsLegacyLocalCache &&
                TryReadSettingsSchemaVersion(legacySettingsPath) is int initialDirectSchema &&
                initialDirectSchema > maxSupportedSchemaVersion)
            {
                log?.Invoke(
                    $"[ChannelMigration] Skipped Direct-to-Store initial migration: source schemaVersion={initialDirectSchema} " +
                    $"exceeds supported ceiling {maxSupportedSchemaVersion}.");
                bool notified = false;
                if (isInteractiveLaunch && infoNotice is not null)
                {
                    string noticeCulture = ResolveMigrationCulture(cultureName, storeSettingsPath, legacySettingsPath);
                    NotifyNewerSchemaSkipped(noticeCulture, AppDistributionChannel.Direct, infoNotice);
                    notified = true;
                }

                return new ChannelMigrationOutcome(
                    ChannelMigrationOutcomeKind.SkippedNewerSchema,
                    OtherChannelInstalled: otherChannelInstalledProbe(),
                    NotifiedPreUi: notified);
            }

            DateTime? directStamp = !sourceIsLegacyLocalCache && legacySettingsExists
                ? TryGetProfileLastWriteUtc(legacyDataDir)
                : null;
            bool assetsReady = StoreUserAssetMigrationFileOps.EnsureStoreDurableRootInitialized(
                directOrLegacyRoot,
                storeDurableRoot,
                legacyRecoveryRoot,
                storeRecoveryRoot);
            if (!assetsReady)
            {
                log?.Invoke("[ChannelMigration] Initial Store migration is incomplete; preserving the in-progress marker for retry.");
                return ChannelMigrationOutcome.None;
            }

            if (!legacySettingsExists || !File.Exists(storeSettingsPath))
            {
                return ChannelMigrationOutcome.None;
            }

            if (directStamp is not null &&
                !sourceIsLegacyLocalCache &&
                !WriteDirectWatermarkUtc(storeDurableRoot, directStamp.Value))
            {
                log?.Invoke("[ChannelMigration] Store profile is published but its Direct sync watermark could not be saved.");
                return ChannelMigrationOutcome.None;
            }

            if (sourceIsLegacyLocalCache)
            {
                log?.Invoke("[ChannelMigration] Migrated legacy Store LocalCache profile into durable .appdata root.");
                return new ChannelMigrationOutcome(ChannelMigrationOutcomeKind.MigratedFromLegacyStoreLocalCache);
            }

            bool directStillInstalled = otherChannelInstalledProbe();
            log?.Invoke($"[ChannelMigration] Migrated Direct profile into Store .appdata root (directInstalled={directStillInstalled}).");
            return new ChannelMigrationOutcome(
                ChannelMigrationOutcomeKind.MigratedFromDirectToStoreInitial,
                OtherChannelInstalled: directStillInstalled);
        }

        // Durable Store profile already exists: check if an unvirtualized Direct
        // profile was modified more recently than both the Store profile and our
        // last import/dismiss watermark.
        if (!legacySettingsExists || sourceIsLegacyLocalCache)
        {
            if (sourceIsLegacyLocalCache)
            {
                StoreUserAssetMigrationFileOps.TryRetireMigratedLegacyLocalCacheDataDirectory(
                    legacyDataDir,
                    storeSettingsPath);
            }

            return ChannelMigrationOutcome.None;
        }

        if (StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(storeDataDir))
        {
            log?.Invoke("[ChannelMigration] Store profile has an unfinished import transaction; deferring profile reads until recovery.");
            return ChannelMigrationOutcome.None;
        }

        DateTime? latestDirectUtc = TryGetProfileLastWriteUtc(legacyDataDir);
        DateTime? latestStoreUtc = TryGetProfileLastWriteUtc(storeDataDir);
        if (latestDirectUtc is null || (!hasPendingDirectImport && latestStoreUtc is null))
        {
            return ChannelMigrationOutcome.None;
        }

        DateTime? watermarkUtc = ReadDirectWatermarkUtc(storeDurableRoot);
        DateTime baselineUtc = watermarkUtc is not null &&
                               (latestStoreUtc is null || watermarkUtc.Value > latestStoreUtc.Value)
            ? watermarkUtc.Value
            : latestStoreUtc ?? DateTime.MinValue;

        if (!hasPendingDirectImport && latestDirectUtc.Value <= baselineUtc + NewerSourceSkewTolerance)
        {
            return ChannelMigrationOutcome.None;
        }

        if (TryReadSettingsSchemaVersion(legacySettingsPath) is int newerDirectSchema &&
            newerDirectSchema > maxSupportedSchemaVersion)
        {
            log?.Invoke(
                $"[ChannelMigration] Skipped Direct-to-Store re-import: source schemaVersion={newerDirectSchema} " +
                $"exceeds supported ceiling {maxSupportedSchemaVersion}.");
            return new ChannelMigrationOutcome(
                ChannelMigrationOutcomeKind.SkippedNewerSchema,
                OtherChannelInstalled: otherChannelInstalledProbe(),
                NotifiedPreUi: false);
        }

        if (!isInteractiveLaunch)
        {
            log?.Invoke("[ChannelMigration] Direct profile is newer than Store profile; deferring re-import prompt until interactive launch.");
            return ChannelMigrationOutcome.None;
        }

        string effectiveCulture = ResolveMigrationCulture(cultureName, storeSettingsPath, legacySettingsPath);
        string formattedTime = latestDirectUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string title = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.DirectNewerPrompt.Title");
        string bodyTemplate = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.DirectNewerPrompt.Body");
        string body = string.Format(CultureInfo.CurrentCulture, bodyTemplate, formattedTime);

        if (!hasPendingDirectImport && !confirmPrompt(title, body))
        {
            if (!WriteDirectWatermarkUtc(storeDurableRoot, latestDirectUtc.Value))
            {
                return ChannelMigrationOutcome.None;
            }

            StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(directImportInProgressMarker);
            if (File.Exists(directImportInProgressMarker))
            {
                return ChannelMigrationOutcome.None;
            }
            log?.Invoke("[ChannelMigration] User declined re-importing newer Direct profile into Store.");
            return new ChannelMigrationOutcome(
                ChannelMigrationOutcomeKind.DeclinedByUser,
                OtherChannelInstalled: otherChannelInstalledProbe());
        }

        try
        {
            Directory.CreateDirectory(storeDurableRoot);
            if (!StoreUserAssetMigrationFileOps.TryWriteTextAtomically(
                    directImportInProgressMarker,
                    CreateDirectImportAcceptedMarkerValue(latestDirectUtc.Value)))
            {
                log?.Invoke("[ChannelMigration] Could not record the pending Direct import; leaving the Store profile untouched.");
                return ChannelMigrationOutcome.None;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[ChannelMigration] Could not record the pending Direct import; leaving the Store profile untouched: {ex.Message}");
            return ChannelMigrationOutcome.None;
        }

        string backupDir = Path.Combine(
            storeRecoveryRoot,
            $"pre-channel-migration-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        try
        {
            StoreUserAssetMigrationFileOps.EnsureHiddenDirectory(storeRecoveryRoot);
            bool backupOk = StoreUserAssetMigrationFileOps.CopyDirectoryNonDestructive(
                storeDataDir,
                backupDir,
                overwriteExisting: false);
            if (!backupOk)
            {
                log?.Invoke("[ChannelMigration] Pre-migration Store backup was incomplete; aborting overwrite.");
                return ChannelMigrationOutcome.None;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[ChannelMigration] Pre-migration Store backup failed; aborting overwrite: {ex.Message}");
            return ChannelMigrationOutcome.None;
        }

        bool copiedCleanly = StoreUserAssetMigrationFileOps.CopyDirectoryWithPreparation(
            legacyDataDir,
            storeDataDir,
            overwriteExisting: true,
            prepareStagingDirectory: stagedDataDir =>
            {
                return RemoveStaleSplitStoreFilesWhenSourcePredatesSplit(legacyDataDir, stagedDataDir) &&
                       StoreUserAssetMigrationFileOps.RebaseMigratedJsonStorePaths(legacyDataDir, stagedDataDir, storeDataDir);
            },
            keepJournalUntilFinalized: true);
        if (copiedCleanly && StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(storeDataDir, out var dataTransaction) &&
            dataTransaction is not null)
        {
            if (!WriteDirectWatermarkUtc(storeDurableRoot, latestDirectUtc.Value))
            {
                log?.Invoke("[ChannelMigration] Re-import data is complete but its watermark could not be saved; preserving the pending marker for retry.");
                return ChannelMigrationOutcome.None;
            }

            StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(directImportInProgressMarker);
            if (File.Exists(directImportInProgressMarker))
            {
                log?.Invoke("[ChannelMigration] Re-import data is complete but its pending marker could not be cleared; retaining retry state.");
                return ChannelMigrationOutcome.None;
            }

            if (!StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(dataTransaction))
            {
                log?.Invoke("[ChannelMigration] Re-import data is published but its journal could not be finalized; startup recovery is required.");
                return ChannelMigrationOutcome.None;
            }
        }
        else
        {
            log?.Invoke("[ChannelMigration] Re-import was incomplete; preserving the source profile and leaving the watermark unchanged for retry.");
            return ChannelMigrationOutcome.None;
        }

        log?.Invoke(
            $"[ChannelMigration] Re-imported newer Direct profile into Store (backup='{backupDir}').");
        return new ChannelMigrationOutcome(
            ChannelMigrationOutcomeKind.MigratedFromDirectToStoreNewer,
            OtherChannelInstalled: otherChannelInstalledProbe(),
            BackupDirectory: backupDir);
    }

    internal const string StoreImportDeferredMarkerFileName = ".store-import-deferred.v1";

    internal static ChannelMigrationOutcome RunDirectStartupImportFromStore(
        string directRoot,
        string storeDurableRoot,
        bool isInteractiveLaunch,
        string? cultureName,
        Func<string, string, bool> confirmPrompt,
        Func<bool> otherChannelInstalledProbe,
        Action<string>? log = null,
        Action<string, string>? infoNotice = null,
        int maxSupportedSchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion)
    {
        if (string.IsNullOrWhiteSpace(directRoot) || string.IsNullOrWhiteSpace(storeDurableRoot))
        {
            return ChannelMigrationOutcome.None;
        }

        string directDataDir = Path.Combine(directRoot, "data");
        string storeDataDir = Path.Combine(storeDurableRoot, "data");
        string directSettingsPath = Path.Combine(directDataDir, "settings.json");
        string storeSettingsPath = Path.Combine(storeDataDir, "settings.json");
        string declinedMarker = Path.Combine(directRoot, StoreImportDeclinedMarkerFileName);
        string deferredMarker = Path.Combine(directRoot, StoreImportDeferredMarkerFileName);
        if (!StoreUserAssetMigrationFileOps.TryRecoverStoreMigrationTransactions(
                storeDurableRoot,
                Path.Combine(Path.GetDirectoryName(storeDurableRoot) ?? storeDurableRoot, DeskBoxDataPathService.StoreDurableRecoverySubdirectoryName),
                out bool requiresStoreMigrationResume) || requiresStoreMigrationResume)
        {
            log?.Invoke("[ChannelMigration] Store profile recovery is incomplete; deferring Direct import.");
            return ChannelMigrationOutcome.None;
        }

        if (StoreUserAssetMigrationFileOps.HasDirectoryCopyJournal(directDataDir))
        {
            StoreUserAssetMigrationFileOps.CommittedDirectoryCopyTransaction? pendingImport = null;
            bool committed = StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(
                directDataDir,
                out pendingImport);
            if (!committed && File.Exists(deferredMarker))
            {
                committed = StoreUserAssetMigrationFileOps.TryRecoverDirectoryCopyTransaction(directDataDir) &&
                            StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(
                                directDataDir,
                                out pendingImport);
            }

            if (!committed ||
                pendingImport is null ||
                !PathsEqual(pendingImport.SourceDirectory, storeDataDir))
            {
                log?.Invoke("[ChannelMigration] Store-to-Direct journal conflicts with its source or cannot be recovered; preserving both profiles.");
                return ChannelMigrationOutcome.None;
            }

            StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(deferredMarker);
            if (File.Exists(deferredMarker) ||
                !StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(pendingImport))
            {
                log?.Invoke("[ChannelMigration] Published Store import still needs finalization; retaining recovery state.");
                return ChannelMigrationOutcome.None;
            }

            log?.Invoke("[ChannelMigration] Resumed a published Store-to-Direct import from its verified journal.");
            return new ChannelMigrationOutcome(ChannelMigrationOutcomeKind.ImportedFromStoreToDirect);
        }

        bool hadDeferredPrompt = File.Exists(deferredMarker);
        string deferredMarkerValue = string.Empty;
        if (hadDeferredPrompt && !StoreUserAssetMigrationFileOps.TryReadTextFile(deferredMarker, out deferredMarkerValue))
        {
            log?.Invoke("[ChannelMigration] Store import marker cannot be read; preserving both profiles.");
            return ChannelMigrationOutcome.None;
        }

        bool hadAcceptedPrompt = string.Equals(
            deferredMarkerValue,
            StoreImportAcceptedMarkerValue,
            StringComparison.Ordinal);

        if ((File.Exists(directSettingsPath) && !hadDeferredPrompt) ||
            !File.Exists(storeSettingsPath) ||
            File.Exists(declinedMarker))
        {
            return ChannelMigrationOutcome.None;
        }

        if (TryReadSettingsSchemaVersion(storeSettingsPath) is int storeSchema &&
            storeSchema > maxSupportedSchemaVersion)
        {
            log?.Invoke(
                $"[ChannelMigration] Skipped Store-to-Direct import: source schemaVersion={storeSchema} " +
                $"exceeds supported ceiling {maxSupportedSchemaVersion}.");
            bool notified = false;
            if (isInteractiveLaunch && infoNotice is not null)
            {
                string noticeCulture = ResolveMigrationCulture(cultureName, storeSettingsPath, directSettingsPath);
                NotifyNewerSchemaSkipped(noticeCulture, AppDistributionChannel.MicrosoftStore, infoNotice);
                notified = true;
                StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(deferredMarker);
            }

            return new ChannelMigrationOutcome(
                ChannelMigrationOutcomeKind.SkippedNewerSchema,
                OtherChannelInstalled: otherChannelInstalledProbe(),
                NotifiedPreUi: notified);
        }

        if (!isInteractiveLaunch && !hadAcceptedPrompt)
        {
            try
            {
                Directory.CreateDirectory(directRoot);
                StoreUserAssetMigrationFileOps.TryWriteTextAtomically(deferredMarker, StoreImportDeferredMarkerValue);
            }
            catch (Exception ex)
            {
                log?.Invoke($"[ChannelMigration] Could not save the deferred Store import marker: {ex.Message}");
            }

            log?.Invoke("[ChannelMigration] Store profile detected on empty Direct launch; deferring import prompt until interactive launch.");
            return ChannelMigrationOutcome.None;
        }

        string effectiveCulture = ResolveMigrationCulture(cultureName, storeSettingsPath, directSettingsPath);
        string title = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.StoreImportPrompt.Title");
        string body = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.StoreImportPrompt.Body");
        if (!hadAcceptedPrompt && !confirmPrompt(title, body))
        {
            try
            {
                Directory.CreateDirectory(directRoot);
                if (!StoreUserAssetMigrationFileOps.TryWriteTextAtomically(declinedMarker, "v1\n"))
                {
                    return ChannelMigrationOutcome.None;
                }

                StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(deferredMarker);
                if (File.Exists(deferredMarker))
                {
                    return ChannelMigrationOutcome.None;
                }
            }
            catch
            {
            }

            log?.Invoke("[ChannelMigration] User declined importing Store profile into Direct edition.");
            return new ChannelMigrationOutcome(
                ChannelMigrationOutcomeKind.DeclinedByUser,
                OtherChannelInstalled: otherChannelInstalledProbe());
        }

        try
        {
            Directory.CreateDirectory(directRoot);
            if (!hadAcceptedPrompt &&
                !StoreUserAssetMigrationFileOps.TryWriteTextAtomically(deferredMarker, StoreImportAcceptedMarkerValue))
            {
                log?.Invoke("[ChannelMigration] Could not record the accepted Store import; leaving profile data untouched.");
                return ChannelMigrationOutcome.None;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[ChannelMigration] Could not record the pending Store import; leaving profile data untouched: {ex.Message}");
            return ChannelMigrationOutcome.None;
        }

        string? backupDir = null;
        if (hadDeferredPrompt && Directory.Exists(directDataDir))
        {
            backupDir = Path.Combine(
                directRoot,
                ".store-import-backups",
                $"pre-store-import-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            try
            {
                StoreUserAssetMigrationFileOps.EnsureHiddenDirectory(Path.GetDirectoryName(backupDir)!);
                if (!StoreUserAssetMigrationFileOps.CopyDirectoryNonDestructive(
                        directDataDir,
                        backupDir,
                        overwriteExisting: false))
                {
                    log?.Invoke("[ChannelMigration] Pre-import Direct backup was incomplete; leaving the deferred marker for retry.");
                    return ChannelMigrationOutcome.None;
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"[ChannelMigration] Pre-import Direct backup failed; leaving the deferred marker for retry: {ex.Message}");
                return ChannelMigrationOutcome.None;
            }
        }

        bool copiedCleanly = StoreUserAssetMigrationFileOps.CopyDirectoryWithPreparation(
            storeDataDir,
            directDataDir,
            overwriteExisting: hadDeferredPrompt,
            prepareStagingDirectory: stagedDataDir => StoreUserAssetMigrationFileOps.RebaseMigratedJsonStorePaths(storeDataDir, stagedDataDir, directDataDir),
            keepJournalUntilFinalized: true);
        if (!copiedCleanly ||
            !StoreUserAssetMigrationFileOps.TryGetCommittedDirectoryCopyTransaction(directDataDir, out var importTransaction) ||
            importTransaction is null)
        {
            log?.Invoke("[ChannelMigration] Store import was incomplete; preserving both profiles and leaving the deferred marker for retry.");
            return ChannelMigrationOutcome.None;
        }

        StoreUserAssetMigrationFileOps.TryDeleteFileQuietly(deferredMarker);
        if (File.Exists(deferredMarker))
        {
            return ChannelMigrationOutcome.None;
        }

        if (!StoreUserAssetMigrationFileOps.FinalizeCommittedDirectoryCopyTransaction(importTransaction))
        {
            log?.Invoke("[ChannelMigration] Store import data was published but finalization is incomplete; retaining recovery state.");
            return ChannelMigrationOutcome.None;
        }

        log?.Invoke($"[ChannelMigration] Imported Store profile into Direct edition (backup='{backupDir ?? "none"}').");
        return new ChannelMigrationOutcome(
            ChannelMigrationOutcomeKind.ImportedFromStoreToDirect,
            OtherChannelInstalled: otherChannelInstalledProbe(),
            BackupDirectory: backupDir);
    }

    internal static int? TryReadSettingsSchemaVersion(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath) || !File.Exists(settingsPath))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if ((root.TryGetProperty("schemaVersion", out JsonElement el) ||
                 root.TryGetProperty("SchemaVersion", out el)) &&
                el.ValueKind == JsonValueKind.Number &&
                el.TryGetInt32(out int version))
            {
                return version;
            }
        }
        catch
        {
        }

        return null;
    }

    private static string ResolveCultureOrDefault(string? cultureName) =>
        string.IsNullOrWhiteSpace(cultureName)
            ? LocalizationService.ResolvePersistedOrAmbientCultureName()
            : cultureName;

    private static string ResolveMigrationCulture(
        string? explicitCulture,
        string primarySettingsPath,
        string fallbackSettingsPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitCulture))
        {
            return explicitCulture;
        }

        return LocalizationService.TryReadPersistedCultureNameFromFile(primarySettingsPath)
               ?? LocalizationService.TryReadPersistedCultureNameFromFile(fallbackSettingsPath)
               ?? LocalizationService.ResolvePersistedOrAmbientCultureName();
    }

    private static bool RemoveStaleSplitStoreFilesWhenSourcePredatesSplit(
        string sourceDataDir,
        string targetDataDir)
    {
        // When importing an older profile that predates widget-layout.json or
        // desktop-organization-history.json, remove any stale split files in the
        // destination so they do not shadow the imported settings.json keys.
        foreach (string splitFileName in new[] { "widget-layout.json", "desktop-organization-history.json" })
        {
            string sourcePath = Path.Combine(sourceDataDir, splitFileName);
            if (File.Exists(sourcePath))
            {
                continue;
            }

            string staleTargetPath = Path.Combine(targetDataDir, splitFileName);
            try
            {
                if (File.Exists(staleTargetPath))
                {
                    File.Delete(staleTargetPath);
                }

                string backupPath = staleTargetPath + ".bak";
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }

                if (File.Exists(staleTargetPath) || File.Exists(backupPath))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private static void NotifyNewerSchemaSkipped(
        string? cultureName,
        AppDistributionChannel sourceChannel,
        Action<string, string> infoNotice)
    {
        string effectiveCulture = ResolveCultureOrDefault(cultureName);
        string sourceLabel = LocalizationService.TranslateForCulture(
            effectiveCulture,
            sourceChannel == AppDistributionChannel.MicrosoftStore
                ? "ChannelCoexistence.ChannelName.Store"
                : "ChannelCoexistence.ChannelName.Direct");
        string title = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.NewerSchemaSkipped.Title");
        string bodyTemplate = LocalizationService.TranslateForCulture(effectiveCulture, "ChannelCoexistence.NewerSchemaSkipped.Body");
        string body = string.Format(CultureInfo.CurrentCulture, bodyTemplate, sourceLabel);
        infoNotice(title, body);
    }

    internal static bool IsLegacyStoreLocalCachePath(string directoryPath, Func<string, string?> resolveFinalPath)
    {
        string? finalPath = resolveFinalPath(directoryPath);
        if (string.IsNullOrWhiteSpace(finalPath))
        {
            return false;
        }

        return finalPath.Contains(@"\LocalCache\", StringComparison.OrdinalIgnoreCase) &&
               finalPath.Contains(@"\Packages\", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryResolvePhysicalPath(string path) =>
        Win32Helper.TryGetFinalPath(path, out string physical) && !string.IsNullOrWhiteSpace(physical)
            ? physical
            : null;

    private static DateTime? TryGetProfileLastWriteUtc(string dataDir)
    {
        DateTime? latest = null;
        foreach (string fileName in new[] { "settings.json", "widget-layout.json" })
        {
            string filePath = Path.Combine(dataDir, fileName);
            try
            {
                if (File.Exists(filePath))
                {
                    DateTime utc = File.GetLastWriteTimeUtc(filePath);
                    if (latest is null || utc > latest.Value)
                    {
                        latest = utc;
                    }
                }
            }
            catch
            {
            }
        }

        return latest;
    }

    private static DateTime? ReadDirectWatermarkUtc(string storeDurableRoot)
    {
        string markerPath = Path.Combine(storeDurableRoot, DirectSyncWatermarkFileName);
        try
        {
            if (File.Exists(markerPath) &&
                long.TryParse(File.ReadAllText(markerPath, Encoding.UTF8).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks) &&
                ticks > 0)
            {
                return new DateTime(ticks, DateTimeKind.Utc);
            }
        }
        catch
        {
        }

        return null;
    }

    private static bool WriteDirectWatermarkUtc(string storeDurableRoot, DateTime utcStamp)
    {
        string markerPath = Path.Combine(storeDurableRoot, DirectSyncWatermarkFileName);
        try
        {
            StoreUserAssetMigrationFileOps.EnsureHiddenDirectory(storeDurableRoot);
            return StoreUserAssetMigrationFileOps.TryWriteTextAtomically(
                markerPath,
                utcStamp.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch
        {
            return false;
        }
    }

    private static string CreateDirectImportAcceptedMarkerValue(DateTime sourceStampUtc) =>
        DirectImportAcceptedMarkerValuePrefix +
        sourceStampUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) +
        "\n";

    private static bool IsAcceptedDirectImportMarkerValue(string markerValue) =>
        string.Equals(
            markerValue,
            StoreImportAcceptedMarkerValue,
            StringComparison.Ordinal) ||
        TryParseDirectImportSourceStamp(markerValue, out _);

    private static bool TryParseDirectImportSourceStamp(
        string markerValue,
        out DateTime sourceStampUtc)
    {
        sourceStampUtc = default;
        if (!markerValue.StartsWith(
                DirectImportAcceptedMarkerValuePrefix,
                StringComparison.Ordinal) ||
            !long.TryParse(
                markerValue[DirectImportAcceptedMarkerValuePrefix.Length..].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long ticks) ||
            ticks < DateTime.MinValue.Ticks ||
            ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        sourceStampUtc = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }
}
