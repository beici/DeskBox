using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskBox.Services;

internal enum SettingsLayoutPairTransactionPhase
{
    Prepared,
    Committed
}

internal sealed class SettingsLayoutPairFileState
{
    public bool Exists { get; set; }
    public string? Sha256 { get; set; }
}

internal sealed class SettingsLayoutPairTransactionJournal
{
    public int SchemaVersion { get; set; } = 1;
    public string TransactionId { get; set; } = string.Empty;
    public SettingsLayoutPairTransactionPhase Phase { get; set; }
    public SettingsLayoutPairFileState SettingsBeforePrimary { get; set; } = new();
    public SettingsLayoutPairFileState SettingsBeforeBackup { get; set; } = new();
    public SettingsLayoutPairFileState LayoutBeforePrimary { get; set; } = new();
    public SettingsLayoutPairFileState LayoutBeforeBackup { get; set; } = new();
    public SettingsLayoutPairFileState SettingsAfterPrimary { get; set; } = new();
    public SettingsLayoutPairFileState SettingsAfterBackup { get; set; } = new();
    public SettingsLayoutPairFileState LayoutAfterPrimary { get; set; } = new();
    public SettingsLayoutPairFileState LayoutAfterBackup { get; set; } = new();
}

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(SettingsLayoutPairTransactionJournal))]
internal sealed partial class SettingsLayoutPairTransactionJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Coordinates the durable settings.json and widget-layout.json pair. A
/// prepared journal restores the exact pre-commit primary/backup files; a
/// committed journal restores the exact post-commit pair. Both outcomes are
/// idempotent if the process stops during recovery.
/// </summary>
internal static class SettingsLayoutPairTransaction
{
    private const string JournalFileName = ".settings-layout-transaction.json";
    private const string SnapshotDirectoryName = ".settings-layout-transactions";
    private const int CurrentJournalSchemaVersion = 1;

    private sealed record StagedSnapshot(bool Exists, string? Sha256);

    private sealed class CommitRejectedException : Exception
    {
    }

    internal sealed class RecoveryPendingException : IOException
    {
        public RecoveryPendingException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    internal static async Task RecoverPendingAsync(string dataDirectory)
    {
        string journalPath = GetJournalPath(dataDirectory);
        if (!File.Exists(journalPath))
        {
            return;
        }

        SettingsLayoutPairTransactionJournal journal = await ReadJournalAsync(journalPath).ConfigureAwait(false);
        ValidateJournal(journal);
        string snapshotDirectory = GetSnapshotDirectory(dataDirectory, journal.TransactionId);
        ValidateSnapshotSet(snapshotDirectory, journal);

        bool useAfterState = journal.Phase == SettingsLayoutPairTransactionPhase.Committed;
        string settingsPath = Path.Combine(dataDirectory, "settings.json");
        string layoutPath = Path.Combine(dataDirectory, "widget-layout.json");
        try
        {
            await RestoreFileAsync(
                snapshotDirectory, settingsPath,
                useAfterState ? journal.SettingsAfterPrimary : journal.SettingsBeforePrimary,
                useAfterState ? "settings-after-primary.bin" : "settings-before-primary.bin").ConfigureAwait(false);
            await RestoreFileAsync(
                snapshotDirectory, ResilientJsonStore.GetBackupPath(settingsPath),
                useAfterState ? journal.SettingsAfterBackup : journal.SettingsBeforeBackup,
                useAfterState ? "settings-after-backup.bin" : "settings-before-backup.bin").ConfigureAwait(false);
            await RestoreFileAsync(
                snapshotDirectory, layoutPath,
                useAfterState ? journal.LayoutAfterPrimary : journal.LayoutBeforePrimary,
                useAfterState ? "layout-after-primary.bin" : "layout-before-primary.bin").ConfigureAwait(false);
            await RestoreFileAsync(
                snapshotDirectory, ResilientJsonStore.GetBackupPath(layoutPath),
                useAfterState ? journal.LayoutAfterBackup : journal.LayoutBeforeBackup,
                useAfterState ? "layout-after-backup.bin" : "layout-before-backup.bin").ConfigureAwait(false);

            File.Delete(journalPath);
            TryDeleteSnapshotDirectory(snapshotDirectory);
        }
        catch (Exception ex) when (ex is not RecoveryPendingException)
        {
            throw new RecoveryPendingException(
                "The settings/layout transaction could not be fully recovered; disk reads and writes must remain closed until recovery succeeds.",
                ex);
        }
    }

