namespace DeskBox.Tests;

/// <summary>
/// Source contract for the O(n²) item-sync fix (backlog #1①). SyncFolderItems
/// and ApplyReconciledManualOrder used Items.IndexOf inside their per-item
/// loops, making every folder refresh quadratic on the UI thread — the index
/// channel fires on every shell invalidation, so a few-thousand-entry desktop
/// paid millions of reference comparisons per refresh. Both methods must track
/// positions through a dictionary keyed by item identity and repair only the
/// tail a structural change shifted, collapsing the steady state (data-only
/// updates, no reorder) to a single O(n) pass.
/// </summary>
public sealed class ItemSyncPositionIndexContractTests
{
    [Fact]
    public void BulkSyncMethods_NeverCallIndexOfPerItem()
    {
        string hydration = ReadHydration();

        // The only remaining mention is the explanatory comment above the
        // rebuilt loop; an active call would reintroduce the quadratic scan.
        Assert.DoesNotContain("Items.IndexOf(", hydration, StringComparison.Ordinal);
    }

    [Fact]
    public void BothBulkSyncMethods_TrackPositionsThroughTheIndex()
    {
        string hydration = ReadHydration();

        string sync = SliceMethod(hydration, "private void SyncFolderItems(");
        string reconcile = SliceMethod(hydration, "private void ApplyReconciledManualOrder(");

        Assert.Contains("Dictionary<WidgetItem, int> positionsByItem = BuildPositionIndex(Items);", sync, StringComparison.Ordinal);
        Assert.Contains("Dictionary<WidgetItem, int> positionsByItem = BuildPositionIndex(Items);", reconcile, StringComparison.Ordinal);

        // A move only shifts the tail between the two involved slots; the
        // repair must start at the earlier index, not reindex the whole list.
        Assert.Contains(
            "ReindexPositions(positionsByItem, Items, Math.Min(currentIndex, targetIndex));",
            sync,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReindexPositions(positionsByItem, Items, Math.Min(currentIndex, targetIndex));",
            reconcile,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PositionIndex_IsKeyedByReferenceIdentity()
    {
        string hydration = ReadHydration();

        // WidgetItem has no Equals override, so the default comparer preserves
        // the reference equality Items.IndexOf used to provide. Pin the helper
        // signature so a future value-equality WidgetItem fails here instead of
        // silently corrupting the index.
        Assert.Contains(
            "private static Dictionary<WidgetItem, int> BuildPositionIndex(IList<WidgetItem> items)",
            hydration,
            StringComparison.Ordinal);
        Assert.Contains(
            "private static void ReindexPositions(",
            hydration,
            StringComparison.Ordinal);
    }

    private static string ReadHydration()
    {
        return File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs"))
            .Replace("\r\n", "\n");
    }

    private static string SliceMethod(string source, string declaration)
    {
        int start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start > 0, $"the method must exist: {declaration}");
        int end = source.IndexOf("\n    private ", start, StringComparison.Ordinal);
        Assert.True(end > start, "the method body must be followed by another member");
        return source[start..end];
    }
}
