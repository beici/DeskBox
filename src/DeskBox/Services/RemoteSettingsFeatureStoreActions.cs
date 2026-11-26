using DeskBox.Contracts;

namespace DeskBox.Services;

public sealed class RemoteSettingsFeatureStoreActions(SettingsIpcClient client) : ISettingsFeatureStoreActions
{
    public async Task<string> GetSnapshotAsync(string featureId)
    {
        (bool ok, string? payload, string? error) = await client.RequestAsync(
            SettingsIpcMethods.FeatureStoreGet, featureId);
        if (!ok || payload is null) throw new InvalidOperationException(error ?? "Feature settings snapshot unavailable.");
        return payload;
    }

    public async Task<bool> SaveSnapshotAsync(string featureId, string json)
    {
        (bool ok, _, _) = await client.RequestAsync(SettingsIpcMethods.FeatureStoreSave,
            SettingsIpcPayload.Encode(new SettingsIpcFeatureSnapshot(featureId, json),
                SettingsIpcJsonContext.Default.SettingsIpcFeatureSnapshot));
        return ok;
    }
}
