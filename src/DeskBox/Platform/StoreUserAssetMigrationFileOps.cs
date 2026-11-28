using System.Text;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskBox.Features.Clipboard;
using DeskBox.Helpers;
using DeskBox.Services;

namespace DeskBox.Platform;

/// <summary>
/// One-time non-destructive migration from MSIX-virtualized <c>%LOCALAPPDATA%\DeskBox</c>
/// (<c>Packages\&lt;PFN&gt;\LocalCache\Local\DeskBox</c>) and <c>%LOCALAPPDATA%\DeskBox-Recovery</c>
/// into the unvirtualized user-profile Store data root (<c>%USERPROFILE%\DeskBox\.appdata</c>)
/// and recovery root (<c>%USERPROFILE%\DeskBox\.appdata-recovery</c>) so Store resets or
/// reinstalls do not wipe managed attachments, Quick Capture images, custom widget assets,
/// or automatic recovery snapshots.
/// </summary>
internal static class StoreUserAssetMigrationFileOps
{
    internal const string MigrationSentinelFileName = ".store-localcache-migrated.v1";
    internal const string MigrationInProgressMarkerFileName = ".store-localcache-migrating.v1";
    private const int DirectoryCopyJournalVersion = 1;
    private const string DirectoryCopyJournalSuffix = ".deskbox-directory-copy.v1.json";
    private const string DirectoryCopyLockSuffix = ".deskbox-directory-copy.lock";
    private const int DirectoryCopyLockTimeoutMs = 30000;

    private sealed record DirectoryCopyJournal(
        int Version,
        string SourceDirectory,
        string TargetDirectory,
        string StagingDirectory,
        string BackupDirectory,
        string SourceManifestHash,
        string? PreviousTargetManifestHash,
        string StagingManifestHash,
        bool OverwriteExisting,
        bool KeepUntilFinalized,
        string Phase);

    internal sealed record CommittedDirectoryCopyTransaction(
        string SourceDirectory,
        string TargetDirectory,
        string SourceManifestHash,
        string TargetManifestHash);

    private static readonly ConcurrentDictionary<string, object> DirectoryCopyGates = new(StringComparer.OrdinalIgnoreCase);

