namespace DeskBox.Helpers;

/// <summary>Serializes immutable drafts and retains the latest draft until its save is acknowledged.</summary>
internal sealed class PendingSettingsSaveQueue<T>(Func<T, Task<bool>> save, Action<Exception>? reportError = null)
{
    private readonly object _gate = new();
    private Task<bool> _tail = Task.FromResult(true);
    private T _latest = default!;
    private long _revision;
    private long _acknowledgedRevision;

    public bool HasPendingChanges
    {
        get { lock (_gate) return _revision != _acknowledgedRevision; }
    }

    public Task PendingSaves
    {
        get { lock (_gate) return _tail; }
    }

    public Task<bool> Enqueue(T snapshot)
    {
        lock (_gate)
        {
            _latest = snapshot;
            return AppendLocked(snapshot, ++_revision);
        }
    }

    public async Task<bool> FlushAsync()
    {
        while (true)
        {
            Task<bool> pending;
            lock (_gate) pending = _tail;
            await pending.ConfigureAwait(false);
            lock (_gate)
            {
                if (!ReferenceEquals(pending, _tail)) continue;
                if (_revision == _acknowledgedRevision) return true;
                pending = AppendLocked(_latest, _revision);
            }

            if (!await pending.ConfigureAwait(false)) return false;
        }
    }

    private Task<bool> AppendLocked(T snapshot, long revision)
    {
        Task<bool> previous = _tail;
        // Link on the caller before scheduling so worker scheduling cannot reorder writes.
        return _tail = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            bool saved;
            try { saved = await save(snapshot).ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Diagnostics must not fault the tail and prevent later drafts from retrying.
                try { reportError?.Invoke(ex); }
                catch { }
                saved = false;
            }
            if (saved)
            {
                lock (_gate) _acknowledgedRevision = revision;
            }
            return saved;
        });
    }
}
