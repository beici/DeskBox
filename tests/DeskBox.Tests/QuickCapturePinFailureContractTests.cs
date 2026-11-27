namespace DeskBox.Tests;

public sealed class QuickCapturePinFailureContractTests
{
    [Fact]
    public void PinMutations_AreSavedFromCandidateSnapshotsBeforePublication()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/QuickCaptureService.cs"));
        string single = SliceMethod(
            source,
            "public async Task<bool> SetPinnedAsync(string itemId, bool isPinned)",
            "public async Task<int> SetPinnedAsync(IEnumerable<string> itemIds, bool isPinned)");
        string batch = SliceMethod(
            source,
            "public async Task<int> SetPinnedAsync(IEnumerable<string> itemIds, bool isPinned)",
            "    /// Commits a Quick Jot");

        Assert.Contains("QuickCaptureStoreData candidate = Clone(_data!);", single, StringComparison.Ordinal);
        Assert.Contains("candidate.Items.FirstOrDefault(", single, StringComparison.Ordinal);
        Assert.Contains("await SaveCandidateCoreAsync(candidate);", single, StringComparison.Ordinal);
        Assert.Contains("QuickCaptureStoreData candidate = Clone(_data!);", batch, StringComparison.Ordinal);
        Assert.Contains("var targets = candidate.Items", batch, StringComparison.Ordinal);
        Assert.Contains("await SaveCandidateCoreAsync(candidate);", batch, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidateIsPublishedOnlyAfterStoreSaveSucceeds()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/QuickCaptureService.cs"));
        string commit = SliceMethod(
            source,
            "private async Task SaveCandidateCoreAsync(QuickCaptureStoreData candidate)",
            "private bool PruneExcessTombstonesCore(");

        int save = commit.IndexOf("await _store.SaveAsync(candidate);", StringComparison.Ordinal);
        int publish = commit.IndexOf("_data = candidate;", StringComparison.Ordinal);
        int notify = commit.IndexOf("Changed?.Invoke();", StringComparison.Ordinal);
        Assert.True(save >= 0 && publish > save && notify > publish);
        Assert.Contains("PruneExcessTombstonesCore(candidate, prunedTombstoneIds);", commit, StringComparison.Ordinal);
        Assert.Contains("_pendingPrunedTombstoneIds.UnionWith(prunedTombstoneIds);", commit, StringComparison.Ordinal);
    }

    private static string SliceMethod(string source, string startMarker, string endMarker)
    {
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        int end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not find method boundary: {startMarker}");
        return source[start..end];
    }
}
