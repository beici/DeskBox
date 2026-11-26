using DeskBox.Models;
using DeskBox.Services;

namespace DeskBox.Tests;

public sealed class QuickCapturePopoutCommitRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DeskBox.Tests", Guid.NewGuid().ToString("N"));
    private readonly QuickCaptureStore _store;
    private readonly QuickCaptureService _service;

    public QuickCapturePopoutCommitRegressionTests()
    {
        _store = new QuickCaptureStore(Path.Combine(_root, "quick-capture"));
        _service = new QuickCaptureService(_store);
    }

    [Fact]
    public async Task FailedCommit_RetainsSourcesAndRetryPublishesOneCompleteRecord()
    {
        await _service.AddItemAsync("existing note");
        string committedJson = await File.ReadAllTextAsync(_store.StorePath);
        string source = await WriteSourceAsync("staged-image.png");
        var draft = new QuickCaptureQuickJotDraft();
        DroppedFilePath[] files = [new(source, "staged-image.png", ForceManagedCopy: true)];

        // Read sharing permits the schema probe while rejecting both atomic
        // replacement and the storage layer's in-place write fallback.
        using (var locked = new FileStream(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CommitAsync(draft, "unique draft text", files));
            Assert.True(File.Exists(source));
            Assert.Equal(committedJson, await File.ReadAllTextAsync(_store.StorePath));
        }

        QuickCaptureWriteResult retry = await CommitAsync(draft, "unique draft text", files);
        Assert.True(retry.Saved);
        QuickCaptureItem saved = Assert.IsType<QuickCaptureItem>(retry.Item);
        Assert.Equal(draft.ItemId, saved.Id);
        Assert.Equal("unique draft text", saved.Body);
        TodoAttachment attachment = Assert.Single(saved.Attachments);
        Assert.True(attachment.IsManagedCopy);
        Assert.True(File.Exists(attachment.FilePath));
        Assert.True(File.Exists(source));
        Assert.Single(Directory.GetFiles(Path.Combine(_store.AttachmentDirectory, draft.ItemId)));

        QuickCaptureStoreData persisted = await new QuickCaptureStore(Path.GetDirectoryName(_store.StorePath)!).LoadAsync();
        Assert.Equal(2, persisted.Items.Count);
        QuickCaptureItem record = Assert.Single(persisted.Items, item => item.Id == draft.ItemId);
        Assert.Equal(saved.Body, record.Body);
        Assert.Single(record.Attachments);
    }

    [Fact]
    public async Task FailedMarkdownCommit_RetryReusesInlineImageImport()
    {
        await _service.AddItemAsync("existing note");
        var draft = new QuickCaptureQuickJotDraft();
        const string body = "retained image ![image](data:image/png;base64,AQIDBA==)";

        using (var locked = new FileStream(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => _service.CommitQuickJotAsync(
                draft, body, [], false, QuickCaptureAppearancePreset.Default, TextContentFormat.Markdown));
        }
        string imported = Assert.Single(Directory.GetFiles(Path.Combine(_store.AttachmentDirectory, draft.ItemId)));

        QuickCaptureWriteResult retry = await _service.CommitQuickJotAsync(
            draft, body, [], false, QuickCaptureAppearancePreset.Default, TextContentFormat.Markdown);
        Assert.True(retry.Saved);
        QuickCaptureItem saved = Assert.Single((await _store.LoadAsync()).Items, item => item.Id == draft.ItemId);
        TodoAttachment attachment = Assert.Single(saved.Attachments);
        Assert.Equal(imported, attachment.FilePath);
        Assert.Contains("attachment:" + attachment.Id, saved.Body, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(Path.Combine(_store.AttachmentDirectory, draft.ItemId)));
    }

    [Fact]
    public async Task FailedCommit_DoesNotPublishAbandonedDraftThroughReadsOrUnrelatedSave()
    {
        QuickCaptureItem existing = await _service.AddItemAsync("existing note");
        string source = await WriteSourceAsync("retained-source.txt");
        var draft = new QuickCaptureQuickJotDraft();
        DroppedFilePath[] files = [new(source, "retained-source.txt", ForceManagedCopy: true)];

        using (var locked = new FileStream(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CommitAsync(draft, "abandoned draft", files));
            QuickCaptureItem only = Assert.Single((await _service.GetDataAsync()).Items);
            Assert.Equal(existing.Id, only.Id);
            Assert.True(File.Exists(source));
        }

        await _service.AddItemAsync("unrelated successful edit");
        QuickCaptureStoreData persisted = await _store.LoadAsync();
        Assert.Equal(2, persisted.Items.Count);
        Assert.DoesNotContain(persisted.Items, item => item.Id == draft.ItemId || item.Body == "abandoned draft");
    }

    [Fact]
    public async Task FailedRevision_KeepsPreviouslyCommittedDraftUntilItsOwnRetrySucceeds()
    {
        var draft = new QuickCaptureQuickJotDraft();
        await CommitAsync(draft, "committed body", []);

        using (var locked = new FileStream(_store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => CommitAsync(draft, "failed revision", []));
            Assert.Equal("committed body", Assert.Single((await _service.GetDataAsync()).Items).Body);
        }

        await _service.AddItemAsync("unrelated successful edit");
        Assert.Equal("committed body", Assert.Single((await _store.LoadAsync()).Items, item => item.Id == draft.ItemId).Body);
        QuickCaptureWriteResult retry = await CommitAsync(draft, "retried body", []);
        Assert.True(retry.Saved);
        Assert.Equal("retried body", Assert.Single((await _store.LoadAsync()).Items, item => item.Id == draft.ItemId).Body);
    }

    [Fact]
    public async Task PartialImport_RetryReusesImportedCopyAndDoesNotPublishAttachmentOnlyNote()
    {
        await _service.AddItemAsync("existing note");
        string first = await WriteSourceAsync("first.txt");
        string missing = Path.Combine(_root, "second.txt");
        var draft = new QuickCaptureQuickJotDraft();
        DroppedFilePath[] files =
        [
            new(first, "first.txt", ForceManagedCopy: true),
            new(missing, "second.txt", ForceManagedCopy: true)
        ];

        await Assert.ThrowsAnyAsync<IOException>(() => CommitAsync(draft, "body with two files", files));
        Assert.Single((await _store.LoadAsync()).Items);
        Assert.True(File.Exists(first));
        string firstCopy = Assert.Single(Directory.GetFiles(Path.Combine(_store.AttachmentDirectory, draft.ItemId)));

        await File.WriteAllTextAsync(missing, "second payload");
        QuickCaptureWriteResult retry = await CommitAsync(draft, "body with two files", files);
        QuickCaptureItem saved = Assert.IsType<QuickCaptureItem>(retry.Item);
        Assert.Equal("body with two files", saved.Body);
        Assert.Equal(2, saved.Attachments.Count);
        Assert.Contains(saved.Attachments, attachment => attachment.FilePath == firstCopy);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_store.AttachmentDirectory, draft.ItemId)).Length);
    }

    [Fact]
    public async Task RepeatedCommit_UsesStableIdentityAndLatestAttachmentSelection()
    {
        var draft = new QuickCaptureQuickJotDraft();
        string first = await WriteSourceAsync("first.txt");
        string second = await WriteSourceAsync("second.txt");
        await CommitAsync(draft, "first body", [new(first, "first.txt", true), new(second, "second.txt", true)]);

        QuickCaptureWriteResult retry = await CommitAsync(draft, "edited body", [new(second, "second.txt", true)]);
        Assert.True(retry.Saved);
        QuickCaptureItem only = Assert.Single((await _store.LoadAsync()).Items);
        Assert.Equal(draft.ItemId, only.Id);
        Assert.Equal("edited body", only.Body);
        Assert.Equal("second.txt", Assert.Single(only.Attachments).DisplayName);
    }

    [Fact]
    public async Task MixedAttachments_CommitBodyAndStorageModesTogether()
    {
        var draft = new QuickCaptureQuickJotDraft();
        string linked = await WriteSourceAsync("linked.txt");
        string managed = await WriteSourceAsync("temporary.txt");
        QuickCaptureWriteResult result = await _service.CommitQuickJotAsync(
            draft, "complete body", [new(linked, "linked.txt", false), new(managed, "temporary.txt", true)],
            copyLinkedFiles: false, QuickCaptureAppearancePreset.Paper, TextContentFormat.Markdown);

        Assert.True(result.Saved);
        QuickCaptureItem saved = Assert.Single((await _store.LoadAsync()).Items);
        Assert.Equal("complete body", saved.Body);
        Assert.Equal(TextContentFormat.Markdown, saved.ContentFormat);
        Assert.Equal(QuickCaptureAppearancePreset.Paper, saved.AppearancePreset);
        Assert.Contains(saved.Attachments, attachment => !attachment.IsManagedCopy && attachment.FilePath == linked);
        Assert.Contains(saved.Attachments, attachment => attachment.IsManagedCopy && attachment.FilePath != managed);
    }

    [Fact]
    public async Task ConcurrentRetry_DoesNotDuplicateTheCreationIntent()
    {
        var draft = new QuickCaptureQuickJotDraft();
        QuickCaptureWriteResult[] results = await Task.WhenAll(
            CommitAsync(draft, "one note", []), CommitAsync(draft, "one note", []));
        Assert.All(results, result => Assert.True(result.Saved));
        Assert.Equal(results[0].Item!.Id, results[1].Item!.Id);
        Assert.Single((await _store.LoadAsync()).Items);
    }

    private Task<QuickCaptureWriteResult> CommitAsync(
        QuickCaptureQuickJotDraft draft, string body, IReadOnlyList<DroppedFilePath> files) =>
        _service.CommitQuickJotAsync(draft, body, files, copyLinkedFiles: false,
            QuickCaptureAppearancePreset.Default, TextContentFormat.PlainText);

    private async Task<string> WriteSourceAsync(string name)
    {
        string path = Path.Combine(_root, name);
        await File.WriteAllTextAsync(path, "attachment payload");
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
