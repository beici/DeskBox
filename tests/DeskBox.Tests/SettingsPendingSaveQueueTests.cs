using DeskBox.Contracts;
using DeskBox.Helpers;

namespace DeskBox.Tests;

public sealed class SettingsPendingSaveQueueTests
{
    [Fact]
    public async Task FlushWaitsForInflightDraftAndPreservesSubmissionOrder()
    {
        var entered = Signal();
        var release = Signal();
        var written = new List<int>();
        var queue = new PendingSettingsSaveQueue<int>(async value =>
        {
            if (value == 1) { entered.SetResult(true); await release.Task; }
            written.Add(value);
            return true;
        });
        _ = queue.Enqueue(1);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _ = queue.Enqueue(2);
        Task<bool> flush = queue.FlushAsync();
        Assert.False(flush.IsCompleted);
        release.SetResult(true);
        Assert.True(await flush.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([1, 2], written);
        Assert.False(queue.HasPendingChanges);
    }

    [Fact]
    public async Task FailureRetainsLatestDraftForExplicitRetry()
    {
        bool accepts = false;
        var written = new List<string>();
        var queue = new PendingSettingsSaveQueue<string>(value =>
        {
            written.Add(value);
            return Task.FromResult(accepts);
        });
        Assert.False(await queue.Enqueue("draft"));
        Assert.False(await queue.FlushAsync());
        Assert.True(queue.HasPendingChanges);
        accepts = true;
        Assert.True(await queue.FlushAsync());
        Assert.Equal(["draft", "draft", "draft"], written);
    }

    [Fact]
    public async Task OlderFailureIsNeverReplayedAfterNewerAcknowledgment()
    {
        var written = new List<int>();
        var queue = new PendingSettingsSaveQueue<int>(value =>
        {
            written.Add(value);
            return Task.FromResult(value == 2);
        });
        Assert.False(await queue.Enqueue(1));
        Assert.True(await queue.Enqueue(2));
        Assert.True(await queue.FlushAsync());
        Assert.Equal([1, 2], written);
    }

    [Fact]
    public async Task SaveAndDiagnosticExceptionsDoNotPoisonLaterDrafts()
    {
        var queue = new PendingSettingsSaveQueue<int>(value => value == 1
            ? Task.FromException<bool>(new IOException("disk unavailable"))
            : Task.FromResult(true), _ => throw new InvalidOperationException("diagnostic failure"));
        Assert.False(await queue.Enqueue(1));
        Assert.True(await queue.Enqueue(2));
        Assert.True(await queue.FlushAsync());
    }

    [Fact]
    public async Task CloseCoordinatorWaitsForParticipantsBeforeGraphFlush()
    {
        var acknowledgment = Signal();
        bool graphFlushed = false;
        var coordinator = new SettingsPendingSaveCoordinator();
        coordinator.Register(new Participant(() => acknowledgment.Task));
        Task<bool> close = coordinator.FlushAsync(() =>
        {
            graphFlushed = true;
            return Task.FromResult(true);
        });
        Assert.False(close.IsCompleted);
        Assert.False(graphFlushed);
        acknowledgment.SetResult(true);
        Assert.True(await close.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(graphFlushed);
    }

    [Fact]
    public async Task RefusalAndExceptionKeepCloseBlockedButOtherEditorsStillFlush()
    {
        bool accepts = false;
        int otherFlushes = 0;
        int graphFlushes = 0;
        var coordinator = new SettingsPendingSaveCoordinator();
        coordinator.Register(new Participant(() => accepts ? Task.FromResult(true)
            : Task.FromException<bool>(new IOException("refused"))));
        coordinator.Register(new Participant(() =>
        {
            otherFlushes++;
            return Task.FromResult(true);
        }));
        Task<bool> Graph() { graphFlushes++; return Task.FromResult(true); }
        Assert.False(await coordinator.FlushAsync(Graph));
        Assert.Equal(1, otherFlushes);
        Assert.Equal(0, graphFlushes);
        accepts = true;
        Assert.True(await coordinator.FlushAsync(Graph));
        Assert.Equal(2, otherFlushes);
        Assert.Equal(1, graphFlushes);
    }

    [Fact]
    public async Task GraphRefusalAlsoBlocksCloseAfterEditorsAcknowledge()
    {
        var coordinator = new SettingsPendingSaveCoordinator();
        coordinator.Register(new Participant(() => Task.FromResult(true)));
        Assert.False(await coordinator.FlushAsync(() => Task.FromResult(false)));
        Assert.True(await coordinator.FlushAsync(() => Task.FromResult(true)));
    }

    [Fact]
    public void SettingsHostRegistersDraftOwnersAndKeepsCloseBehindAsyncAcknowledgment()
    {
        string window = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/SettingsWindow.xaml.cs"));
        string sections = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/SettingsWindow.DeferredSections.cs"));
        string glance = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs"));
        Assert.Contains("_pendingSaveCoordinator.Register(_musicSettingsViewModel)", window);
        Assert.Contains("_pendingSaveCoordinator.Register(_backupSettingsViewModel)", window);
        Assert.Contains("_pendingSaveCoordinator.Register(participant)", sections);
        string closing = window[window.IndexOf("private async Task FlushAndCloseAsync()", StringComparison.Ordinal)..];
        int flushIndex = closing.IndexOf("await _pendingSaveCoordinator.FlushAsync", StringComparison.Ordinal);
        int closeIndex = closing.IndexOf("_allowRealClose = true", StringComparison.Ordinal);
        Assert.True(flushIndex >= 0);
        Assert.True(closeIndex >= 0);
        Assert.True(flushIndex < closeIndex);
        Assert.Contains("private async Task<bool> FlushPendingSavesCoreAsync()", glance);
        Assert.Contains("return await _saveQueue.FlushAsync()", glance);
        Assert.Contains("InstanceComboBox.SelectedItem = InstanceComboBox.Items.OfType<SelectionItem>()", glance);
    }

    private static TaskCompletionSource<bool> Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Participant(Func<Task<bool>> flush) : ISettingsPendingSaveParticipant
    {
        public Task<bool> FlushPendingSavesAsync() => flush();
    }
}
