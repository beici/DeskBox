using DeskBox.Contracts;

namespace DeskBox.Helpers;

/// <summary>Confirms editor drafts before the ordinary settings graph is flushed.</summary>
internal sealed class SettingsPendingSaveCoordinator
{
    private readonly HashSet<ISettingsPendingSaveParticipant> _participants = [];

    public void Register(ISettingsPendingSaveParticipant participant) => _participants.Add(participant);

    public async Task<bool> FlushAsync(Func<Task<bool>> flushSettings)
    {
        bool saved = true;
        foreach (ISettingsPendingSaveParticipant participant in _participants.ToArray())
        {
            // Continue after a refusal so other independent editors can still become durable.
            try { saved &= await participant.FlushPendingSavesAsync(); }
            catch { saved = false; }
        }
        return saved && await flushSettings();
    }
}
