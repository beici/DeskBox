namespace DeskBox.Contracts;

/// <summary>
/// Optional asynchronous persistence boundary for content whose pending
/// user edits must be durable before its view or owner is released.
/// </summary>
public interface IWidgetContentAsyncLifecycle
{
    bool HasPendingChanges { get; }

    Task<bool> FlushPendingChangesAsync();
}
