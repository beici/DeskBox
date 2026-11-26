using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DeskBox.Platform;

namespace DeskBox.Services;

/// <summary>
/// Per-user, per-widget Windows DPAPI (<c>CryptProtectData</c>) secret vault stored in
/// <c>%LOCALAPPDATA%\DeskBox\data\widget-secrets.json</c>.
/// Secrets are strictly isolated from <c>manifest.json</c>, <c>store.json</c>, and <c>.dbxwidget</c>
/// package exports so sharing a widget never leaks personal API tokens.
/// </summary>
public sealed class CustomWidgetSecretStore
{
    private static readonly Lazy<CustomWidgetSecretStore> SharedInstance =
        new(() => new CustomWidgetSecretStore());

    private readonly object _sync = new();
    private readonly string _filePath;
    private readonly Func<string, string> _protectSecret;
    private Dictionary<string, Dictionary<string, string>>? _cache;
    private Dictionary<string, Dictionary<string, string>>? _cipherCache;
    private long _lastLoadedWriteUtcTicks = -1;
    private long _lastLoadedLength = -1;
    private bool _transientLoadFailed;
    private bool _invalidLoadFailed;

    public CustomWidgetSecretStore(string? rootDataDirectory = null)
        : this(rootDataDirectory, protectSecret: null)
    {
    }

    internal CustomWidgetSecretStore(
        string? rootDataDirectory,
        Func<string, string>? protectSecret)
    {
        string baseDir = string.IsNullOrWhiteSpace(rootDataDirectory)
            ? DeskBoxDataPathService.Current.DataDirectory
            : rootDataDirectory;
        Directory.CreateDirectory(baseDir);
        _filePath = Path.Combine(baseDir, "widget-secrets.json");
        _protectSecret = protectSecret ?? DpapiSecretProtector.ProtectUtf8ToBase64;
    }

    public static CustomWidgetSecretStore Shared => SharedInstance.Value;

    public string FilePath => _filePath;