    internal static async Task<bool> CommitAsync(
        string dataDirectory,
        byte[] settingsPayload,
        bool writeSettings,
        byte[] layoutPayload,
        Func<Task<bool>> commitLayoutAsync,
        Func<Task> commitSettingsAsync,
        bool writeLayout = true)
    {
        ArgumentNullException.ThrowIfNull(settingsPayload);
        ArgumentNullException.ThrowIfNull(layoutPayload);
        ArgumentNullException.ThrowIfNull(commitLayoutAsync);
        ArgumentNullException.ThrowIfNull(commitSettingsAsync);

        await RecoverPendingAsync(dataDirectory).ConfigureAwait(false);

        string transactionId = Guid.NewGuid().ToString("N");
        string snapshotDirectory = GetSnapshotDirectory(dataDirectory, transactionId);
        Directory.CreateDirectory(snapshotDirectory);
        string settingsPath = Path.Combine(dataDirectory, "settings.json");
        string layoutPath = Path.Combine(dataDirectory, "widget-layout.json");
        string journalPath = GetJournalPath(dataDirectory);
        bool journalPublished = false;
        try
        {
            StagedSnapshot settingsBeforePrimary = await CaptureAsync(snapshotDirectory, settingsPath, "settings-before-primary.bin").ConfigureAwait(false);
            StagedSnapshot settingsBeforeBackup = await CaptureAsync(snapshotDirectory, ResilientJsonStore.GetBackupPath(settingsPath), "settings-before-backup.bin").ConfigureAwait(false);
            StagedSnapshot layoutBeforePrimary = await CaptureAsync(snapshotDirectory, layoutPath, "layout-before-primary.bin").ConfigureAwait(false);
            StagedSnapshot layoutBeforeBackup = await CaptureAsync(snapshotDirectory, ResilientJsonStore.GetBackupPath(layoutPath), "layout-before-backup.bin").ConfigureAwait(false);

            StagedSnapshot settingsAfterPrimary = writeSettings
                ? await WriteSnapshotAsync(snapshotDirectory, "settings-after-primary.bin", settingsPayload).ConfigureAwait(false)
                : await CopySnapshotAsync(snapshotDirectory, settingsBeforePrimary, "settings-before-primary.bin", "settings-after-primary.bin").ConfigureAwait(false);
            StagedSnapshot settingsAfterBackup = writeSettings && settingsBeforePrimary.Exists
                ? await CopySnapshotAsync(snapshotDirectory, settingsBeforePrimary, "settings-before-primary.bin", "settings-after-backup.bin").ConfigureAwait(false)
                : await CopySnapshotAsync(snapshotDirectory, settingsBeforeBackup, "settings-before-backup.bin", "settings-after-backup.bin").ConfigureAwait(false);
            StagedSnapshot layoutAfterPrimary = writeLayout
                ? await WriteSnapshotAsync(snapshotDirectory, "layout-after-primary.bin", layoutPayload).ConfigureAwait(false)
                : await CopySnapshotAsync(snapshotDirectory, layoutBeforePrimary, "layout-before-primary.bin", "layout-after-primary.bin").ConfigureAwait(false);
            StagedSnapshot layoutAfterBackup = writeLayout
                ? (layoutBeforePrimary.Exists
                    ? await CopySnapshotAsync(snapshotDirectory, layoutBeforePrimary, "layout-before-primary.bin", "layout-after-backup.bin").ConfigureAwait(false)
                    : await CopySnapshotAsync(snapshotDirectory, layoutBeforeBackup, "layout-before-backup.bin", "layout-after-backup.bin").ConfigureAwait(false))
                : await CopySnapshotAsync(snapshotDirectory, layoutBeforeBackup, "layout-before-backup.bin", "layout-after-backup.bin").ConfigureAwait(false);

            var journal = new SettingsLayoutPairTransactionJournal
            {
                TransactionId = transactionId,
                Phase = SettingsLayoutPairTransactionPhase.Prepared,
                SettingsBeforePrimary = ToState(settingsBeforePrimary),
                SettingsBeforeBackup = ToState(settingsBeforeBackup),
                LayoutBeforePrimary = ToState(layoutBeforePrimary),
                LayoutBeforeBackup = ToState(layoutBeforeBackup),
                SettingsAfterPrimary = ToState(settingsAfterPrimary),
                SettingsAfterBackup = ToState(settingsAfterBackup),
                LayoutAfterPrimary = ToState(layoutAfterPrimary),
                LayoutAfterBackup = ToState(layoutAfterBackup)
            };
            await WriteJournalAsync(journalPath, journal).ConfigureAwait(false);
            journalPublished = true;

            try
            {
                if (writeLayout && !await commitLayoutAsync().ConfigureAwait(false))
                {
                    throw new CommitRejectedException();
                }

                if (writeSettings)
                {
                    await commitSettingsAsync().ConfigureAwait(false);
                }

                journal.Phase = SettingsLayoutPairTransactionPhase.Committed;
                await WriteJournalAsync(journalPath, journal).ConfigureAwait(false);
            }
            catch (Exception commitException)
            {
                if (IsCommittedJournalOnDisk(journalPath, transactionId))
                {
                    TryFinalizeCommitted(journalPath, transactionId, snapshotDirectory);
                    return true;
                }

                try
                {
                    await RecoverPendingAsync(dataDirectory).ConfigureAwait(false);
                }
                catch (Exception recoveryException)
                {
                    throw new RecoveryPendingException(
                        "The settings/layout save failed and its prepared journal could not restore the prior file pair.",
                        new AggregateException(commitException, recoveryException));
                }

                if (commitException is CommitRejectedException)
                {
                    return false;
                }

                throw;
            }

            TryFinalizeCommitted(journalPath, transactionId, snapshotDirectory);
            return true;
        }
        catch
        {
            if (!journalPublished)
            {
                TryDeleteSnapshotDirectory(snapshotDirectory);
            }

            throw;
        }
    }

