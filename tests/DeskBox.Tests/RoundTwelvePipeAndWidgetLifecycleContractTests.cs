namespace DeskBox.Tests;

public sealed class RoundTwelvePipeAndWidgetLifecycleContractTests
{
    [Fact]
    public void SettingsIpc_AcceptFailureReleasesUntransferredPipeResources()
    {
        string source = File.ReadAllText(TestPaths.FromRepository("src/DeskBox/Services/SettingsIpcServer.cs"));
        Assert.Contains("pendingHandle = null; // Ownership transferred to the stream.", source, StringComparison.Ordinal);
        Assert.Contains("await DisposePendingPipeAsync(stream, pendingHandle);", source, StringComparison.Ordinal);
        Assert.Contains("pendingHandle?.Dispose();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsIpc_AcquiresDispatchCapacityBeforeSchedulingWorker()
    {
        string source = File.ReadAllText(TestPaths.FromRepository("src/DeskBox/Services/SettingsIpcServer.cs"));
        int serveLoop = source.IndexOf("private async Task ServeConnectionAsync", StringComparison.Ordinal);
        int workerSchedule = serveLoop >= 0
            ? source.IndexOf("_ = Task.Run(async () =>", serveLoop, StringComparison.Ordinal)
            : -1;
        int capacityAdmission = workerSchedule > serveLoop
            ? source.LastIndexOf("await _dispatchGate.WaitAsync(_cts.Token);", workerSchedule, StringComparison.Ordinal)
            : -1;
        int dispatchHelper = workerSchedule >= 0
            ? source.IndexOf("private async Task RunBoundedDispatchAsync(", workerSchedule, StringComparison.Ordinal)
            : -1;
        int orderedGateAdmission = dispatchHelper >= 0
            ? source.IndexOf("await _dispatchGate.WaitAsync(_cts.Token).ConfigureAwait(false);", dispatchHelper, StringComparison.Ordinal)
            : -1;
        int sharedDispatch = orderedGateAdmission >= 0
            ? source.IndexOf("await RunDispatchWithAcquiredSlotAsync(envelope, origin)", orderedGateAdmission, StringComparison.Ordinal)
            : -1;

        Assert.True(serveLoop >= 0 && capacityAdmission > serveLoop && capacityAdmission < workerSchedule);
        Assert.True(workerSchedule >= 0 && dispatchHelper > workerSchedule);
        Assert.True(orderedGateAdmission > dispatchHelper && sharedDispatch > orderedGateAdmission);
        Assert.Contains("RunDispatchWithAcquiredSlotAsync(envelope, stream)", source, StringComparison.Ordinal);
        Assert.Contains("Concurrent dispatch failed for {envelope.Method}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TodoRefresh_SnapshotsMutableCollectionsBeforeTheirLoops()
    {
        string source = File.ReadAllText(TestPaths.FromRepository("src/DeskBox/Services/WidgetManager.FeatureWidgets.cs"));
        int windows = source.IndexOf("ContentWidgetWindow[] windows = _contentWidgets.Values.Distinct().ToArray();", StringComparison.Ordinal);
        int activeRefresh = source.IndexOf("await activeTodo.RefreshAsync();", windows, StringComparison.Ordinal);
        int cached = source.IndexOf("Contracts.IWidgetContent[] cachedContents = window.CachedGroupContents.ToArray();", StringComparison.Ordinal);
        int cachedLoop = source.IndexOf("foreach (Contracts.IWidgetContent cached in cachedContents)", cached, StringComparison.Ordinal);
        Assert.True(windows >= 0 && activeRefresh > windows);
        Assert.True(cached >= 0 && cachedLoop > cached);
    }
}