    public IReadOnlyDictionary<string, string> GetSecretsForWidget(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        lock (_sync)
        {
            EnsureLoadedNoLock();
            if (_cache!.TryGetValue(widgetId.Trim(), out Dictionary<string, string>? map))
            {
                return new Dictionary<string, string>(map, StringComparer.Ordinal);
            }

            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    public string GetSecret(string? widgetId, string? key)
    {
        if (string.IsNullOrWhiteSpace(widgetId) || string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        lock (_sync)
        {
            EnsureLoadedNoLock();
            if (_cache!.TryGetValue(widgetId.Trim(), out Dictionary<string, string>? map) &&
                map.TryGetValue(key.Trim(), out string? val))
            {
                return val;
            }

            return string.Empty;
        }
    }

    public void SetSecret(string widgetId, string key, string? plaintext) =>
        SetSecretCore(widgetId, key, plaintext, strict: false);

    internal void SetSecretStrict(string widgetId, string key, string? plaintext) =>
        SetSecretCore(widgetId, key, plaintext, strict: true);

    private void SetSecretCore(string widgetId, string key, string? plaintext, bool strict)
    {
        if (string.IsNullOrWhiteSpace(widgetId) || string.IsNullOrWhiteSpace(key))
        {
            if (strict)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(widgetId);
                ArgumentException.ThrowIfNullOrWhiteSpace(key);
            }
            return;
        }

        string normWidget = widgetId.Trim();
        string normKey = key.Trim();
        string normVal = plaintext?.Trim() ?? string.Empty;

        lock (_sync)
        {
            EnsureLoadedNoLock(strict);
            if (_transientLoadFailed)
            {
                if (strict)
                {
                    throw new IOException("The widget secret vault could not be read; refusing to overwrite it.");
                }
                return;
            }

            string? cipher = null;
            if (!string.IsNullOrEmpty(normVal))
            {
                try
                {
                    cipher = _protectSecret(normVal);
                }
                catch when (!strict)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(cipher))
                {
                    if (strict)
                    {
                        throw new InvalidOperationException("Secret protection produced no ciphertext.");
                    }
                    return;
                }
            }

            // Keep the committed view intact until the replacement vault is saved.
            var nextCache = CloneCache(_cache!);
            var nextCipherCache = CloneCache(_cipherCache!);
            if (string.IsNullOrEmpty(normVal))
            {
                bool removed = false;
                if (nextCache.TryGetValue(normWidget, out Dictionary<string, string>? existing))
                {
                    removed |= existing.Remove(normKey);
                    if (existing.Count == 0)
                    {
                        nextCache.Remove(normWidget);
                    }
                }

                if (nextCipherCache.TryGetValue(normWidget, out Dictionary<string, string>? existingCipher))
                {
                    removed |= existingCipher.Remove(normKey);
                    if (existingCipher.Count == 0)
                    {
                        nextCipherCache.Remove(normWidget);
                    }
                }

                if (!removed)
                {
                    return;
                }
            }
            else
            {
                if (!nextCache.TryGetValue(normWidget, out Dictionary<string, string>? map))
                {
                    map = new Dictionary<string, string>(StringComparer.Ordinal);
                    nextCache[normWidget] = map;
                }

                if (!nextCipherCache.TryGetValue(normWidget, out Dictionary<string, string>? cipherMap))
                {
                    cipherMap = new Dictionary<string, string>(StringComparer.Ordinal);
                    nextCipherCache[normWidget] = cipherMap;
                }

                map[normKey] = normVal;
                cipherMap[normKey] = cipher!;
            }

            SaveNoLock(nextCache, nextCipherCache);
            _cache = nextCache;
            _cipherCache = nextCipherCache;
        }
    }

    private static Dictionary<string, Dictionary<string, string>> CloneCache(
        Dictionary<string, Dictionary<string, string>> cache) =>
        cache.ToDictionary(
            static pair => pair.Key,
            static pair => new Dictionary<string, string>(pair.Value, StringComparer.Ordinal),
            StringComparer.OrdinalIgnoreCase);

    public void DeleteWidgetSecrets(string? widgetId) =>
        RemoveAllForWidget(widgetId);

    public void RemoveAllForWidget(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        string normWidget = widgetId.Trim();
        lock (_sync)
        {
            EnsureLoadedNoLock();
            bool removedPlain = _cache!.Remove(normWidget);
            bool removedCipher = _cipherCache!.Remove(normWidget);
            if (removedPlain || removedCipher)
            {
                SaveNoLock();
            }
        }
    }

    public void InvalidateCache()
    {
        lock (_sync)
        {
            _cache = null;
            _cipherCache = null;
            _lastLoadedWriteUtcTicks = -1;
            _lastLoadedLength = -1;
        }
    }

    public static string MaskSecret(string? raw) =>
        CustomWidgetAiCredentialStore.MaskApiKey(raw);

    private void EnsureLoadedNoLock(bool strict = false)
    {
        long currentTicks = 0;
        long currentLength = 0;
        bool fileExists = File.Exists(_filePath);
        if (strict && !fileExists)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(_filePath);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    throw new IOException("The widget secret vault path is a directory.");
                }
                fileExists = true;
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
        if (fileExists)
        {
            var info = new FileInfo(_filePath);
            currentTicks = info.LastWriteTimeUtc.Ticks;
            currentLength = info.Length;
        }

        if (_cache is not null &&
            _cipherCache is not null &&
            !_transientLoadFailed &&
            !(strict && _invalidLoadFailed) &&
            _lastLoadedWriteUtcTicks == currentTicks &&
            _lastLoadedLength == currentLength)
        {
            return;
        }

        if (currentTicks == 0)
        {
            _transientLoadFailed = false;
            _invalidLoadFailed = false;
            _lastLoadedWriteUtcTicks = 0;
            _lastLoadedLength = 0;
            _cache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            _cipherCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        string? raw = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var fs = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                raw = sr.ReadToEnd();
                break;
            }
            catch (FileNotFoundException)
            {
                raw = string.Empty;
                break;
            }
            catch (DirectoryNotFoundException)
            {
                raw = string.Empty;
                break;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(12);
            }
            catch (IOException)
            {
                _transientLoadFailed = true;
                _cache ??= new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                _cipherCache ??= new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                return;
            }
        }

