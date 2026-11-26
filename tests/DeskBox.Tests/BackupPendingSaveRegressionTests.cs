using System.Collections.Concurrent;
using DeskBox.Contracts;
using DeskBox.Features.Backup;

namespace DeskBox.Tests;

public sealed class BackupPendingSaveRegressionTests
{
    [Fact]
    public async Task WritesKeepCallOrderAndCarryFailedFieldsIntoLatestDraft()
    {
        var entered = Signal();
        var release = Signal();
        var calls = new List<BackupSettingsChange>();
        var fake = new SettingsStub
        {
            Apply = async change =>
            {
                calls.Add(change);
                if (calls.Count == 1)
                {
                    entered.SetResult(true);
                    await release.Task;
                    throw new IOException("first update refused");
                }
            }
        };
        using var editor = Create(fake);
        editor.Update(new(CloudServerUrl: "https://first.example/dav", CloudUsername: "kept"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        editor.Update(new(CloudServerUrl: "https://latest.example/dav"));
        Task<bool> flush = editor.FlushPendingSavesAsync();
        Assert.False(flush.IsCompleted);
        release.SetResult(true);
        Assert.True(await flush.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, calls.Count);
        Assert.Equal("https://first.example/dav", calls[0].CloudServerUrl);
        Assert.Equal("https://latest.example/dav", calls[1].CloudServerUrl);
        Assert.Equal("kept", calls[1].CloudUsername);
        Assert.Equal(1, fake.SaveCalls);
    }

    [Fact]
    public async Task DelayedOldUiAcknowledgmentCannotReplaceNewerEditing()
    {
        var callbacks = new ConcurrentQueue<Action>();
        var enteredSecond = Signal();
        var releaseSecond = Signal();
        int writes = 0;
        var fake = new SettingsStub
        {
            Apply = async _ =>
            {
                if (++writes == 2) { enteredSecond.SetResult(true); await releaseSecond.Task; }
            }
        };
        using var editor = new BackupSettingsViewModel(fake,
            action => { callbacks.Enqueue(action); return true; }, _ => { });
        editor.ServerUrl = "https://first.example/dav";
        await editor.PendingReads.WaitAsync(TimeSpan.FromSeconds(5));
        editor.ServerUrl = "https://latest.example/dav";
        await enteredSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));
        while (callbacks.TryDequeue(out Action? callback)) callback();
        Assert.Equal("https://latest.example/dav", editor.ServerUrl);
        releaseSecond.SetResult(true);
        Assert.True(await editor.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        while (callbacks.TryDequeue(out Action? callback)) callback();
        Assert.Equal("https://latest.example/dav", editor.ServerUrl);
    }

    [Fact]
    public async Task ClosingRetriesFailedDraftAndDiskSaveWithoutWaitingForNetworkReads()
    {
        var network = Signal();
        bool accepts = false;
        var fake = new SettingsStub
        {
            Apply = _ => accepts ? Task.CompletedTask : Task.FromException(new IOException("offline")),
            Credential = (_, _) => network.Task
        };
        using var editor = Create(fake);
        editor.Activate();
        editor.Update(new(CloudUsername: "draft"));
        Assert.False(await editor.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        accepts = true;
        fake.Save = () => Task.FromException(new IOException("disk full"));
        Assert.False(await editor.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(network.Task.IsCompleted);
        fake.Save = () => Task.CompletedTask;
        Assert.True(await editor.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("draft", fake.Snapshot.CloudUsername);
        network.SetResult(false);
        await editor.PendingReads.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static BackupSettingsViewModel Create(SettingsStub settings) =>
        new(settings, action => { action(); return true; }, _ => { });

    private static TaskCompletionSource<bool> Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class SettingsStub : IBackupSettings
    {
        private static readonly BackupEndpoint Endpoint = new("webdav", "https://initial.example/dav", "backups", "user");
        public BackupSettingsSnapshot Snapshot { get; private set; } = new(
            true, 1440, 7, string.Empty, @"C:\backup", @"C:\backup", false,
            Endpoint.Provider, Endpoint.ServerUrl, Endpoint.RemotePath, Endpoint.Username,
            false, false, false, 1440, 5, 0, 0, 0, Endpoint, true);
        public Func<BackupSettingsChange, Task> Apply { get; init; } = _ => Task.CompletedTask;
        public Func<Task> Save { get; set; } = () => Task.CompletedTask;
        public Func<BackupEndpoint, CancellationToken, Task<bool>> Credential { get; init; } =
            (_, _) => Task.FromResult(false);
        public int SaveCalls { get; private set; }
        public event Action<BackupUploadNotification>? UploadCompleted { add { } remove { } }
        public BackupSettingsSnapshot Read() => Snapshot;
        public void Update(BackupSettingsChange change) => throw new NotSupportedException();
        public async Task UpdateAsync(BackupSettingsChange change, CancellationToken cancellationToken = default)
        {
            await Apply(change);
            BackupEndpoint endpoint = Snapshot.Endpoint with
            {
                ServerUrl = change.CloudServerUrl ?? Snapshot.CloudServerUrl,
                Username = change.CloudUsername ?? Snapshot.CloudUsername
            };
            Snapshot = Snapshot with
            {
                CloudServerUrl = endpoint.ServerUrl, CloudUsername = endpoint.Username, Endpoint = endpoint
            };
        }
        public bool IsValidLocalDirectory(string path, out string? rejectionReasonKey)
        { rejectionReasonKey = null; return true; }
        public Task SaveAsync() { SaveCalls++; return Save(); }
        public Task<bool> HasCredentialAsync(BackupEndpoint endpoint, CancellationToken cancellationToken) =>
            Credential(endpoint, cancellationToken);
        public Task SaveCredentialAsync(BackupEndpoint endpoint, string secret, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public Task ProbeAsync(BackupEndpoint endpoint, string? secretOverride, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public Task<IReadOnlyList<BackupRemoteSnapshot>> ListAsync(BackupEndpoint endpoint, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BackupRemoteSnapshot>>([]);
    }
}
