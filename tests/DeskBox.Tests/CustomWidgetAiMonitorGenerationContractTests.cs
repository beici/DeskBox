namespace DeskBox.Tests;

public sealed class CustomWidgetAiMonitorGenerationContractTests
{
    [Fact]
    public void Refresh_DropsStaleGenerationAfterCloudTasksAndBeforePublish()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/AiMonitor/CustomWidgetAiMonitorModelsAndStore.cs"));

        int whenAll = source.IndexOf(
            "CustomWidgetAiProviderSnapshot[] cloudResults = await Task.WhenAll(cloudTasks);",
            StringComparison.Ordinal);
        int firstGuard = source.IndexOf(
            "if (Interlocked.Read(ref _configMutationGeneration) != startGen)",
            whenAll,
            StringComparison.Ordinal);
        int latest = source.IndexOf("_latest = snapshot;", StringComparison.Ordinal);
        int publish = source.IndexOf("SnapshotUpdated?.Invoke(snapshot);", latest, StringComparison.Ordinal);
        int publishLock = source.LastIndexOf("lock (_configMutationLock)", latest, StringComparison.Ordinal);
        int ledger = source.IndexOf("CustomWidgetAiWalletLedger.Shared.RecordObservation(", publishLock, StringComparison.Ordinal);
        int flush = source.IndexOf("CustomWidgetAiWalletLedger.Shared.FlushIfDirty();", ledger, StringComparison.Ordinal);

        Assert.True(whenAll >= 0);
        Assert.True(firstGuard > whenAll);
        Assert.True(publishLock >= 0 && publishLock < ledger);
        Assert.True(ledger > publishLock && flush > ledger);
        Assert.True(publish > latest);
        Assert.Contains("private readonly object _configMutationLock = new();", source, StringComparison.Ordinal);

        int callback = source.IndexOf("EventHandler onConfigChanged", StringComparison.Ordinal);
        int callbackLock = source.IndexOf("lock (_configMutationLock)", callback, StringComparison.Ordinal);
        int callbackIncrement = source.IndexOf(
            "Interlocked.Increment(ref _configMutationGeneration);",
            callbackLock,
            StringComparison.Ordinal);
        Assert.True(callback >= 0 && callbackLock > callback && callbackIncrement > callbackLock);
    }
}
