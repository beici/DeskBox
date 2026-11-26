namespace DeskBox.Tests;

public sealed class WidgetCohesionExitZOrderContractTests
{
    [Fact]
    public void ExpandedLeaseRelease_RequestsCohesionExitNormalization()
    {
        string manager = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/WidgetManager.ZOrder.cs"));
        string release = SliceMethod(
            manager,
            "internal bool ReleaseExpandedWidgetLayer",
            "private bool HasActiveExpandedWidgetLayerLease");

        Assert.Contains(
            "QueueIdleWidgetZOrderNormalization(reason, TimeSpan.Zero, requirePeerOrderRestore: true)",
            release,
            StringComparison.Ordinal);
    }

    [Fact]
    public void CohesionExitNormalization_RunsEvenInDesktopPinnedModeWhileIdlePassesDoNot()
    {
        string manager = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/WidgetManager.ZOrder.cs"));

        string queue = SliceMethod(
            manager,
            "internal void QueueIdleWidgetZOrderNormalization",
            "// ── Interaction-leak watchdog");
        Assert.Contains("if (!requirePeerOrderRestore && WidgetLayerService.UsesDesktopPinnedMode())", queue, StringComparison.Ordinal);

        string normalize = SliceMethod(
            manager,
            "private bool NormalizeIdleWidgetZOrder",
            "private static IReadOnlyList<IDesktopWidgetWindow> GetWindowsInIdleHighestFirstOrder");
        int ordinaryPassBail = normalize.IndexOf("if (!requirePeerOrderRestore)", StringComparison.Ordinal);
        int peerApply = normalize.IndexOf("ApplyPeerOrderWithinCurrentBands", StringComparison.Ordinal);
        Assert.True(ordinaryPassBail >= 0 && peerApply > ordinaryPassBail,
            "only an explicit peer-repair obligation may reorder resting peers");
        Assert.DoesNotContain("ShouldNormalizeIdlePeerOrder", manager, StringComparison.Ordinal);
    }

    [Fact]
    public void CohesionExitNormalization_WaitsForSettledGeometryAndPreservesRequiredWork()
    {
        string manager = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/WidgetManager.ZOrder.cs"));
        string normalize = SliceMethod(
            manager,
            "private bool NormalizeIdleWidgetZOrder",
            "private static IReadOnlyList<IDesktopWidgetWindow> GetWindowsInIdleHighestFirstOrder");

        Assert.Contains(
            "if (candidates.Any(window => window.IsBoundsTransitionActive))",
            normalize,
            StringComparison.Ordinal);
        Assert.Contains(
            "requirePeerOrderRestore: requirePeerOrderRestore",
            normalize,
            StringComparison.Ordinal);
        Assert.Contains("requirePeerOrderRestore |= _idlePeerOrderRequest.RequiresPeerOrderRestore", manager);
        Assert.Contains("_idlePeerOrderRequest.Complete(generation)", manager);
        string collapse = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/WidgetWindowBase.Collapse.cs"));
        Assert.Contains("ResumePendingIdleWidgetZOrderNormalization()", collapse);
    }

    [Fact]
    public void CohesionExitNormalization_RemainsPeerOnlyReordering()
    {
        // The unconditional exit must not smuggle in any global re-bedding:
        // collapse exit is still a peer-order repair inside the existing band.
        string manager = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/WidgetManager.ZOrder.cs"));
        string normalize = SliceMethod(
            manager,
            "private bool NormalizeIdleWidgetZOrder",
            "private static IReadOnlyList<IDesktopWidgetWindow> GetWindowsInIdleHighestFirstOrder");

        Assert.Contains("ApplyPeerOrderWithinCurrentBands", normalize, StringComparison.Ordinal);
        Assert.Contains("(requirePeerOrderRestore || !window.IsRaisedAboveDesktopLayer)", normalize);
        string sessionGuard = normalize[..normalize.IndexOf(
            "List<IDesktopWidgetWindow> candidates", StringComparison.Ordinal)];
        Assert.DoesNotContain("if (_widgetsRaisedFromTray ||", sessionGuard);
        Assert.DoesNotContain("MoveToDesktopBottom", normalize, StringComparison.Ordinal);
        Assert.DoesNotContain("SetWindowToBottom", normalize, StringComparison.Ordinal);
    }

    private static string SliceMethod(string source, string startMarker, string endMarker)
    {
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        int end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return source[start..end];
    }
}
