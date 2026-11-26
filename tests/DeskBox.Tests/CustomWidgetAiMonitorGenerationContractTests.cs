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
        int publishGuard = source.LastIndexOf(
            "if (Interlocked.Read(ref _configMutationGeneration) != startGen)",
            latest,
            StringComparison.Ordinal);
        int eventGuard = source.LastIndexOf(
            "if (Interlocked.Read(ref _configMutationGeneration) == startGen)",
            publish,
            StringComparison.Ordinal);

        Assert.True(whenAll >= 0);
        Assert.True(firstGuard > whenAll);
        Assert.True(publishGuard >= 0 && publishGuard < latest);
        Assert.True(publish > latest && eventGuard > latest && eventGuard < publish);
        Assert.True(source.IndexOf(
            "CustomWidgetAiWalletLedger.Shared.FlushIfDirty();",
            firstGuard,
            StringComparison.Ordinal) > firstGuard);
    }
}