    internal static bool EnsureStoreDurableRootInitialized(
        string legacyLocalAppDataRoot,
        string durableRootPath,
        string legacyRecoveryRoot,
        string durableRecoveryPath)
    {
        if (string.IsNullOrWhiteSpace(legacyLocalAppDataRoot) ||
            string.IsNullOrWhiteSpace(durableRootPath))
        {
            return false;
        }

        try
        {
            string normalizedLegacyRoot = TrimTrailingSeparators(Path.GetFullPath(legacyLocalAppDataRoot));
            string normalizedDurableRoot = TrimTrailingSeparators(Path.GetFullPath(durableRootPath));
            if (string.Equals(normalizedLegacyRoot, normalizedDurableRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string legacyDataDir = Path.Combine(normalizedLegacyRoot, "data");
            string durableDataDir = Path.Combine(normalizedDurableRoot, "data");
            string legacySettingsPath = Path.Combine(legacyDataDir, "settings.json");
            string durableSettingsPath = Path.Combine(durableDataDir, "settings.json");
            string? durableRecoveryFullPath = string.IsNullOrWhiteSpace(durableRecoveryPath)
                ? null
                : Path.GetFullPath(durableRecoveryPath);

            Directory.CreateDirectory(Path.GetDirectoryName(normalizedDurableRoot) ?? normalizedDurableRoot);
            using FileStream rootLock = AcquireDirectoryCopyLock(normalizedDurableRoot);

            if (!TryRecoverStoreMigrationTransactionsCore(
                    normalizedDurableRoot,
                    durableRecoveryFullPath,
                    out _))
            {
                return false;
            }

            bool dataTransactionCommitted = TryGetCommittedDirectoryCopyTransaction(durableDataDir);
            bool recoveryTransactionCommitted = durableRecoveryFullPath is not null &&
                                                TryGetCommittedDirectoryCopyTransaction(durableRecoveryFullPath);

            string sentinelPath = Path.Combine(normalizedDurableRoot, MigrationSentinelFileName);
            string inProgressPath = Path.Combine(normalizedDurableRoot, MigrationInProgressMarkerFileName);
            string inProgressState = TryReadText(inProgressPath);
            bool migrationCompletionRecorded = string.Equals(inProgressState, "v2:complete\n", StringComparison.Ordinal);
            // A stale sentinel left behind by an earlier empty Store run must not
            // block migrating real Direct data when the Store profile has no settings yet.
            if (IsValidMigrationSentinel(sentinelPath) &&
                !File.Exists(inProgressPath) &&
                (File.Exists(durableSettingsPath) || !File.Exists(legacySettingsPath)))
            {
                if (File.Exists(durableSettingsPath) && Directory.Exists(legacyDataDir))
                {
                    // Retry retiring any previously locked MSIX LocalCache shadow directory.
                    TryRetireMigratedLegacyLocalCacheDataDirectory(legacyDataDir, durableSettingsPath);
                }

                return true;
            }

            if (IsValidMigrationSentinel(sentinelPath) && migrationCompletionRecorded)
            {
                if (!CompleteDirectoryCopyTransaction(durableDataDir) ||
                    (durableRecoveryFullPath is not null && !CompleteDirectoryCopyTransaction(durableRecoveryFullPath)))
                {
                    return false;
                }

                TryDeleteFileQuietly(inProgressPath);
                return !File.Exists(inProgressPath);
            }

            EnsureHiddenDirectory(normalizedDurableRoot);
            if (!File.Exists(inProgressPath))
            {
                WriteTextAtomically(inProgressPath, "v2:copying\n");
            }
            bool allCopiedCleanly = true;
            bool shouldRebaseDataPaths = Directory.Exists(legacyDataDir) &&
                                         (!File.Exists(durableSettingsPath) || File.Exists(inProgressPath));

            if (shouldRebaseDataPaths && !dataTransactionCommitted)
            {
                allCopiedCleanly &= CopyDirectoryTransaction(
                    legacyDataDir,
                    durableDataDir,
                    overwriteExisting: false,
                    prepareStagingDirectory: stagedDataDir =>
                    {
                            return RebaseMigratedJsonStorePaths(legacyDataDir, stagedDataDir, durableDataDir);
                    },
                    keepJournalUntilFinalized: true);
                dataTransactionCommitted = allCopiedCleanly;
            }

            if (!string.IsNullOrWhiteSpace(legacyRecoveryRoot) &&
                !string.IsNullOrWhiteSpace(durableRecoveryPath))
            {
                string normalizedLegacyRecovery = TrimTrailingSeparators(Path.GetFullPath(legacyRecoveryRoot));
                string normalizedDurableRecovery = TrimTrailingSeparators(Path.GetFullPath(durableRecoveryPath));
                if (!string.Equals(normalizedLegacyRecovery, normalizedDurableRecovery, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(normalizedLegacyRecovery) && !recoveryTransactionCommitted)
                {
                    EnsureHiddenDirectory(normalizedDurableRecovery);
                    allCopiedCleanly &= CopyDirectoryTransaction(
                        normalizedLegacyRecovery,
                        normalizedDurableRecovery,
                        overwriteExisting: false,
                        keepJournalUntilFinalized: true);
                    recoveryTransactionCommitted = allCopiedCleanly;
                }
            }

            if (allCopiedCleanly)
            {
                WriteTextAtomically(inProgressPath, "v2:complete\n");
                if (!IsDirectoryTransactionComplete(durableDataDir) ||
                    (durableRecoveryFullPath is not null && !IsDirectoryTransactionComplete(durableRecoveryFullPath)))
                {
                    return false;
                }

                WriteTextAtomically(sentinelPath, "v1\n");
                if (!CompleteDirectoryCopyTransaction(durableDataDir) ||
                    (durableRecoveryFullPath is not null && !CompleteDirectoryCopyTransaction(durableRecoveryFullPath)))
                {
                    return false;
                }

                if (File.Exists(inProgressPath))
                {
                    File.Delete(inProgressPath);
                }

                // Retire the physical MSIX LocalCache\Local\DeskBox\data directory
                // after verified migration so Win10 bindflt virtualization no longer
                // shadows real %LOCALAPPDATA%\DeskBox\data for Direct re-imports and
                // cross-channel orphan-folder protection. Never touches Direct's real
                // %LOCALAPPDATA%\DeskBox\data path.
                TryRetireMigratedLegacyLocalCacheDataDirectory(legacyDataDir, durableSettingsPath);
                return true;
            }

            return false;
        }
        catch
        {
            // Preserve source, target, journal, and marker so startup can fail closed and retry.
            return false;
        }
    }

    private static bool IsValidMigrationSentinel(string sentinelPath)
    {
        try
        {
            return File.Exists(sentinelPath) &&
                   string.Equals(File.ReadAllText(sentinelPath, Encoding.UTF8), "v1\n", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string TryReadText(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? File.ReadAllText(filePath, Encoding.UTF8) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static bool TryReadTextFile(string filePath, out string content)
    {
        try
        {
            content = File.Exists(filePath) ? File.ReadAllText(filePath, Encoding.UTF8) : string.Empty;
            return true;
        }
        catch
        {
            content = string.Empty;
            return false;
        }
    }

    internal static void EnsureHiddenDirectory(string directoryPath)
    {
        DirectoryInfo info = Directory.CreateDirectory(directoryPath);
        try
        {
            if ((info.Attributes & FileAttributes.Hidden) == 0)
            {
                info.Attributes |= FileAttributes.Hidden;
            }
        }
        catch
        {
            // Attribute stamping is cosmetic and best-effort.
        }
    }

    internal static bool CopyDirectoryNonDestructive(
        string sourceDir,
        string destinationDir,
        bool overwriteExisting = false) =>
        CopyDirectoryTransaction(sourceDir, destinationDir, overwriteExisting);

    internal static bool CopyDirectoryWithPreparation(
        string sourceDir,
        string destinationDir,
        bool overwriteExisting,
        Func<string, bool> prepareStagingDirectory,
        bool keepJournalUntilFinalized = false) =>
        CopyDirectoryTransaction(sourceDir, destinationDir, overwriteExisting, prepareStagingDirectory, keepJournalUntilFinalized);

    internal static bool TryRecoverDirectoryCopyTransaction(string targetDirectory)
    {
        try
        {
            string fullTarget = Path.GetFullPath(targetDirectory);
            using FileStream targetLock = AcquireDirectoryCopyLock(fullTarget);
            return TryRecoverDirectoryCopyTransactionForTarget(fullTarget, out _);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryGetCommittedDirectoryCopyTransaction(
        string targetDirectory,
        out CommittedDirectoryCopyTransaction? transaction)
    {
        transaction = null;
        try
        {
            string fullTarget = Path.GetFullPath(targetDirectory);
            using FileStream targetLock = AcquireDirectoryCopyLock(fullTarget);
            DirectoryCopyJournal? journal = ReadDirectoryCopyJournal(fullTarget);
            if (journal is null || !journal.KeepUntilFinalized ||
                !IsCommittedDirectoryCopyJournal(fullTarget, journal))
            {
                return false;
            }

            transaction = new CommittedDirectoryCopyTransaction(
                Path.GetFullPath(journal.SourceDirectory),
                fullTarget,
                journal.SourceManifestHash,
                journal.StagingManifestHash);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool FinalizeCommittedDirectoryCopyTransaction(
        CommittedDirectoryCopyTransaction transaction)
    {
        try
        {
            string target = Path.GetFullPath(transaction.TargetDirectory);
            using FileStream targetLock = AcquireDirectoryCopyLock(target);
            if (!TryRecoverDirectoryCopyTransactionForTarget(target, out bool committed) || !committed)
            {
                return false;
            }

            DirectoryCopyJournal? journal = ReadDirectoryCopyJournal(target);
            if (journal is null || !journal.KeepUntilFinalized ||
                !string.Equals(Path.GetFullPath(journal.SourceDirectory), Path.GetFullPath(transaction.SourceDirectory), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(journal.SourceManifestHash, transaction.SourceManifestHash, StringComparison.Ordinal) ||
                !string.Equals(journal.StagingManifestHash, transaction.TargetManifestHash, StringComparison.Ordinal) ||
                !IsCommittedDirectoryCopyJournal(target, journal))
            {
                return false;
            }

            return CompleteDirectoryCopyTransaction(target);
        }
        catch
        {
            return false;
        }
    }

    internal static bool HasDirectoryCopyJournal(string targetDirectory)
    {
        try
        {
            return File.Exists(GetDirectoryCopyJournalPath(Path.GetFullPath(targetDirectory)));
        }
        catch
        {
            return true;
        }
    }

    internal static bool TryRecoverStoreMigrationTransactions(
        string durableRootPath,
        string durableRecoveryPath,
        out bool requiresMigrationResume)
    {
        requiresMigrationResume = false;
        try
        {
            string fullRoot = Path.GetFullPath(durableRootPath);
            string fullRecovery = Path.GetFullPath(durableRecoveryPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullRoot) ?? fullRoot);
            using FileStream rootLock = AcquireDirectoryCopyLock(fullRoot);
            return TryRecoverStoreMigrationTransactionsCore(fullRoot, fullRecovery, out requiresMigrationResume);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRecoverStoreMigrationTransactionsCore(
        string fullRoot,
        string? fullRecovery,
        out bool requiresMigrationResume)
    {
        requiresMigrationResume = false;
        string dataPath = Path.Combine(fullRoot, "data");
        using FileStream dataLock = AcquireDirectoryCopyLock(dataPath);
        if (!TryRecoverDirectoryCopyTransactionForTarget(dataPath, out _))
        {
            return false;
        }

        if (fullRecovery is not null)
        {
            using FileStream recoveryLock = AcquireDirectoryCopyLock(fullRecovery);
            if (!TryRecoverDirectoryCopyTransactionForTarget(fullRecovery, out _))
            {
                return false;
            }
        }

        string sentinelPath = Path.Combine(fullRoot, MigrationSentinelFileName);
        string inProgressPath = Path.Combine(fullRoot, MigrationInProgressMarkerFileName);
        if (IsValidMigrationSentinel(sentinelPath) &&
            string.Equals(TryReadText(inProgressPath), "v2:complete\n", StringComparison.Ordinal))
        {
            if (!CompleteDirectoryCopyTransaction(dataPath) ||
                (fullRecovery is not null && !CompleteDirectoryCopyTransaction(fullRecovery)) ||
                !TryDeleteMigrationFile(inProgressPath))
            {
                return false;
            }
        }

        requiresMigrationResume = File.Exists(inProgressPath) ||
                                  File.Exists(GetDirectoryCopyJournalPath(dataPath)) ||
                                  (fullRecovery is not null && File.Exists(GetDirectoryCopyJournalPath(fullRecovery)));
        return true;
    }

    private static bool CopyDirectoryTransaction(
        string sourceDir,
        string destinationDir,
        bool overwriteExisting,
        Func<string, bool>? prepareStagingDirectory = null,
        bool keepJournalUntilFinalized = false)
    {
        try
        {
            string fullSource = Path.GetFullPath(sourceDir);
            string fullDestination = Path.GetFullPath(destinationDir);
            if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            DirectoryInfo sourceInfo = new(fullSource);
            if (!sourceInfo.Exists)
            {
                return true;
            }

            if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string? destinationParent = Path.GetDirectoryName(fullDestination);
            if (string.IsNullOrWhiteSpace(destinationParent))
            {
                return false;
            }

            Directory.CreateDirectory(destinationParent);
            object gate = DirectoryCopyGates.GetOrAdd(fullDestination, static _ => new object());
            lock (gate)
            {
                using FileStream targetLock = AcquireDirectoryCopyLock(fullDestination);
                if (!TryRecoverDirectoryCopyTransactionForTarget(fullDestination, out bool previousTransactionCommitted) ||
                    previousTransactionCommitted)
                {
                    return false;
                }

                string sourceManifestBefore = ComputeDirectoryManifestHash(fullSource);
                if (TryGetFileEntryAttributes(fullDestination, out FileAttributes destinationAttributes) &&
                    (destinationAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                {
                    return false;
                }

                bool destinationExists = Directory.Exists(fullDestination);
                string? previousTargetHash = destinationExists
                    ? ComputeDirectoryManifestHash(fullDestination)
                    : null;
                string stagingDirectory = $"{fullDestination}.deskbox-stage-{Guid.NewGuid():N}";
                string backupDirectory = $"{fullDestination}.deskbox-backup-{Guid.NewGuid():N}";
                string journalPath = GetDirectoryCopyJournalPath(fullDestination);
                bool journalWritten = false;
                if (Directory.Exists(stagingDirectory) || Directory.Exists(backupDirectory) || File.Exists(journalPath))
                {
                    return false;
                }

                Directory.CreateDirectory(stagingDirectory);
                try
                {
                    if (destinationExists && !CopyDirectoryContents(fullDestination, stagingDirectory, overwriteExisting: true))
                    {
                        return false;
                    }

                    if (!CopyDirectoryContents(fullSource, stagingDirectory, overwriteExisting) ||
                        !string.Equals(sourceManifestBefore, ComputeDirectoryManifestHash(fullSource), StringComparison.Ordinal))
                    {
                        return false;
                    }

                    if (prepareStagingDirectory is not null && !prepareStagingDirectory(stagingDirectory))
                    {
                        return false;
                    }

                    string stagingManifestHash = ComputeDirectoryManifestHash(stagingDirectory);
                    if (!string.Equals(sourceManifestBefore, ComputeDirectoryManifestHash(fullSource), StringComparison.Ordinal) ||
                        (destinationExists &&
                         !string.Equals(previousTargetHash, ComputeDirectoryManifestHash(fullDestination), StringComparison.Ordinal)))
                    {
                        return false;
                    }

                    var journal = new DirectoryCopyJournal(
                        DirectoryCopyJournalVersion,
                        fullSource,
                        fullDestination,
                        stagingDirectory,
                        backupDirectory,
                        sourceManifestBefore,
                        previousTargetHash,
                        stagingManifestHash,
                        overwriteExisting,
                        keepJournalUntilFinalized,
                        "prepared");
                    WriteTextAtomically(journalPath, JsonSerializer.Serialize(journal));
                    journalWritten = true;

                    if (destinationExists)
                    {
                        Directory.Move(fullDestination, backupDirectory);
                    }

                    Directory.Move(stagingDirectory, fullDestination);
                    if (!string.Equals(stagingManifestHash, ComputeDirectoryManifestHash(fullDestination), StringComparison.Ordinal))
                    {
                        return false;
                    }

                    if (!keepJournalUntilFinalized && !CompleteDirectoryCopyTransaction(fullDestination))
                    {
                        return false;
                    }

                    return true;
                }
                finally
                {
                    if (!journalWritten)
                    {
                        TryDeleteMigrationDirectory(stagingDirectory);
                    }
                }
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool CopyDirectoryContents(string sourceDir, string destinationDir, bool overwriteExisting)
    {
        try
        {
            DirectoryInfo rootInfo = new(sourceDir);
            if (!rootInfo.Exists || (rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            Directory.CreateDirectory(destinationDir);
            foreach (string filePath in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
            {
                FileAttributes attributes = File.GetAttributes(filePath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                string targetFile = Path.Combine(destinationDir, Path.GetFileName(filePath));
                if (!CopyFileAtomically(filePath, targetFile, overwriteExisting))
                {
                    return false;
                }
            }

            foreach (string subDir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
            {
                DirectoryInfo subInfo = new(subDir);
                if ((subInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                if (!CopyDirectoryContents(
                        subDir,
                        Path.Combine(destinationDir, subInfo.Name),
                        overwriteExisting))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRecoverDirectoryCopyTransactionForTarget(
        string destinationDir,
        out bool transactionCommitted)
    {
        transactionCommitted = false;
        try
        {
            string fullDestination = Path.GetFullPath(destinationDir);
            string journalPath = GetDirectoryCopyJournalPath(fullDestination);
            if (!File.Exists(journalPath))
            {
                return true;
            }

            DirectoryCopyJournal? journal = JsonSerializer.Deserialize<DirectoryCopyJournal>(
                File.ReadAllText(journalPath, Encoding.UTF8));
            if (journal is null ||
                journal.Version != DirectoryCopyJournalVersion ||
                !string.Equals(Path.GetFullPath(journal.TargetDirectory), fullDestination, StringComparison.OrdinalIgnoreCase) ||
                !IsTransactionSiblingPath(journal.StagingDirectory, fullDestination, ".deskbox-stage-") ||
                !IsTransactionSiblingPath(journal.BackupDirectory, fullDestination, ".deskbox-backup-"))
            {
                return false;
            }

            bool targetExists = Directory.Exists(fullDestination);
            bool stagingExists = Directory.Exists(journal.StagingDirectory);
            bool backupExists = Directory.Exists(journal.BackupDirectory);
            string? targetHash = targetExists ? ComputeDirectoryManifestHash(fullDestination) : null;
            string? stagingHash = stagingExists ? ComputeDirectoryManifestHash(journal.StagingDirectory) : null;
            string? backupHash = backupExists ? ComputeDirectoryManifestHash(journal.BackupDirectory) : null;

            bool backupMatchesPrevious = backupExists && journal.PreviousTargetManifestHash is not null &&
                                         string.Equals(backupHash, journal.PreviousTargetManifestHash, StringComparison.Ordinal);
            if (targetExists && string.Equals(targetHash, journal.StagingManifestHash, StringComparison.Ordinal) &&
                (!backupExists || backupMatchesPrevious))
            {
                transactionCommitted = true;
                if (!journal.KeepUntilFinalized && !CompleteDirectoryCopyTransaction(fullDestination))
                {
                    return false;
                }

                return true;
            }

            bool targetIsPrevious = targetExists && journal.PreviousTargetManifestHash is not null &&
                                    string.Equals(targetHash, journal.PreviousTargetManifestHash, StringComparison.Ordinal);
            bool stagingIsValid = stagingExists &&
                                  string.Equals(stagingHash, journal.StagingManifestHash, StringComparison.Ordinal);
            bool sourceIsUnchanged = Directory.Exists(journal.SourceDirectory) &&
                                     string.Equals(ComputeDirectoryManifestHash(journal.SourceDirectory), journal.SourceManifestHash, StringComparison.Ordinal);

            if (targetIsPrevious && stagingIsValid && !backupExists && sourceIsUnchanged)
            {
                Directory.Move(fullDestination, journal.BackupDirectory);
                try
                {
                    Directory.Move(journal.StagingDirectory, fullDestination);
                }
                catch
                {
                    if (!Directory.Exists(fullDestination) && Directory.Exists(journal.BackupDirectory))
                    {
                        Directory.Move(journal.BackupDirectory, fullDestination);
                    }

                    return false;
                }

                if (!string.Equals(ComputeDirectoryManifestHash(fullDestination), journal.StagingManifestHash, StringComparison.Ordinal))
                {
                    return false;
                }

                transactionCommitted = true;
                if (!journal.KeepUntilFinalized && !CompleteDirectoryCopyTransaction(fullDestination))
                {
                    return false;
                }

                return true;
            }

            if (!targetExists && stagingIsValid && sourceIsUnchanged &&
                (!backupExists || string.Equals(backupHash, journal.PreviousTargetManifestHash, StringComparison.Ordinal)))
            {
                Directory.Move(journal.StagingDirectory, fullDestination);
                if (!string.Equals(ComputeDirectoryManifestHash(fullDestination), journal.StagingManifestHash, StringComparison.Ordinal))
                {
                    return false;
                }

                transactionCommitted = true;
                if (!journal.KeepUntilFinalized && !CompleteDirectoryCopyTransaction(fullDestination))
                {
                    return false;
                }

                return true;
            }

            if (!targetExists && !stagingExists && backupExists &&
                journal.PreviousTargetManifestHash is not null &&
                string.Equals(backupHash, journal.PreviousTargetManifestHash, StringComparison.Ordinal))
            {
                Directory.Move(journal.BackupDirectory, fullDestination);
                if (!TryDeleteMigrationFile(journalPath))
                {
                    return false;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDirectoryTransactionComplete(string destinationDir)
    {
        try
        {
            string fullDestination = Path.GetFullPath(destinationDir);
            string journalPath = GetDirectoryCopyJournalPath(fullDestination);
            if (!File.Exists(journalPath))
            {
                return true;
            }

            DirectoryCopyJournal? journal = ReadDirectoryCopyJournal(fullDestination);
            return journal is not null && journal.KeepUntilFinalized &&
                   IsCommittedDirectoryCopyJournal(fullDestination, journal);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetCommittedDirectoryCopyTransaction(string destinationDir)
    {
        try
        {
            string fullDestination = Path.GetFullPath(destinationDir);
            string journalPath = GetDirectoryCopyJournalPath(fullDestination);
            if (!File.Exists(journalPath))
            {
                return false;
            }

            DirectoryCopyJournal? journal = ReadDirectoryCopyJournal(fullDestination);
            return journal is not null && journal.KeepUntilFinalized &&
                   IsCommittedDirectoryCopyJournal(fullDestination, journal);
        }
        catch
        {
            return false;
        }
    }

    private static bool CompleteDirectoryCopyTransaction(string destinationDir)
    {
        try
        {
            string fullDestination = Path.GetFullPath(destinationDir);
            string journalPath = GetDirectoryCopyJournalPath(fullDestination);
            if (!File.Exists(journalPath))
            {
                return true;
            }

            DirectoryCopyJournal? journal = ReadDirectoryCopyJournal(fullDestination);
            if (journal is null || !IsCommittedDirectoryCopyJournal(fullDestination, journal))
            {
                return false;
            }

            if (Directory.Exists(journal.BackupDirectory) &&
                (journal.PreviousTargetManifestHash is null ||
                 !string.Equals(ComputeDirectoryManifestHash(journal.BackupDirectory), journal.PreviousTargetManifestHash, StringComparison.Ordinal) ||
                 !TryDeleteMigrationDirectory(journal.BackupDirectory)))
            {
                return false;
            }

            return TryDeleteMigrationFile(journalPath);
        }
        catch
        {
            return false;
        }
    }

    private static FileStream AcquireDirectoryCopyLock(string targetDirectory)
    {
        string fullTarget = Path.GetFullPath(targetDirectory);
        string? parent = Path.GetDirectoryName(fullTarget);
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new IOException("Could not determine migration target parent directory.");
        }

        Directory.CreateDirectory(parent);
        string lockPath = $"{fullTarget}{DirectoryCopyLockSuffix}";
        if (TryGetFileEntryAttributes(lockPath, out FileAttributes attributes) &&
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Migration lock path is a reparse point.");
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (timer.ElapsedMilliseconds < DirectoryCopyLockTimeoutMs)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static bool TryDeleteMigrationDirectory(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }

            return !Directory.Exists(directoryPath);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteMigrationFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }

            return !File.Exists(filePath);
        }
        catch
        {
            return false;
        }
    }

    private static string GetDirectoryCopyJournalPath(string destinationDir) =>
        $"{Path.GetFullPath(destinationDir)}{DirectoryCopyJournalSuffix}";

    private static DirectoryCopyJournal? ReadDirectoryCopyJournal(string destinationDir)
    {
        string journalPath = GetDirectoryCopyJournalPath(destinationDir);
        return File.Exists(journalPath)
            ? JsonSerializer.Deserialize<DirectoryCopyJournal>(File.ReadAllText(journalPath, Encoding.UTF8))
            : null;
    }

    private static bool IsCommittedDirectoryCopyJournal(string destinationDir, DirectoryCopyJournal journal)
    {
        return journal.Version == DirectoryCopyJournalVersion &&
               string.Equals(Path.GetFullPath(journal.TargetDirectory), Path.GetFullPath(destinationDir), StringComparison.OrdinalIgnoreCase) &&
               IsTransactionSiblingPath(journal.StagingDirectory, destinationDir, ".deskbox-stage-") &&
               IsTransactionSiblingPath(journal.BackupDirectory, destinationDir, ".deskbox-backup-") &&
               Directory.Exists(destinationDir) &&
               string.Equals(ComputeDirectoryManifestHash(destinationDir), journal.StagingManifestHash, StringComparison.Ordinal) &&
               (!Directory.Exists(journal.BackupDirectory) ||
                (journal.PreviousTargetManifestHash is not null &&
                 string.Equals(ComputeDirectoryManifestHash(journal.BackupDirectory), journal.PreviousTargetManifestHash, StringComparison.Ordinal)));
    }

    private static bool IsTransactionSiblingPath(string candidatePath, string targetPath, string expectedSuffix)
    {
        string fullCandidate = Path.GetFullPath(candidatePath);
        string expectedPrefix = $"{Path.GetFullPath(targetPath)}{expectedSuffix}";
        return fullCandidate.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) &&
               Guid.TryParseExact(fullCandidate[expectedPrefix.Length..], "N", out _);
    }

    internal static bool TryWriteTextAtomically(string filePath, string content)
    {
        try
        {
            WriteTextAtomically(filePath, content);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeDirectoryManifestHash(string directoryPath)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDirectoryManifest(hash, Path.GetFullPath(directoryPath), string.Empty);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendDirectoryManifest(IncrementalHash hash, string directoryPath, string relativePath)
    {
        DirectoryInfo directory = new(directoryPath);
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Directory is missing or is a reparse point: {directoryPath}");
        }

        AppendManifestField(hash, relativePath);
        hash.AppendData([0x44]);

        foreach (string filePath in Directory.EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static path => Path.GetFileName(path), StringComparer.Ordinal))
        {
            if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Reparse point is not supported in a migration tree: {filePath}");
            }

            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] digest = SHA256.HashData(stream);
            FileInfo file = new(filePath);
            AppendManifestField(hash, Path.Combine(relativePath, file.Name));
            hash.AppendData([0x46]);
            hash.AppendData(BitConverter.GetBytes(file.Length));
            hash.AppendData(digest);
        }

        foreach (string childPath in Directory.EnumerateDirectories(directoryPath, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static path => Path.GetFileName(path), StringComparer.Ordinal))
        {
            DirectoryInfo child = new(childPath);
            if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                AppendDirectoryManifest(hash, childPath, Path.Combine(relativePath, child.Name));
            }
            else
            {
                throw new IOException($"Reparse point is not supported in a migration tree: {childPath}");
            }
        }
    }

    private static void AppendManifestField(IncrementalHash hash, string value)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(value));
        hash.AppendData([0]);
    }

    private static bool CopyFileAtomically(string sourceFile, string destinationFile, bool overwriteExisting)
    {
        string fullSourcePath = Path.GetFullPath(sourceFile);
        string fullDestinationPath = Path.GetFullPath(destinationFile);
        if (string.Equals(fullSourcePath, fullDestinationPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? destinationDirectory = Path.GetDirectoryName(fullDestinationPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return false;
        }

        Directory.CreateDirectory(destinationDirectory);
        FileAttributes sourceAttributes = File.GetAttributes(fullSourcePath);
        if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        DateTime sourceCreationTimeUtc = File.GetCreationTimeUtc(fullSourcePath);
        DateTime sourceLastWriteTimeUtc = File.GetLastWriteTimeUtc(fullSourcePath);
        if (TryGetFileEntryAttributes(fullDestinationPath, out FileAttributes existingAttributes))
        {
            if ((existingAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return false;
            }

            if (!overwriteExisting)
            {
                return FilesHaveSameContents(fullSourcePath, fullDestinationPath);
            }
        }

        string tempPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileName(fullDestinationPath)}.{Guid.NewGuid():N}.migration.tmp");
        try
        {
            File.Copy(fullSourcePath, tempPath, overwrite: false);
            if (!FilesHaveSameContents(fullSourcePath, tempPath))
            {
                return false;
            }

            File.SetAttributes(tempPath, FileAttributes.Normal);
            File.SetCreationTimeUtc(tempPath, sourceCreationTimeUtc);
            File.SetLastWriteTimeUtc(tempPath, sourceLastWriteTimeUtc);

            if (TryGetFileEntryAttributes(fullDestinationPath, out existingAttributes))
            {
                if ((existingAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    return false;
                }

                if (!overwriteExisting)
                {
                    return FilesHaveSameContents(fullSourcePath, fullDestinationPath);
                }

                File.Replace(tempPath, fullDestinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                try
                {
                    File.Move(tempPath, fullDestinationPath);
                }
                catch when (overwriteExisting && TryGetFileEntryAttributes(fullDestinationPath, out existingAttributes))
                {
                    if ((existingAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    {
                        return false;
                    }

                    File.Replace(tempPath, fullDestinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch when (!overwriteExisting && TryGetFileEntryAttributes(fullDestinationPath, out _))
                {
                    return FilesHaveSameContents(fullSourcePath, fullDestinationPath);
                }
            }

            File.SetAttributes(fullDestinationPath, FileAttributes.Normal);
            File.SetCreationTimeUtc(fullDestinationPath, sourceCreationTimeUtc);
            File.SetLastWriteTimeUtc(fullDestinationPath, sourceLastWriteTimeUtc);
            File.SetAttributes(fullDestinationPath, sourceAttributes);
            return FilesHaveSameContents(fullSourcePath, fullDestinationPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            TryDeleteMigrationTempFile(tempPath);
        }
    }

    private static bool TryGetFileEntryAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch
        {
            attributes = default;
            return false;
        }
    }

    private static bool FilesHaveSameContents(string firstPath, string secondPath)
    {
        try
        {
            var first = new FileInfo(firstPath);
            var second = new FileInfo(secondPath);
            if (!first.Exists || !second.Exists || first.Length != second.Length)
            {
                return false;
            }

            using var firstStream = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var secondStream = new FileStream(secondPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(firstStream),
                SHA256.HashData(secondStream));
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteMigrationTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    internal static bool RebaseMigratedJsonStorePaths(string legacyDataDir, string durableDataDir)
        => RebaseMigratedJsonStorePaths(legacyDataDir, durableDataDir, durableDataDir);

    internal static bool RebaseMigratedJsonStorePaths(
        string legacyDataDir,
        string stagedDataDir,
        string targetDataDir)
    {
        try
        {
            var oldPrefixes = new List<string>(2)
            {
                EnsureTrailingBackslash(legacyDataDir)
            };

            if (Win32Helper.TryGetFinalPath(legacyDataDir, out string physicalLegacyDataDir) &&
                !string.IsNullOrWhiteSpace(physicalLegacyDataDir))
            {
                string withSep = EnsureTrailingBackslash(physicalLegacyDataDir);
                if (!oldPrefixes.Contains(withSep, StringComparer.OrdinalIgnoreCase))
                {
                    oldPrefixes.Add(withSep);
                }
            }

            string newPrefix = EnsureTrailingBackslash(targetDataDir);
            string[] directFiles =
            [
                Path.Combine(stagedDataDir, "settings.json"),
                Path.Combine(stagedDataDir, "settings.json.bak"),
                Path.Combine(stagedDataDir, "widget-layout.json"),
                Path.Combine(stagedDataDir, "widget-layout.json.bak"),
                Path.Combine(stagedDataDir, "quick-capture", "quick-capture.json"),
                Path.Combine(stagedDataDir, "quick-capture", "quick-capture.json.bak")
            ];
            foreach (string file in directFiles)
            {
                if (!RewriteJsonPathPrefixesIfPresent(file, oldPrefixes, newPrefix))
                {
                    return false;
                }
            }

            foreach (string directory in new[]
                     {
                         Path.Combine(stagedDataDir, "widgets"),
                         Path.Combine(stagedDataDir, "custom-widgets")
                     })
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                string pattern = string.Equals(Path.GetFileName(directory), "widgets", StringComparison.Ordinal)
                    ? "todo.json*"
                    : "store.json*";
                foreach (string file in Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
                {
                    if (!RewriteJsonPathPrefixesIfPresent(file, oldPrefixes, newPrefix))
                    {
                        return false;
                    }
                }
            }

            return RebaseClipboardStoreFiles(stagedDataDir, targetDataDir, oldPrefixes, tryUseMigratedHmacKey: true);
        }
        catch
        {
            return false;
        }
    }

    internal static bool RebaseClipboardStoreFiles(
        string stagedDataDirectory,
        string targetDataDirectory,
        IReadOnlyList<string> oldPrefixes,
        bool tryUseMigratedHmacKey)
    {
        string clipboardDir = Path.Combine(stagedDataDirectory, "clipboard");
        string clipboardJson = Path.Combine(clipboardDir, "clipboard.json");
        bool hasPrimary = File.Exists(clipboardJson);
        bool hasBackup = File.Exists(clipboardJson + ".bak");
        if (!hasPrimary && !hasBackup)
        {
            return true;
        }

        byte[]? hmacKey = tryUseMigratedHmacKey ? TryLoadMigratedClipboardHmacKey(clipboardDir) : null;
        string normalizedStagedData = TrimTrailingSeparators(Path.GetFullPath(stagedDataDirectory));
        string normalizedTargetData = TrimTrailingSeparators(Path.GetFullPath(targetDataDirectory));

        return (!hasPrimary || TryRebaseSingleClipboardFile(clipboardJson, normalizedStagedData, normalizedTargetData, oldPrefixes, hmacKey)) &&
               (!hasBackup || TryRebaseSingleClipboardFile(clipboardJson + ".bak", normalizedStagedData, normalizedTargetData, oldPrefixes, hmacKey));
    }

    private static byte[]? TryLoadMigratedClipboardHmacKey(string clipboardDir)
    {
        try
        {
            string keyPath = Path.Combine(clipboardDir, "hmac-key.bin");
            if (!File.Exists(keyPath))
            {
                return null;
            }

            string plainBase64 = DpapiSecretProtector.UnprotectBase64ToUtf8(File.ReadAllText(keyPath, Encoding.UTF8));
            if (string.IsNullOrEmpty(plainBase64))
            {
                return null;
            }

            byte[] restored = Convert.FromBase64String(plainBase64);
            return restored.Length == 32 ? restored : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryRebaseSingleClipboardFile(
        string jsonPath,
        string normalizedStagedData,
        string normalizedTargetData,
        IReadOnlyList<string> oldPrefixes,
        byte[]? hmacKey)
    {
        try
        {
            string raw = File.ReadAllText(jsonPath, Encoding.UTF8);
            if (JsonNode.Parse(raw) is not JsonObject rootObj ||
                rootObj["items"] is not JsonArray itemsArr)
            {
                return false;
            }

            bool changed = false;
            List<string>? migratedPayloadFilesToDelete = null;
            foreach (JsonNode? node in itemsArr)
            {
                if (node is not JsonObject itemObj ||
                    itemObj["filePaths"] is not JsonArray fpArr ||
                    fpArr.Count == 0)
                {
                    continue;
                }

                bool itemChanged = false;
                var updatedPaths = new List<string>(fpArr.Count);
                for (int i = 0; i < fpArr.Count; i++)
                {
                    string? path = fpArr[i] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        updatedPaths.Add(string.Empty);
                        continue;
                    }

                    string? rebased = TryRebaseMigratedClipboardFilePath(path, normalizedStagedData, normalizedTargetData, oldPrefixes);
                    if (!string.IsNullOrWhiteSpace(rebased) && !string.Equals(rebased, path, StringComparison.Ordinal))
                    {
                        fpArr[i] = rebased;
                        updatedPaths.Add(rebased);
                        itemChanged = true;
                        changed = true;
                    }
                    else
                    {
                        updatedPaths.Add(path);
                    }
                }

                if (!itemChanged)
                {
                    continue;
                }

                List<string> nonEmpty = updatedPaths.Where(static x => x.Length > 0).ToList();
                if (nonEmpty.Count > 0)
                {
                    string? existingHash = itemObj["contentHash"] is JsonValue hv && hv.TryGetValue(out string? hs) ? hs : null;
                    if (existingHash?.StartsWith("files:h1:", StringComparison.Ordinal) == true && hmacKey is null)
                    {
                        return false;
                    }

                    bool useHmac = hmacKey is not null &&
                                   (string.IsNullOrEmpty(existingHash) || existingHash.StartsWith("files:h1:", StringComparison.Ordinal));
                    itemObj["contentHash"] = ClipboardContentHashing.ComputeFilesContentHash(nonEmpty, useHmac ? hmacKey : null);
                }

                string joinedPaths = string.Join(Environment.NewLine, nonEmpty);
                bool isSensitive = itemObj["isSensitive"] is JsonValue sv && sv.TryGetValue(out bool sb) && sb;
                string? payloadLeaf = itemObj["textPayloadFileName"] is JsonValue pv && pv.TryGetValue(out string? ps) ? ps : null;
                if (!string.IsNullOrWhiteSpace(payloadLeaf))
                {
                    itemObj["textContent"] = isSensitive
                        ? ClipboardStore.DpapiPayloadPrefix + DpapiSecretProtector.ProtectUtf8ToBase64(joinedPaths)
                        : joinedPaths;
                    itemObj["textPayloadFileName"] = null;
                    string safeLeaf = Path.GetFileName(payloadLeaf);
                    if (!string.IsNullOrWhiteSpace(safeLeaf) &&
                        Path.GetDirectoryName(jsonPath) is { Length: > 0 } clipboardDir)
                    {
                        migratedPayloadFilesToDelete ??= [];
                        migratedPayloadFilesToDelete.Add(Path.Combine(clipboardDir, "payloads", safeLeaf));
                    }
                }
                else if (itemObj["textContent"] is JsonValue tv && tv.TryGetValue(out string? existingText) &&
                         !string.IsNullOrEmpty(existingText))
                {
                    if (isSensitive || existingText.StartsWith(ClipboardStore.DpapiPayloadPrefix, StringComparison.Ordinal))
                    {
                        itemObj["textContent"] = ClipboardStore.DpapiPayloadPrefix +
                                                 DpapiSecretProtector.ProtectUtf8ToBase64(joinedPaths);
                    }
                    else
                    {
                        itemObj["textContent"] = joinedPaths;
                    }
                }
            }

            if (changed)
            {
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms))
                {
                    rootObj.WriteTo(writer);
                }

                WriteTextAtomically(jsonPath, Encoding.UTF8.GetString(ms.ToArray()));
                if (migratedPayloadFilesToDelete is not null)
                {
                    foreach (string stalePayloadPath in migratedPayloadFilesToDelete)
                    {
                        ClipboardStorageFileOps.TryDeleteFile(stalePayloadPath);
                    }
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryRebaseMigratedClipboardFilePath(
        string rawPath,
        string normalizedStagedData,
        string normalizedTargetData,
        IReadOnlyList<string> oldPrefixes)
    {
        string normalizedSlash = rawPath.Replace('\\', '/');
        const string droppedMarker = "/clipboard/dropped/";
        int idx = normalizedSlash.IndexOf(droppedMarker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string tail = normalizedSlash[(idx + droppedMarker.Length)..].TrimStart('/');
            if (tail.Length > 0 && !tail.Split('/').Any(static seg => seg is "." or ".."))
            {
                string tailNative = tail.Replace('/', Path.DirectorySeparatorChar);
                string stagedCandidate = Path.Combine(normalizedStagedData, "clipboard", "dropped", tailNative);
                if (File.Exists(stagedCandidate) || Directory.Exists(stagedCandidate))
                {
                    return Path.Combine(normalizedTargetData, "clipboard", "dropped", tailNative);
                }
            }
        }

        foreach (string oldPrefix in oldPrefixes)
        {
            string prefixSlash = oldPrefix.Replace('\\', '/');
            if (!prefixSlash.EndsWith('/'))
            {
                prefixSlash += "/";
            }

            if (normalizedSlash.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase))
            {
                string rel = normalizedSlash[prefixSlash.Length..].TrimStart('/');
                if (rel.Length > 0 && !rel.Split('/').Any(static seg => seg is "." or ".."))
                {
                    string relNative = rel.Replace('/', Path.DirectorySeparatorChar);
                    string stagedCandidate = Path.Combine(normalizedStagedData, relNative);
                    if (File.Exists(stagedCandidate) || Directory.Exists(stagedCandidate))
                    {
                        return Path.Combine(normalizedTargetData, relNative);
                    }
                }
            }
        }

        return null;
    }

    private static void WriteTextAtomically(string filePath, string updated)
    {
        string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, updated, Encoding.UTF8);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static bool RewriteJsonPathPrefixesIfPresent(
        string filePath,
        IReadOnlyList<string> oldPrefixes,
        string newPrefix)
    {
        if (!File.Exists(filePath))
        {
            return true;
        }

        try
        {
            string content = File.ReadAllText(filePath, Encoding.UTF8);
            string updated = RewriteJsonPathPrefixesContent(content, oldPrefixes, newPrefix);

            if (string.Equals(content, updated, StringComparison.Ordinal))
            {
                return true;
            }

            using JsonDocument _ = JsonDocument.Parse(updated);
            WriteTextAtomically(filePath, updated);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string RewriteJsonPathPrefixesContent(
        string content,
        IReadOnlyList<string> oldPrefixes,
        string newPrefix)
    {
        string updated = content;
        string escapedNew = EscapeJsonBackslashes(newPrefix);
        string slashNew = newPrefix.Replace('\\', '/');
        string defaultEncodedNew = System.Text.Json.JsonEncodedText.Encode(
            newPrefix,
            System.Text.Encodings.Web.JavaScriptEncoder.Default).ToString();
        string defaultEncodedSlashNew = System.Text.Json.JsonEncodedText.Encode(
            slashNew,
            System.Text.Encodings.Web.JavaScriptEncoder.Default).ToString();

        foreach (string oldPrefix in oldPrefixes)
        {
            string oldSlash = oldPrefix.Replace('\\', '/');
            // 1. Default System.Text.Json JavaScriptEncoder escaping (\uXXXX for non-ASCII & HTML chars).
            string defaultEncodedOld = System.Text.Json.JsonEncodedText.Encode(
                oldPrefix,
                System.Text.Encodings.Web.JavaScriptEncoder.Default).ToString();
            updated = updated.Replace(
                defaultEncodedOld,
                defaultEncodedNew,
                StringComparison.OrdinalIgnoreCase);

            string defaultEncodedSlashOld = System.Text.Json.JsonEncodedText.Encode(
                oldSlash,
                System.Text.Encodings.Web.JavaScriptEncoder.Default).ToString();
            updated = updated.Replace(
                defaultEncodedSlashOld,
                defaultEncodedSlashNew,
                StringComparison.OrdinalIgnoreCase);

            // 2. Raw Unicode escaped-backslash and forward-slash forms.
            updated = updated.Replace(
                EscapeJsonBackslashes(oldPrefix),
                escapedNew,
                StringComparison.OrdinalIgnoreCase);
            updated = updated.Replace(
                oldSlash,
                slashNew,
                StringComparison.OrdinalIgnoreCase);
        }

        return updated;
    }

    internal static void TryRetireMigratedLegacyLocalCacheDataDirectory(
        string legacyDataDir,
        string durableSettingsPath)
    {
        try
        {
            if (!File.Exists(durableSettingsPath))
            {
                return;
            }

            string? physicalDataDir = null;
            string legacySettingsPath = Path.Combine(legacyDataDir, "settings.json");
            if (File.Exists(legacySettingsPath) &&
                Win32Helper.TryGetFinalPath(legacySettingsPath, out string physicalSettingsPath) &&
                !string.IsNullOrWhiteSpace(physicalSettingsPath) &&
                IsLegacyLocalCachePath(physicalSettingsPath))
            {
                physicalDataDir = Path.GetDirectoryName(physicalSettingsPath);
            }
            else if (Directory.Exists(legacyDataDir) &&
                     Win32Helper.TryGetFinalPath(legacyDataDir, out string resolvedDataDir) &&
                     !string.IsNullOrWhiteSpace(resolvedDataDir) &&
                     IsLegacyLocalCachePath(resolvedDataDir))
            {
                physicalDataDir = resolvedDataDir;
            }

            if (string.IsNullOrWhiteSpace(physicalDataDir) ||
                !Directory.Exists(physicalDataDir) ||
                !IsLegacyLocalCachePath(physicalDataDir))
            {
                return;
            }

            string trimmedPhysicalDataDir = TrimTrailingSeparators(physicalDataDir);
            string? parentDir = Path.GetDirectoryName(trimmedPhysicalDataDir);
            if (string.IsNullOrWhiteSpace(parentDir))
            {
                return;
            }

            string retiredPath = Path.Combine(parentDir, "data.migrated-to-appdata");
            if (Directory.Exists(retiredPath))
            {
                retiredPath = Path.Combine(parentDir, $"data.migrated-to-appdata.{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            }

            Directory.Move(trimmedPhysicalDataDir, retiredPath);
        }
        catch
        {
            // Non-fatal: if an antivirus or shell handle holds LocalCache open,
            // leave it intact rather than failing startup.
        }
    }

    internal static bool IsLegacyLocalCachePath(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.Contains(@"\Packages\", StringComparison.OrdinalIgnoreCase) &&
        path.Contains(@"\LocalCache\", StringComparison.OrdinalIgnoreCase);

    private static string EscapeJsonBackslashes(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal);

    private static string EnsureTrailingBackslash(string path) =>
        TrimTrailingSeparators(path) + "\\";

    internal static string StageTemporaryDragExportCopy(
        string sourcePath,
        string categoryFolder)
    {
        DropStagingFileOps.TriggerThrottledStaleStagingCleanup();
        string resolvedSourcePath = Win32Helper.ResolveUnvirtualizedPhysicalPath(sourcePath);
        string stagingRoot = DropStagingFileOps.GetStagingRootDirectory();
        DropStagingFileOps.EnsureSafeStagingRootDirectory(stagingRoot);
        string stageDir = Win32Helper.ResolveUnvirtualizedPhysicalPath(
            Path.Combine(
                stagingRoot,
                categoryFolder,
                Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(stageDir);
        string stagedPath = Path.Combine(stageDir, Path.GetFileName(resolvedSourcePath));
        ClipboardStorageFileOps.CopyFileOverwrite(resolvedSourcePath, stagedPath);
        File.SetAttributes(stagedPath, FileAttributes.Normal);
        return Win32Helper.ResolveUnvirtualizedPhysicalPath(stagedPath);
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    internal static void TryDeleteFileQuietly(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
        }
    }

    internal static bool TryMirrorShortcutFileQuietly(string sourcePath, string destinationPath)
    {
        try
        {
            if (!File.Exists(sourcePath) || File.Exists(destinationPath))
            {
                return false;
            }

            File.Copy(sourcePath, destinationPath, overwrite: false);
            File.SetAttributes(destinationPath, FileAttributes.Normal);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