    private static SettingsLayoutPairFileState ToState(StagedSnapshot snapshot) =>
        new() { Exists = snapshot.Exists, Sha256 = snapshot.Sha256 };

    private static async Task<StagedSnapshot> CaptureAsync(string directory, string sourcePath, string snapshotName)
    {
        if (!File.Exists(sourcePath))
        {
            return new StagedSnapshot(false, null);
        }

        string target = Path.Combine(directory, snapshotName);
        await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await source.CopyToAsync(destination).ConfigureAwait(false);
            await destination.FlushAsync().ConfigureAwait(false);
            destination.Flush(flushToDisk: true);
        }

        return new StagedSnapshot(true, await ComputeSha256Async(target).ConfigureAwait(false));
    }

    private static async Task<StagedSnapshot> WriteSnapshotAsync(string directory, string snapshotName, byte[] payload)
    {
        string target = Path.Combine(directory, snapshotName);
        await using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await stream.WriteAsync(payload).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        return new StagedSnapshot(true, await ComputeSha256Async(target).ConfigureAwait(false));
    }

    private static async Task<StagedSnapshot> CopySnapshotAsync(
        string directory, StagedSnapshot source, string sourceName, string targetName)
    {
        if (!source.Exists)
        {
            return new StagedSnapshot(false, null);
        }

        string sourcePath = Path.Combine(directory, sourceName);
        string targetPath = Path.Combine(directory, targetName);
        await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await input.CopyToAsync(output).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }

