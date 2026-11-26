using System.Security.Cryptography;
using System.Text.Json;
using DeskBox.Services;

namespace DeskBox.Tests;

public sealed class CustomWidgetSecretCommitRegressionTests : IDisposable
{
    private const string WidgetId = "test-widget";
    private const string UnavailableCipher = "not-a-valid-dpapi-cipher";
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(), "DeskBox.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("updated-value")]
    [InlineData(null)]
    public void SetSecretStrict_WhenReplacementIsBlocked_PreservesCommittedStateAndCanRetry(
        string? nextValue)
    {
        CustomWidgetSecretStore store = CreateStore();
        store.SetSecretStrict(WidgetId, "existing", "original-value");
        byte[] originalBytes = File.ReadAllBytes(store.FilePath);

        // Reads remain possible, while Windows refuses replacement of this file.
        using (var heldFile = new FileStream(
                   store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() =>
                store.SetSecretStrict(WidgetId, "existing", nextValue));

            Assert.Equal(originalBytes, File.ReadAllBytes(store.FilePath));
            Assert.Equal("original-value", store.GetSecret(WidgetId, "existing"));
            Assert.Equal("original-value", store.GetSecretsForWidget(WidgetId)["existing"]);
        }

        store.SetSecretStrict(WidgetId, "existing", nextValue);

        Assert.Equal(nextValue ?? string.Empty, store.GetSecret(WidgetId, "existing"));
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(store.FilePath));
        JsonElement widgets = saved.RootElement.GetProperty("widgets");
        if (nextValue is null)
        {
            Assert.False(widgets.TryGetProperty(WidgetId, out _));
            Assert.Empty(store.GetSecretsForWidget(WidgetId));
        }
        else
        {
            Assert.Equal(PlaceholderCipher(nextValue),
                widgets.GetProperty(WidgetId).GetProperty("existing").GetString());
        }
    }

    [Fact]
    public void SetSecretStrict_WhenInitialReadIsBlocked_RefusesToReplaceTheVault()
    {
        CustomWidgetSecretStore seed = CreateStore();
        seed.SetSecretStrict(WidgetId, "existing", "original-value");
        byte[] originalBytes = File.ReadAllBytes(seed.FilePath);
        int protectionCalls = 0;
        CustomWidgetSecretStore store = CreateStore(value =>
        {
            protectionCalls++;
            return PlaceholderCipher(value);
        });

        using (var heldFile = new FileStream(
                   store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() =>
                store.SetSecretStrict(WidgetId, "new-key", "new-value"));
        }

        Assert.Equal(0, protectionCalls);
        Assert.Equal(originalBytes, File.ReadAllBytes(store.FilePath));

        // Once the read succeeds, an unrelated update must retain the old cipher.
        store.SetSecretStrict(WidgetId, "new-key", "new-value");
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(store.FilePath));
        JsonElement entries = saved.RootElement.GetProperty("widgets").GetProperty(WidgetId);
        Assert.Equal(PlaceholderCipher("original-value"), entries.GetProperty("existing").GetString());
        Assert.Equal(PlaceholderCipher("new-value"), entries.GetProperty("new-key").GetString());
    }

    [Fact]
    public void SetSecretStrict_WhenVaultPathIsADirectory_PreservesItsContents()
    {
        int protectionCalls = 0;
        CustomWidgetSecretStore store = CreateStore(value =>
        {
            protectionCalls++;
            return PlaceholderCipher(value);
        });
        Directory.CreateDirectory(store.FilePath);
        string sentinelPath = Path.Combine(store.FilePath, "keep.txt");
        File.WriteAllText(sentinelPath, "existing directory contents");

        Assert.ThrowsAny<IOException>(() =>
            store.SetSecretStrict(WidgetId, "new-key", "new-value"));

        Assert.Equal(0, protectionCalls);
        Assert.True(Directory.Exists(store.FilePath));
        Assert.Equal("existing directory contents", File.ReadAllText(sentinelPath));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("{\"version\":1,\"widgets\":[]}")]
    [InlineData("{\"version\":1,\"widgets\":{\"test-widget\":{\"existing\":123}}}")]
    public void SetSecretStrict_AfterLegacyReadOfInvalidVault_RefusesToOverwriteIt(string document)
    {
        int protectionCalls = 0;
        CustomWidgetSecretStore store = CreateStore(value =>
        {
            protectionCalls++;
            return PlaceholderCipher(value);
        });
        File.WriteAllText(store.FilePath, document);
        byte[] originalBytes = File.ReadAllBytes(store.FilePath);

        // A tolerant read may expose an empty view, but must not authorize a write.
        Assert.Empty(store.GetSecretsForWidget(WidgetId));
        Assert.Throws<InvalidDataException>(() =>
            store.SetSecretStrict(WidgetId, "new-key", "new-value"));

        Assert.Equal(0, protectionCalls);
        Assert.Equal(originalBytes, File.ReadAllBytes(store.FilePath));
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("empty")]
    public void SetSecretStrict_WhenProtectionFails_PreservesExistingCipherAndCache(string failure)
    {
        bool failProtection = false;
        CustomWidgetSecretStore store = CreateStore(value =>
        {
            if (!failProtection)
            {
                return PlaceholderCipher(value);
            }

            if (failure == "throw")
            {
                throw new CryptographicException("Injected protection failure.");
            }

            return string.Empty;
        });
        store.SetSecretStrict(WidgetId, "existing", "original-value");
        byte[] originalBytes = File.ReadAllBytes(store.FilePath);
        failProtection = true;

        if (failure == "throw")
        {
            Assert.Throws<CryptographicException>(() =>
                store.SetSecretStrict(WidgetId, "new-key", "new-value"));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() =>
                store.SetSecretStrict(WidgetId, "new-key", "new-value"));
        }

        Assert.Equal(originalBytes, File.ReadAllBytes(store.FilePath));
        Assert.Equal("original-value", store.GetSecret(WidgetId, "existing"));
        Assert.Empty(store.GetSecret(WidgetId, "new-key"));
        Assert.Single(store.GetSecretsForWidget(WidgetId));
    }

    [Fact]
    public void SetSecretStrict_PreservesUnavailableCipherUntilExplicitDeletion()
    {
        CustomWidgetSecretStore store = CreateStore();
        File.WriteAllText(store.FilePath, """
            {
              "version": 1,
              "widgets": {
                "test-widget": { "unavailable": "not-a-valid-dpapi-cipher" }
              }
            }
            """);

        store.SetSecretStrict(WidgetId, "available", "new-value");

        using (JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(store.FilePath)))
        {
            JsonElement entries = saved.RootElement.GetProperty("widgets").GetProperty(WidgetId);
            Assert.Equal(UnavailableCipher, entries.GetProperty("unavailable").GetString());
            Assert.Equal(PlaceholderCipher("new-value"), entries.GetProperty("available").GetString());
        }

        store.SetSecretStrict(WidgetId, "unavailable", null);

        using JsonDocument afterDeletion = JsonDocument.Parse(File.ReadAllBytes(store.FilePath));
        JsonElement remaining = afterDeletion.RootElement.GetProperty("widgets").GetProperty(WidgetId);
        Assert.False(remaining.TryGetProperty("unavailable", out _));
        Assert.Equal(PlaceholderCipher("new-value"), remaining.GetProperty("available").GetString());
        Assert.Equal("new-value", store.GetSecret(WidgetId, "available"));
    }

    private CustomWidgetSecretStore CreateStore(Func<string, string>? protectSecret = null) =>
        new(_tempRoot, protectSecret ?? PlaceholderCipher);

    // The colon makes every fixture cipher invalid Base64, so even a reload
    // stops before DPAPI. Successful writes are observed through the same store.
    private static string PlaceholderCipher(string value) => $"cipher:{value}";

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
