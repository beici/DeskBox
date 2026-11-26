using DeskBox.Models;
using DeskBox.Services;

namespace DeskBox.Services.Studio;

/// <summary>
/// Immutable process-local input captured for one Studio commit attempt.
/// The snapshot deliberately carries the complete mutable session input so a
/// delayed receipt cannot acknowledge a newer session state.
/// </summary>
internal sealed record StudioCommitSnapshot(
    long Epoch,
    string? TargetWidgetId,
    string RevisionId,
    string BundleSha256,
    string ManifestJson,
    string? LogicJs,
    CustomWidgetLocaleCatalog? Locales,
    IReadOnlyDictionary<string, string>? Settings,
    IReadOnlyDictionary<string, string>? Secrets,
    WidgetChromeMode ChromeMode,
    bool SyncChromeMode,
    string? PendingAgentStageId,
    string BriefMarkdown,
    IReadOnlyList<StudioPersistedRevision> Revisions,
    IReadOnlyList<StudioChatMessage> ChatMessages,
    int AiRevisionCount);

/// <summary>
/// A single-use lease for the current Studio commit lifetime.
/// IsCurrent is evaluated against the owning controller at the time it is read.
/// </summary>
internal sealed class StudioCommitLease : IDisposable
{
    private readonly Func<bool> _isCurrent;
    private readonly Action _release;
    private int _disposed;

    internal StudioCommitLease(long epoch, Func<bool> isCurrent, Action release)
    {
        Epoch = epoch;
        _isCurrent = isCurrent ?? throw new ArgumentNullException(nameof(isCurrent));
        _release = release ?? throw new ArgumentNullException(nameof(release));
    }

    internal long Epoch { get; }

    internal bool IsCurrent => Volatile.Read(ref _disposed) == 0 && _isCurrent();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _release();
        }
    }
}