        return new StagedSnapshot(true, await ComputeSha256Async(targetPath).ConfigureAwait(false));
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
    }

    private static async Task<SettingsLayoutPairTransactionJournal> ReadJournalAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        SettingsLayoutPairTransactionJournal? journal = await JsonSerializer.DeserializeAsync(
            stream, SettingsLayoutPairTransactionJsonContext.Default.SettingsLayoutPairTransactionJournal).ConfigureAwait(false);
        return journal ?? throw new InvalidDataException("Settings/layout transaction journal is empty.");
    }

    private static void ValidateJournal(SettingsLayoutPairTransactionJournal journal)
    {
        if (journal.SchemaVersion != CurrentJournalSchemaVersion ||
            !Guid.TryParseExact(journal.TransactionId, "N", out _) ||
            journal.Phase is not (SettingsLayoutPairTransactionPhase.Prepared or SettingsLayoutPairTransactionPhase.Committed))
        {
            throw new InvalidDataException("Settings/layout transaction journal has an unsupported schema or invalid state.");
        }

        ValidateState(journal.SettingsBeforePrimary);
        ValidateState(journal.SettingsBeforeBackup);
        ValidateState(journal.LayoutBeforePrimary);
        ValidateState(journal.LayoutBeforeBackup);
        ValidateState(journal.SettingsAfterPrimary);
        ValidateState(journal.SettingsAfterBackup);
        ValidateState(journal.LayoutAfterPrimary);
        ValidateState(journal.LayoutAfterBackup);
    }

    private static void ValidateState(SettingsLayoutPairFileState state)
    {
        if (state.Exists != !string.IsNullOrWhiteSpace(state.Sha256) ||
            (state.Exists && (state.Sha256!.Length != 64 || !state.Sha256.All(Uri.IsHexDigit))))
        {
            throw new InvalidDataException("Settings/layout transaction journal contains an invalid snapshot reference.");
        }
    }

    private static void ValidateSnapshotSet(string directory, SettingsLayoutPairTransactionJournal journal)
    {
        if (!Directory.Exists(directory))
        {
            throw new InvalidDataException("The settings/layout transaction snapshot directory is missing.");
        }

        ValidateSnapshot(directory, journal.SettingsBeforePrimary, "settings-before-primary.bin");
        ValidateSnapshot(directory, journal.SettingsBeforeBackup, "settings-before-backup.bin");
        ValidateSnapshot(directory, journal.LayoutBeforePrimary, "layout-before-primary.bin");
        ValidateSnapshot(directory, journal.LayoutBeforeBackup, "layout-before-backup.bin");
        ValidateSnapshot(directory, journal.SettingsAfterPrimary, "settings-after-primary.bin");
        ValidateSnapshot(directory, journal.SettingsAfterBackup, "settings-after-backup.bin");
        ValidateSnapshot(directory, journal.LayoutAfterPrimary, "layout-after-primary.bin");
        ValidateSnapshot(directory, journal.LayoutAfterBackup, "layout-after-backup.bin");
    }

    private static void ValidateSnapshot(string directory, SettingsLayoutPairFileState state, string name)
    {
        string path = Path.Combine(directory, name);
        if (!state.Exists)
        {
            if (File.Exists(path))
            {
                throw new InvalidDataException("Settings/layout transaction journal disagrees with its snapshot set.");
            }

            return;
        }

        if (!File.Exists(path))
        {
            throw new InvalidDataException("A required settings/layout transaction snapshot is missing.");
        }

        string actualHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        byte[] actual = Convert.FromHexString(actualHash);
        byte[] expected = Convert.FromHexString(state.Sha256!);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            throw new InvalidDataException("A settings/layout transaction snapshot failed its integrity check.");
        }
    }

    private static async Task RestoreFileAsync(
        string snapshotDirectory, string destinationPath, SettingsLayoutPairFileState state, string snapshotName)
    {
        if (!state.Exists)
        {
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }

            return;
        }

        string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".recover.tmp";
        try
        {
            await using (var source = new FileStream(Path.Combine(snapshotDirectory, snapshotName), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(destination).ConfigureAwait(false);
                await destination.FlushAsync().ConfigureAwait(false);
                destination.Flush(flushToDisk: true);
            }

            if (File.Exists(destinationPath))
            {
                File.Replace(tempPath, destinationPath, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, destinationPath);
            }
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static async Task WriteJournalAsync(string journalPath, SettingsLayoutPairTransactionJournal journal)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journalPath)!);
        string tempPath = journalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(
                    stream, journal, SettingsLayoutPairTransactionJsonContext.Default.SettingsLayoutPairTransactionJournal).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(journalPath))
            {
                File.Replace(tempPath, journalPath, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, journalPath);
            }
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static bool IsCommittedJournalOnDisk(string journalPath, string transactionId)
    {
        try
        {
            SettingsLayoutPairTransactionJournal journal = ReadJournalAsync(journalPath).GetAwaiter().GetResult();
            return journal.TransactionId == transactionId && journal.Phase == SettingsLayoutPairTransactionPhase.Committed;
        }
        catch
        {
            return false;
        }
    }

    private static void TryFinalizeCommitted(string journalPath, string transactionId, string snapshotDirectory)
    {
        try
        {
            SettingsLayoutPairTransactionJournal journal = ReadJournalAsync(journalPath).GetAwaiter().GetResult();
            if (journal.TransactionId == transactionId && journal.Phase == SettingsLayoutPairTransactionPhase.Committed)
            {
                File.Delete(journalPath);
                TryDeleteSnapshotDirectory(snapshotDirectory);
            }
        }
        catch (Exception ex)
        {
            App.Log("[SettingsService] Committed settings/layout journal cleanup deferred: " + ex.Message);
        }
    }

    private static void TryDeleteSnapshotDirectory(string path)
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
            App.Log("[SettingsService] Settings/layout snapshot cleanup deferred: " + ex.Message);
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

    private static string GetJournalPath(string dataDirectory) => Path.Combine(dataDirectory, JournalFileName);

    private static string GetSnapshotDirectory(string dataDirectory, string transactionId)
    {
        if (!Guid.TryParseExact(transactionId, "N", out _))
        {
            throw new InvalidDataException("Settings/layout transaction id is invalid.");
        }

        return Path.Combine(dataDirectory, SnapshotDirectoryName, transactionId);
    }
}