        var nextCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var nextCipherCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        bool invalidDocument = false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw ?? string.Empty);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("widgets", out JsonElement widgetsObj) ||
                widgetsObj.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The widget secret vault has an invalid document structure.");
            }

            foreach (JsonProperty widgetProp in widgetsObj.EnumerateObject())
            {
                if (widgetProp.Value.ValueKind != JsonValueKind.Object)
                {
                    invalidDocument = true;
                    continue;
                }

                var secretMap = new Dictionary<string, string>(StringComparer.Ordinal);
                var cipherMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (JsonProperty keyProp in widgetProp.Value.EnumerateObject())
                {
                    if (keyProp.Value.ValueKind != JsonValueKind.String)
                    {
                        invalidDocument = true;
                        continue;
                    }

                    string cipher = keyProp.Value.GetString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(cipher))
                    {
                        continue;
                    }

                    // A temporary DPAPI failure makes the value unavailable,
                    // but must not delete its ciphertext on an unrelated save.
                    cipherMap[keyProp.Name] = cipher;
                    string plain = DpapiSecretProtector.UnprotectBase64ToUtf8(cipher);
                    if (!string.IsNullOrEmpty(plain))
                    {
                        secretMap[keyProp.Name] = plain;
                    }
                }

                if (cipherMap.Count > 0)
                {
                    nextCipherCache[widgetProp.Name] = cipherMap;
                }

                if (secretMap.Count > 0)
                {
                    nextCache[widgetProp.Name] = secretMap;
                }
            }
        }
        catch
        {
            // Legacy reads retain their fallback; strict writes must never
            // mistake unreadable structure for an empty, safe-to-replace vault.
            invalidDocument = true;
        }

        _invalidLoadFailed = invalidDocument;
        if (strict && invalidDocument)
        {
            throw new InvalidDataException("The widget secret vault could not be parsed; refusing to overwrite it.");
        }

        _transientLoadFailed = false;
        _lastLoadedWriteUtcTicks = currentTicks;
        _lastLoadedLength = currentLength;
        _cache = nextCache;
        _cipherCache = nextCipherCache;
    }

    private void SaveNoLock(
        Dictionary<string, Dictionary<string, string>>? plaintextCache = null,
        Dictionary<string, Dictionary<string, string>>? cipherCache = null)
    {
        if (_transientLoadFailed)
        {
            return;
        }
        plaintextCache ??= _cache;
        cipherCache ??= _cipherCache;

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
                   ms,
                   new JsonWriterOptions
                   {
                       Indented = true,
                       Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                   }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartObject("widgets");
            if (cipherCache is not null)
            {
                foreach ((string widgetId, Dictionary<string, string> ciphers) in cipherCache)
                {
                    var validEntries = new List<(string Key, string Cipher)>(ciphers.Count);
                    foreach ((string k, string existingCipher) in ciphers)
                    {
                        string cipherToWrite = existingCipher;
                        if (plaintextCache is not null &&
                            plaintextCache.TryGetValue(widgetId, out Dictionary<string, string>? plainMap) &&
                            plainMap.TryGetValue(k, out string? plain) &&
                            !string.IsNullOrEmpty(plain))
                        {
                            try
                            {
                                string freshCipher = _protectSecret(plain);
                                if (!string.IsNullOrWhiteSpace(freshCipher))
                                {
                                    cipherToWrite = freshCipher;
                                }
                            }
                            catch
                            {
                                // Keep existing verified ciphertext on transient DPAPI failure.
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(cipherToWrite))
                        {
                            validEntries.Add((k, cipherToWrite));
                        }
                    }

                    if (validEntries.Count == 0)
                    {
                        continue;
                    }

                    writer.WriteStartObject(widgetId);
                    foreach ((string k, string cipher) in validEntries)
                    {
                        writer.WriteString(k, cipher);
                    }

                    writer.WriteEndObject();
                }
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, ms.ToArray());
            CustomWidgetStorageFileOps.ReplaceJsonFileAtomically(tempPath, _filePath);
        }
        finally
        {
            CustomWidgetStorageFileOps.DeleteFileIfExists(tempPath);
        }

        if (File.Exists(_filePath))
        {
            var info = new FileInfo(_filePath);
            _lastLoadedWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
            _lastLoadedLength = info.Length;
        }
        else
        {
            _lastLoadedWriteUtcTicks = 0;
            _lastLoadedLength = 0;
        }
    }
}
