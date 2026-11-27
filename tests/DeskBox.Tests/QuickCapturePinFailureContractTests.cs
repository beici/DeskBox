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

    [Fact]
    public void MarkdownTaskToggle_TransformsTheLatestCandidateAndKeepsExistingWriteSemantics()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/QuickCaptureService.cs"));
        string toggle = SliceMethod(
            source,
            "public async Task<QuickCaptureWriteResult> ToggleMarkdownTaskWithResultAsync(",
            "public async Task<int> SetAppearanceAsync(");

        int gate = toggle.IndexOf("await _gate.WaitAsync();", StringComparison.Ordinal);
        int load = toggle.IndexOf("await EnsureLoadedCoreAsync();", StringComparison.Ordinal);
        int snapshot = toggle.IndexOf("QuickCaptureStoreData candidate = Clone(_data!);", StringComparison.Ordinal);
        int transform = toggle.IndexOf(
            "_markdownDocumentService.TryToggleTask(item.Body, taskIndex, out string updatedBody)",
            StringComparison.Ordinal);
        int save = toggle.IndexOf("await SaveCandidateCoreAsync(candidate);", StringComparison.Ordinal);
        Assert.True(gate >= 0 && load > gate && snapshot > load && transform > snapshot && save > transform);
        Assert.Contains("candidate.Items.FirstOrDefault(entry =>", toggle, StringComparison.Ordinal);
        Assert.Contains("NormalizeContentFormat(item.ContentFormat) != TextContentFormat.Markdown", toggle, StringComparison.Ordinal);
        Assert.Contains("NormalizeBody(updatedBody, TextContentFormat.Markdown)", toggle, StringComparison.Ordinal);
        Assert.Contains("ExtractInlineMarkdownImagesAsync(", toggle, StringComparison.Ordinal);
        Assert.Contains("TruncateBody(normalizedBody, out bool wasTruncated)", toggle, StringComparison.Ordinal);
        Assert.Contains("QuickCaptureTagParser.MergeInlineTags(", toggle, StringComparison.Ordinal);
        Assert.Contains("TryDetectUrl(normalizedBody, out string? url)", toggle, StringComparison.Ordinal);
        Assert.Contains("new QuickCaptureWriteResult(true, wasTruncated, Clone(item))", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("item.ContentFormat =", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("item.AppearancePreset =", toggle, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownTaskToggle_PublishesTheViewOnlyAfterSuccessfulSave()
    {
        string serviceSource = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Services/QuickCaptureService.cs"));
        string commit = SliceMethod(
            serviceSource,
            "private async Task SaveCandidateCoreAsync(QuickCaptureStoreData candidate)",
            "private bool PruneExcessTombstonesCore(");
        int save = commit.IndexOf("await _store.SaveAsync(candidate);", StringComparison.Ordinal);
        int publish = commit.IndexOf("_data = candidate;", StringComparison.Ordinal);
        int notify = commit.IndexOf("Changed?.Invoke();", StringComparison.Ordinal);
        Assert.True(save >= 0 && publish > save && notify > publish);

        string viewSource = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/QuickCapturePopoutWindow.xaml.cs"));
        string handler = SliceMethod(
            viewSource,
            "private async void PopoutMarkdownView_TaskToggleRequested(",
            "private async void PopoutMarkdownView_AttachmentOpenRequested(");
        int result = handler.IndexOf("await _quickCaptureService.ToggleMarkdownTaskWithResultAsync(", StringComparison.Ordinal);
        int generation = handler.IndexOf("int generation = ++_markdownToggleGeneration;", StringComparison.Ordinal);
        int failure = handler.IndexOf("catch (Exception)", StringComparison.Ordinal);
        int resync = handler.IndexOf("await ResyncMarkdownToggleFailureAsync(generation);", StringComparison.Ordinal);
        int closedGuard = handler.IndexOf("if (_isClosed || generation != _markdownToggleGeneration)", StringComparison.Ordinal);
        int savedCheck = handler.IndexOf("if (res.Saved && res.Item is not null)", StringComparison.Ordinal);
        int publishView = handler.IndexOf("_item = res.Item;", StringComparison.Ordinal);
        int appearance = handler.IndexOf("_appearancePreset = res.Item.AppearancePreset;", StringComparison.Ordinal);
        int format = handler.IndexOf("_contentFormat = res.Item.ContentFormat;", StringComparison.Ordinal);
        int title = handler.IndexOf("ApplyLocalizedText();", StringComparison.Ordinal);
        int material = handler.IndexOf("ApplyMaterialSurface();", StringComparison.Ordinal);
        int attachments = handler.IndexOf("RefreshAttachments();", StringComparison.Ordinal);
        int refresh = handler.IndexOf("RefreshPresentation();", StringComparison.Ordinal);
        int helper = handler.IndexOf("private async Task ResyncMarkdownToggleFailureAsync(", StringComparison.Ordinal);
        int helperLoad = handler.IndexOf("await LoadItemAsync(initialLoad: false);", helper, StringComparison.Ordinal);
        int helperGuard = handler.IndexOf("if (!_isClosed && generation == _markdownToggleGeneration)", helper, StringComparison.Ordinal);
        int failureFeedback = handler.IndexOf("ShowSaveFailure();", helper, StringComparison.Ordinal);
        Assert.True(result >= 0 && generation >= 0 && result > generation && failure > result && resync > failure &&
                    closedGuard > resync && savedCheck > closedGuard && publishView > savedCheck &&
                    appearance > publishView && format > appearance && title > format &&
                    material > title && attachments > material && refresh > attachments &&
                    helper >= 0 && helperLoad > helper && helperGuard > helperLoad &&
                    failureFeedback > helperGuard);
        Assert.DoesNotContain("catch (Exception ex)", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("ex.Message", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("UpdateItemDetailsWithResultAsync(", handler, StringComparison.Ordinal);
    }

    private static string SliceMethod(string source, string startMarker, string endMarker)
    {
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        int end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not find method boundary: {startMarker}");
        return source[start..end];
    }
}
