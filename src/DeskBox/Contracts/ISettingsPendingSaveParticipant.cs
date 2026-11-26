namespace DeskBox.Contracts;

/// <summary>A settings editor whose latest draft must be durable before normal host closure.</summary>
public interface ISettingsPendingSaveParticipant
{
    Task<bool> FlushPendingSavesAsync();
}
