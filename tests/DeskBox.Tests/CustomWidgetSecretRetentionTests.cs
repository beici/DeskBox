using System.Text.Json;
using DeskBox.Services;

namespace DeskBox.Tests;

public sealed class CustomWidgetSecretRetentionTests : IDisposable
{
    private const string UnavailableCipher = "not-a-valid-dpapi-cipher";
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "DeskBox.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("test-widget")]
    [InlineData("another-widget")]
    public void SetSecret_PreservesUnavailableCipherWhenSavingAnotherEntry(string targetWidget)
    {
        CustomWidgetSecretStore store = CreateStoreWithUnavailableCipher();
        Assert.Empty(store.GetSecret("test-widget", "unavailable"));
        Assert.Empty(store.GetSecretsForWidget("test-widget"));

        store.SetSecret(targetWidget, "available", "updated-value");

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.Equal(UnavailableCipher, saved.RootElement.GetProperty("widgets")
            .GetProperty("test-widget").GetProperty("unavailable").GetString());
        var reloaded = new CustomWidgetSecretStore(_tempRoot);
        Assert.Equal("updated-value", reloaded.GetSecret(targetWidget, "available"));
        Assert.Empty(reloaded.GetSecret("test-widget", "unavailable"));
    }

    [Fact]
    public void SetSecret_CanExplicitlyDeleteUnavailableCipher()
    {
        CustomWidgetSecretStore store = CreateStoreWithUnavailableCipher();

        store.SetSecret("test-widget", "unavailable", null);

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.False(saved.RootElement.GetProperty("widgets").TryGetProperty("test-widget", out _));
    }

    [Fact]
    public void SetSecret_CanExplicitlyReplaceUnavailableCipher()
    {
        CustomWidgetSecretStore store = CreateStoreWithUnavailableCipher();

        store.SetSecret("test-widget", "unavailable", "replacement-value");

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.NotEqual(UnavailableCipher, saved.RootElement.GetProperty("widgets")
            .GetProperty("test-widget").GetProperty("unavailable").GetString());
        Assert.Equal("replacement-value",
            new CustomWidgetSecretStore(_tempRoot).GetSecret("test-widget", "unavailable"));
    }

    private CustomWidgetSecretStore CreateStoreWithUnavailableCipher()
    {
        var store = new CustomWidgetSecretStore(_tempRoot);
        File.WriteAllText(store.FilePath, """
            {
              "version": 1,
              "widgets": {
                "test-widget": { "unavailable": "not-a-valid-dpapi-cipher" }
              }
            }
            """);
        return store;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
