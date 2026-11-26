namespace DeskBox.Contracts;

/// <summary>Feature settings use the main process as their only durable writer.</summary>
public interface ISettingsFeatureStoreActions
{
    Task<string> GetSnapshotAsync(string featureId);
    Task<bool> SaveSnapshotAsync(string featureId, string json);
}
