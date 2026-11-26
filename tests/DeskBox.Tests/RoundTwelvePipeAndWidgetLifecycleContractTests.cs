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
