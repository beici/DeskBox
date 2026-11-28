using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Models;

namespace DeskBox.Services;

public sealed partial class AppUpdateService : IAppUpdateService
{
    public const string DefaultManifestUrl = "https://deskbox.fun/update/stable.json";
    public const string DefaultGitHubLatestReleaseApiUrl = "https://api.github.com/repos/Tianyu199509/DeskBox/releases/latest";
    public const string DefaultManualDownloadUrl = "https://deskbox.fun/download/";
    private const string BlockedVersionsFileName = "blocked-versions.txt";

    private static HashSet<string> s_sharedBlockedVersions = new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _httpClient;
    private readonly string _manifestUrl;
    private readonly string _githubLatestReleaseApiUrl;
    private readonly string _updateRootPath;
    private readonly string _blockedVersionsPath;
    private readonly object _blockedVersionsGate = new();
    private HashSet<string>? _cachedBlockedVersions;

    // Display-only manifest fetches are static calls (no service instance on
    // surfaces like the release-notes window), so they share one client
    // instead of allocating per call.
    private static readonly HttpClient s_contentHttpClient = CreateContentHttpClient();

    // Bounds a single update download. HttpClient.Timeout (20s) only covers
    // request/header arrival once the body is streamed under
    // ResponseHeadersRead, and the background auto-download passes no
    // CancellationToken — without these bounds a stalled body stream would
    // park ReadAsync forever, the finally that releases _downloadInProgress
    // would never run, and every later download would silently no-op as
    // "cancelled". The per-read bound catches a dead connection mid-body;
    // the overall bound catches a drip-feed that never triggers it.
    private static readonly TimeSpan OverallDownloadTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ReadChunkTimeout = TimeSpan.FromSeconds(30);
    // Keep installer downloads bounded even when a trusted endpoint omits
    // Content-Length and the manifest has no size metadata.
    private const long MaximumInstallerDownloadBytes = 4L * 1024 * 1024 * 1024;

    private static HttpClient CreateContentHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskBox/{GetCurrentAppVersion()}");
        return client;
    }

    public AppUpdateService(
        HttpClient? httpClient = null,
        string? manifestUrl = null,
        string? updateRootPath = null,
        string? githubLatestReleaseApiUrl = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                AutomaticDecompression = System.Net.DecompressionMethods.All
            })
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DeskBox", GetCurrentAppVersion()));
        }
        else
        {
            _httpClient = httpClient;
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            {
                try
                {
                    _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DeskBox", GetCurrentAppVersion()));
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        _manifestUrl = string.IsNullOrWhiteSpace(manifestUrl)
            ? DefaultManifestUrl
            : manifestUrl;
        _githubLatestReleaseApiUrl = string.IsNullOrWhiteSpace(githubLatestReleaseApiUrl)
            ? DefaultGitHubLatestReleaseApiUrl
            : githubLatestReleaseApiUrl;
        _updateRootPath = string.IsNullOrWhiteSpace(updateRootPath)
            ? DeskBoxDataPathService.Current.UpdatesDirectory
            : updateRootPath;
        _blockedVersionsPath = Path.Combine(_updateRootPath, BlockedVersionsFileName);
    }

    public AppUpdateCheckResult? LastCheckResult { get; private set; }
    public DateTime? LastCheckTimeUtc { get; private set; }
    public event Action<AppUpdateCheckResult>? CheckCompleted;
    public event Action<AppUpdateDownloadProgress>? DownloadProgressChanged;
    public event Action<AppUpdateDownloadResult>? DownloadCompleted;

    private string? _lastDownloadedInstallerPath;
    private string? _lastDownloadedVersion;
    private string? _lastDownloadedSha256;
    private int _downloadInProgress;
    private volatile bool _installerHelperArmed;
    private readonly object _installerHelperGate = new();
    private Process? _installerHelperProcess;

    public string? LastDownloadedInstallerPath => _lastDownloadedInstallerPath;
    public bool IsDownloadInProgress => Volatile.Read(ref _downloadInProgress) != 0;

    public void ClearLastDownloadedInstaller()
    {
        _lastDownloadedInstallerPath = null;
        _lastDownloadedVersion = null;
        _lastDownloadedSha256 = null;
    }

    // Test seam for R1-060: production code sets the flag only after a
    // helper launch succeeded, which a unit test cannot drive end-to-end.
    internal void MarkInstallerLaunchInProgressForTests() =>
        _installerHelperArmed = true;

    // Compatibility entry point for the local startup lifeline. Both startup
    // paths share the same retention policy and in-flight installer guards.
    internal void SweepStaleInstallerDirectories(string currentVersion) =>
        PruneStaleInstallerDirectories(currentVersion);

    // Retiring a downloaded installer must also reclaim its files: each
    // download lives in a version-scoped folder under the updates root, and
    // without this the folder grows by one installer with every release.
    // The expected-path guard pins the delete to that layout even if the
    // fields ever drift; the helper folder is never touched.
    private void TryDeleteRetiredInstallerDirectory()
    {
        string? retiredPath = _lastDownloadedInstallerPath;
        string? retiredVersion = _lastDownloadedVersion;
        if (string.IsNullOrWhiteSpace(retiredPath) ||
            string.IsNullOrWhiteSpace(retiredVersion))
        {
            return;
        }

        try
        {
            string expectedDirectory = Path.Combine(
                _updateRootPath,
                SanitizePathSegment(retiredVersion));
            if (!string.Equals(
                    Path.GetDirectoryName(retiredPath),
                    expectedDirectory,
                    StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(expectedDirectory))
            {
                return;
            }

            Directory.Delete(expectedDirectory, recursive: true);
            App.Log($"[Update] Deleted retired installer directory '{expectedDirectory}'");
        }
        catch (Exception ex)
        {
            App.Log($"[Update] Failed to delete retired installer directory: {ex.Message}");
        }
    }

    // One successful update leaves its installer directory behind: the
    // process that downloaded it exits for the install, and the next process
    // starts with empty download fields, so in-session retirement cannot
    // reclaim it. Startup pruning removes installed/older version payloads
    // while preserving newer pending updates, the updater helper, release
    // notes, and current/newer installer logs. Non-version folders are foreign.
    public void PruneStaleInstallerDirectories() =>
        PruneStaleInstallerDirectories(GetCurrentAppVersion());

    internal void PruneStaleInstallerDirectories(string currentVersion)
    {
        // A helper may still be reading its installer after the app releases
        // its UI, and an active download owns its version directory as well.
        if (_installerHelperArmed || IsDownloadInProgress || !TryParseVersion(currentVersion, out _))
        {
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(_updateRootPath) ||
                !Directory.Exists(_updateRootPath))
            {
                return;
            }

            string currentSegment = SanitizePathSegment(currentVersion);
            foreach (string directory in Directory.EnumerateDirectories(_updateRootPath))
            {
                string name = Path.GetFileName(directory);
                if (!TryParseVersion(name, out _) ||
                    string.Equals(directory, Path.GetDirectoryName(_lastDownloadedInstallerPath), StringComparison.OrdinalIgnoreCase) ||
                    (IsRemoteVersionNewer(currentVersion, name) && !IsKnownBlockedVersion(name)))
                {
                    continue;
                }

                if (_installerHelperArmed || IsDownloadInProgress) return;
                try
                {
                    Directory.Delete(directory, recursive: true);
                    App.Log($"[Update] Pruned stale installer directory '{name}'");
                }
                catch (Exception ex)
                {
                    App.Log($"[Update] Failed to prune stale installer directory '{name}': {ex.Message}");
                }
            }

            string currentLogName = $"installer-{currentSegment}.log";
            foreach (string logFile in Directory.EnumerateFiles(
                         _updateRootPath,
                         "installer-*.log"))
            {
                string fileName = Path.GetFileName(logFile);
                if (!TryExtractInstallerLogVersion(fileName, out string logVersion) ||
                    !TryParseVersion(logVersion, out _) ||
                    string.Equals(fileName, currentLogName, StringComparison.OrdinalIgnoreCase) ||
                    IsRemoteVersionNewer(currentVersion, logVersion))
                {
                    continue;
                }

                if (_installerHelperArmed || IsDownloadInProgress) return;
                try
                {
                    File.Delete(logFile);
                    App.Log($"[Update] Pruned stale installer log '{fileName}'");
                }
                catch (Exception ex)
                {
                    App.Log($"[Update] Failed to prune stale installer log: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            App.Log($"[Update] Failed to sweep the updates root: {ex.Message}");
        }
    }

    private static bool TryExtractInstallerLogVersion(string fileName, out string version)
    {
        const string Prefix = "installer-";
        const string Suffix = ".log";
        if (fileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) &&
            fileName.Length > Prefix.Length + Suffix.Length)
        {
            version = fileName[Prefix.Length..^Suffix.Length];
            return true;
        }

        version = string.Empty;
        return false;
    }

    public string ManifestUrl => _manifestUrl;
    public AppUpdateDeliveryKind DeliveryKind => AppUpdateDeliveryKind.DirectInstaller;
    internal static string CurrentInstallerArchitectureSuffix =>
        GetInstallerArchitectureSuffix(RuntimeInformation.ProcessArchitecture);

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        return await CheckForUpdatesAsync(GetCurrentAppVersion(), cancellationToken);
    }

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        var manifestResult = await CheckManifestForUpdatesAsync(currentVersion, cancellationToken);
        if (manifestResult.Status is AppUpdateCheckStatus.UpdateAvailable or AppUpdateCheckStatus.UpToDate)
        {
            return SetLastCheckResult(manifestResult);
        }

        var githubResult = await CheckGitHubLatestReleaseForUpdatesAsync(currentVersion, cancellationToken);
        if (githubResult.Status is AppUpdateCheckStatus.UpdateAvailable or AppUpdateCheckStatus.UpToDate)
        {
            return SetLastCheckResult(githubResult);
        }

        return SetLastCheckResult(manifestResult);
    }

    private async Task<AppUpdateCheckResult> CheckManifestForUpdatesAsync(string currentVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(_manifestUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var manifest = await JsonSerializer.DeserializeAsync(
                stream,
                AppUpdateJsonContext.Default.UpdateManifest,
                cancellationToken);
            if (manifest is { SchemaVersion: 1 })
            {
                RecordBlockedVersions(manifest.BlockedVersions);
                if (manifest.PushPaused ||
                    manifest.IsVersionBlocked(manifest.Version) ||
                    IsKnownBlockedVersion(manifest.Version))
                {
                    return new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate, currentVersion, manifest);
                }
            }

            if (manifest is null ||
                SelectInstallerForArchitecture(manifest, CurrentInstallerArchitectureSuffix) is not { } selectedManifest ||
                !IsManifestUsable(selectedManifest) ||
                string.IsNullOrWhiteSpace(selectedManifest.Sha256))
            {
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.InvalidManifest,
                    currentVersion,
                    manifest,
                    "The update manifest is missing installer metadata for this processor architecture.");
            }

            bool shouldOfferUpdate =
                !manifest.PushPaused &&
                !manifest.IsVersionBlocked(manifest.Version) &&
                !IsKnownBlockedVersion(manifest.Version) &&
                IsRemoteVersionNewer(currentVersion, manifest.Version);

            return shouldOfferUpdate
                ? new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, currentVersion, manifest)
                : new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate, currentVersion, manifest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return new AppUpdateCheckResult(AppUpdateCheckStatus.Failed, currentVersion, errorMessage: FormatUpdateCheckErrorMessage(ex));
        }
    }

    private async Task<AppUpdateCheckResult> CheckGitHubLatestReleaseForUpdatesAsync(string currentVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(_githubLatestReleaseApiUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var release = await JsonSerializer.DeserializeAsync(
                stream,
                AppUpdateJsonContext.Default.GitHubRelease,
                cancellationToken);
            var manifest = await CreateManifestFromGitHubReleaseAsync(release, cancellationToken);
            if (!IsManifestUsable(manifest) || string.IsNullOrWhiteSpace(manifest!.Sha256))
            {
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.InvalidManifest,
                    currentVersion,
                    manifest,
                    "The GitHub release metadata is missing required fields.");
            }

            if (IsKnownBlockedVersion(manifest.Version))
            {
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.Failed,
                    currentVersion,
                    errorMessage: $"Release {manifest.Version} is blocked by server policy.");
            }

            return IsRemoteVersionNewer(currentVersion, manifest.Version)
                ? new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, currentVersion, manifest)
                : new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate, currentVersion, manifest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return new AppUpdateCheckResult(AppUpdateCheckStatus.Failed, currentVersion, errorMessage: FormatUpdateCheckErrorMessage(ex));
        }
    }

    internal static string FormatUpdateCheckErrorMessage(Exception ex)
    {
        if (ex is TaskCanceledException)
        {
            return $"TIMEOUT: {ex.Message}";
        }

        if (ex is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode is { } statusCode)
            {
                return $"HTTP_{(int)statusCode}: {httpEx.Message}";
            }

            if (httpEx.HttpRequestError is HttpRequestError.NameResolutionError
                    or HttpRequestError.ConnectionError
                    or HttpRequestError.ProxyTunnelError ||
                httpEx.InnerException is System.Net.Sockets.SocketException)
            {
                return $"NETWORK_UNAVAILABLE: {httpEx.Message}";
            }
        }

        if (ex.GetBaseException() is System.Net.Sockets.SocketException)
        {
            return $"NETWORK_UNAVAILABLE: {ex.Message}";
        }

        return ex.Message;
    }

    public async Task<AppUpdateDownloadResult> DownloadUpdateAsync(
        AppUpdateManifest manifest,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // One download at a time across all initiators (settings one-click
        // and the background auto-download); the loser gets a cancelled-kind
        // result, which every caller already treats as a quiet no-op.
        if (Interlocked.Exchange(ref _downloadInProgress, 1) == 1)
        {
            return AppUpdateDownloadResult.Failed(
                AppUpdateDownloadFailureKind.Cancelled,
                "Another update download is already in progress.");
        }

        AppUpdateDownloadResult result;
        try
        {
            // Deep review R13 (R12 debt ③): the core reports every 128KB
            // chunk; the throttler collapses that to percent steps / 100ms
            // beats so the IPC push lane and the About page stop flooding.
            // Use a synchronous IProgress<T> wrapper so every throttled progress
            // tick completes inline before DownloadUpdateCoreAsync returns and
            // before _downloadInProgress / DownloadCompleted fire (System.Progress<T>
            // posts to the thread pool when constructed off-UI, which allowed the
            // final 100% tick to land after DownloadCompleted).
            var throttle = new AppUpdateDownloadProgressThrottle();
            var reportingProgress = new SynchronousProgress<AppUpdateDownloadProgress>(p =>
            {
                if (!throttle.ShouldPush(p, Environment.TickCount64))
                {
                    return;
                }

                progress?.Report(p);
                DownloadProgressChanged?.Invoke(p);
            });
            result = await DownloadUpdateCoreAsync(manifest, reportingProgress, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _downloadInProgress, 0);
        }

        if (result.Success && !string.IsNullOrWhiteSpace(result.FilePath))
        {
            _lastDownloadedInstallerPath = result.FilePath;
            _lastDownloadedVersion = manifest.Version;
            // R1-059: remember what the bytes hashed to at download time so
            // StartInstallerHelperAsync can prove the on-disk file still
            // matches before it is ever launched (and hand the hash to the
            // updater for a second verification right before it runs).
            //
            // R18-S1-002: the recorded hash MUST be the one the download core
            // actually verified against. DownloadUpdateCoreAsync re-selects the
            // installer for this architecture (:357-365) and verifies the bytes
            // against that clone's Sha256 (:444); taking the caller's manifest
            // hash here instead records the x64 hash for an arm64 payload, so
            // the pre-launch re-verification below would reject (and delete) a
            // perfectly good installer. Keep both sides on the same selection.
            _lastDownloadedSha256 = NormalizeSha256(
                SelectInstallerForArchitecture(manifest, CurrentInstallerArchitectureSuffix)?.Sha256
                ?? manifest.Sha256);

            // R20-S10-02: the digest above lives only in memory, so a restart
            // between "download" and "install" used to erase it — and the
            // updater treats a missing --installer-sha256 as "nothing to
            // verify". Persist it beside the installer and let InstallAsync
            // refuse to launch without one.
            WriteInstallerSidecarHash(result.FilePath, _lastDownloadedSha256);
        }

        DownloadCompleted?.Invoke(result);
        return result;
    }

    private async Task<AppUpdateDownloadResult> DownloadUpdateCoreAsync(
        AppUpdateManifest manifest,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // FARC-05: the substitution lands on a clone; the caller's manifest
        // (typically the cached LastCheckResult payload) stays untouched.
        AppUpdateManifest? selected = SelectInstallerForArchitecture(
            manifest,
            CurrentInstallerArchitectureSuffix);
        if (selected is null || !IsManifestUsable(selected))
        {
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.InvalidManifest);
        }

        manifest = selected;

        if (string.IsNullOrWhiteSpace(manifest.Sha256))
        {
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.HashMissing);
        }

        if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri))
        {
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.InvalidManifest);
        }

        if (!IsInstallerDownloadCompatibleWithArchitecture(
                manifest.DownloadUrl,
                CurrentInstallerArchitectureSuffix))
        {
            return AppUpdateDownloadResult.Failed(
                AppUpdateDownloadFailureKind.InvalidManifest,
                "The installer architecture does not match this DeskBox process.");
        }

        string targetDirectory = Path.Combine(_updateRootPath, SanitizePathSegment(manifest.Version));
        string fileName = GetInstallerFileName(downloadUri, manifest.Version);
        string targetPath = Path.Combine(targetDirectory, fileName);
        string tempPath = targetPath + ".tmp";
        string expectedSha256 = NormalizeSha256(manifest.Sha256);

        try
        {
            Directory.CreateDirectory(targetDirectory);
            if (await TryReuseVerifiedInstallerAsync(targetPath, expectedSha256, progress, cancellationToken))
            {
                return AppUpdateDownloadResult.Completed(targetPath);
            }

            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            overallCts.CancelAfter(OverallDownloadTimeout);
            CancellationToken linkedToken = overallCts.Token;

            using var response = await _httpClient.GetAsync(
                downloadUri,
                HttpCompletionOption.ResponseHeadersRead,
                linkedToken);
            response.EnsureSuccessStatusCode();

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaximumInstallerDownloadBytes ||
                manifest.Size > MaximumInstallerDownloadBytes)
            {
                TryDelete(tempPath);
                return AppUpdateDownloadResult.Failed(
                    AppUpdateDownloadFailureKind.InvalidManifest,
                    "The installer metadata exceeds the supported download size limit.");
            }

            long? declaredLimit = contentLength is > 0 && manifest.Size > 0
                ? Math.Min(contentLength.Value, manifest.Size)
                : contentLength is > 0
                    ? contentLength
                    : manifest.Size > 0
                        ? manifest.Size
                        : null;
            long downloadLimit = declaredLimit ?? MaximumInstallerDownloadBytes;
            long? totalBytes = contentLength;
            if (totalBytes is null && manifest.Size > 0)
            {
                totalBytes = manifest.Size;
            }

            long bytesReceived = 0;
            bool exceededDownloadLimit = false;
            string actualSha256;
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(linkedToken))
            await using (var fileStream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1024 * 128,
                useAsync: true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1024 * 64);
                try
                {
                    while (true)
                    {
                        using var chunkTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(linkedToken);
                        chunkTimeoutCts.CancelAfter(ReadChunkTimeout);
                        int bytesRead = await remoteStream.ReadAsync(buffer.AsMemory(), chunkTimeoutCts.Token);
                        if (bytesRead <= 0)
                        {
                            break;
                        }

                        if (bytesReceived > downloadLimit - bytesRead)
                        {
                            exceededDownloadLimit = true;
                            break;
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), linkedToken);
                        hash.AppendData(buffer, 0, bytesRead);
                        bytesReceived += bytesRead;
                        progress?.Report(new AppUpdateDownloadProgress(bytesReceived, totalBytes));
                    }
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                }

                await fileStream.FlushAsync(linkedToken);
                actualSha256 = Convert.ToHexString(hash.GetHashAndReset());
            }

            if (exceededDownloadLimit)
            {
                TryDelete(tempPath);
                return AppUpdateDownloadResult.Failed(
                    AppUpdateDownloadFailureKind.Network,
                    "The installer download exceeded its declared size limit.");
            }

            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(tempPath);
                return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.HashMismatch);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report(new AppUpdateDownloadProgress(bytesReceived, totalBytes ?? bytesReceived));
            return AppUpdateDownloadResult.Completed(targetPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(tempPath);
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.Cancelled);
        }
        catch (TimeoutException)
        {
            // A single read exceeded ReadChunkTimeout: the connection went
            // silent mid-body. Classified with the other network failures so
            // the caller's retry paths treat it like any dropped transfer.
            TryDelete(tempPath);
            return AppUpdateDownloadResult.Failed(
                AppUpdateDownloadFailureKind.Network,
                "The download stalled and was aborted.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            TryDelete(tempPath);
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.Network, ex.Message);
        }
        catch (OperationCanceledException)
        {
            // R20-S1-01: the overall download deadline cancels the linked token,
            // not the caller's, and stream writes surface that as a bare
            // OperationCanceledException - which matched none of the filters
            // above and escaped the method entirely (no result, no temp cleanup).
            TryDelete(tempPath);
            return AppUpdateDownloadResult.Failed(
                AppUpdateDownloadFailureKind.Network,
                "The download timed out and was aborted.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tempPath);
            return AppUpdateDownloadResult.Failed(AppUpdateDownloadFailureKind.FileSystem, ex.Message);
        }
    }

    private static async Task<bool> TryReuseVerifiedInstallerAsync(
        string targetPath,
        string expectedSha256,
        IProgress<AppUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(targetPath))
        {
            return false;
        }

        try
        {
            await using var existingStream = new FileStream(
                targetPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1024 * 128,
                useAsync: true);
            long length = existingStream.Length;
            byte[] hashBytes = await SHA256.HashDataAsync(existingStream, cancellationToken);
            string actualSha256 = Convert.ToHexString(hashBytes);
            if (string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new AppUpdateDownloadProgress(length, length));
                return true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall through and re-download if the existing file cannot be read.
        }

        return false;
    }

    public AppUpdateInstallResult StartInstallerHelper(string installerPath, bool silent = true, string? appCultureName = null) =>
        Task.Run(() => StartInstallerHelperAsync(installerPath, silent, appCultureName)).GetAwaiter().GetResult();

    public async Task<AppUpdateInstallResult> StartInstallerHelperAsync(
        string installerPath,
        bool silent = true,
        string? appCultureName = null)
    {
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            App.Log("[Update] StartInstallerHelper failed: downloaded installer does not exist.");
            return AppUpdateInstallResult.Failed("The downloaded installer no longer exists.");
        }

        // Batch R12 security audit: this method hands an arbitrary path to
        // the detached updater, which runs it verbatim — over IPC it was a
        // launch-any-executable primitive. Only installers inside the
        // managed update root (where this service downloads them) are
        // legitimate; everything else is rejected before the updater is
        // spawned. On fully-elevated desktops the child inherits High
        // integrity, so the guard is a containment boundary, not cosmetic.
        string resolvedInstaller = Path.GetFullPath(installerPath);
        string managedRoot = Path.GetFullPath(_updateRootPath);
        if (!resolvedInstaller.StartsWith(
                managedRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(resolvedInstaller), ".exe", StringComparison.OrdinalIgnoreCase) ||
            HasReparsePointInHierarchy(resolvedInstaller, managedRoot))
        {
            App.Log($"[Update] Rejected installer outside or reparse-redirected within the managed update root: {installerPath}");
            return AppUpdateInstallResult.Failed(
                "The installer path is not inside DeskBox's managed update directory.");
        }

        // R1-059: the download-time hash only proves the bytes as they left
        // the network. The file sits in a user-writable directory, so the
        // hash is recomputed before launch; a mismatch deletes the installer
        // (reusing the counted TryDelete helper) and refuses to start it
        // rather than running replaced code through the updater.
        // R20-S10-02: fail closed. This used to verify only when the digest was
        // still in memory AND the path matched the last download, so installing
        // after a restart skipped verification entirely and the updater's
        // second stage skipped it too. Resolve the digest from the sidecar the
        // download wrote and refuse to run an installer nobody can vouch for.
        string expectedSha256 = !string.IsNullOrWhiteSpace(_lastDownloadedSha256)
            ? _lastDownloadedSha256!
            : ReadInstallerSidecarHash(installerPath);
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            App.Log($"[Update] Refusing to install '{installerPath}': no digest is known for it.");
            return AppUpdateInstallResult.Failed(
                "The update package could not be verified. Please download the update again.");
        }

        if (!await TryVerifyInstallerHashAsync(installerPath, expectedSha256))
        {
            App.Log($"[Update] Installer hash changed on disk; deleting '{installerPath}'.");
            TryDelete(installerPath);
            ClearLastDownloadedInstaller();
            return AppUpdateInstallResult.Failed(
                "The downloaded installer changed on disk after the download and was removed. Please download the update again.");
        }

        string? appPath = AppExecutablePath.ResolveMainExecutablePath();
        if (string.IsNullOrWhiteSpace(appPath) || !File.Exists(appPath))
        {
            appPath = Path.Combine(AppContext.BaseDirectory, "DeskBox.exe");
        }

        if (!TryGetInstallDirectory(appPath, out string installDirectory))
        {
            App.Log("[Update] StartInstallerHelper failed: could not resolve current installation directory.");
            return AppUpdateInstallResult.Failed(
                "DeskBox could not determine the current installation directory. Please use the manual installer instead.");
        }

        try
        {
            string helperPath = PrepareDetachedUpdaterHelper(AppContext.BaseDirectory, _updateRootPath);
            if (!File.Exists(helperPath))
            {
                App.Log("[Update] StartInstallerHelper failed: DeskBox.Updater.exe was not found in the application directory.");
                return AppUpdateInstallResult.Failed("DeskBox.Updater.exe was not found in the application directory.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = helperPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(helperPath) ?? _updateRootPath
            };
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--installer");
            startInfo.ArgumentList.Add(resolvedInstaller);
            // R1-059 second stage: the updater re-verifies the hash right
            // before it launches the installer, closing the residual window
            // between the app-side verification above and the parent exiting.
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                startInfo.ArgumentList.Add("--sha256");
                startInfo.ArgumentList.Add(expectedSha256);
            }
            startInfo.ArgumentList.Add("--app");
            startInfo.ArgumentList.Add(appPath);
            startInfo.ArgumentList.Add("--install-dir");
            startInfo.ArgumentList.Add(installDirectory);
            if (silent)
            {
                startInfo.ArgumentList.Add("--silent");
                // The silent update's installer language follows the language
                // the app is currently showing, so a user running DeskBox in
                // English never gets the Chinese progress page replayed from
                // a stale "Inno Setup: Language" value left by an old
                // install. Never sent for interactive runs: a /LANG match
                // suppresses Inno's Select Language dialog, which a manual
                // Setup run must keep.
                if (MapAppCultureToInstallerLanguage(appCultureName) is { } installerLanguage)
                {
                    startInfo.ArgumentList.Add("--installer-lang");
                    startInfo.ArgumentList.Add(installerLanguage);
                }
            }

            // Latch right before launch and clear if Process.Start fails so a
            // failed helper start does not permanently suppress cleanup.
            lock (_installerHelperGate)
            {
                if (_installerHelperArmed)
                {
                    return AppUpdateInstallResult.Failed("An update helper is already waiting for DeskBox to exit.");
                }

                _installerHelperArmed = true;
            }

            Process? helper = Process.Start(startInfo);
            if (helper is null)
            {
                lock (_installerHelperGate)
                {
                    _installerHelperArmed = false;
                }

                return AppUpdateInstallResult.Failed("DeskBox.Updater.exe did not start.");
            }

            lock (_installerHelperGate)
            {
                _installerHelperProcess = helper;
            }

            return AppUpdateInstallResult.Started();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            lock (_installerHelperGate)
            {
                _installerHelperArmed = false;
                _installerHelperProcess?.Dispose();
                _installerHelperProcess = null;
            }
            int? nativeError = ex is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode : null;
            App.Log(
                $"[Update] StartInstallerHelper failed: exception={ex.GetType().Name} " +
                $"nativeError={(nativeError?.ToString(CultureInfo.InvariantCulture) ?? "none")} " +
                $"message={ex.Message}");
            if (nativeError is int errorCode && IsPolicyOrSignatureBlockWin32Error(errorCode))
            {
                return AppUpdateInstallResult.PolicyBlocked(ex.Message);
            }

            return AppUpdateInstallResult.Failed(ex.Message);
        }
    }

    public Task CancelInstallerHelperAsync()
    {
        Process? helper;
        lock (_installerHelperGate)
        {
            helper = _installerHelperProcess;
            _installerHelperProcess = null;
            _installerHelperArmed = false;
        }

        if (helper is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            if (!helper.HasExited)
            {
                helper.Kill(entireProcessTree: true);
                App.Log("[Update] Canceled pending installer helper after shutdown preflight failure.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            App.Log($"[Update] Could not cancel pending installer helper: {ex.Message}");
        }
        finally
        {
            helper.Dispose();
        }

        return Task.CompletedTask;
    }

    internal static bool IsPolicyOrSignatureBlockWin32Error(int nativeErrorCode)
    {
        int code = (nativeErrorCode & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000)
            ? nativeErrorCode & 0xFFFF
            : nativeErrorCode;

        return code switch
        {
            577 => true, // ERROR_INVALID_IMAGE_HASH
            786 => true, // ERROR_ACCESS_DISABLED_NO_SAFER_UI_BY_POLICY
            1260 => true, // ERROR_ACCESS_DISABLED_BY_POLICY
            4551 => true, // ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION (Smart App Control / WDAC)
            >= 4556 and <= 4559 => true, // ERROR_SYSTEM_INTEGRITY_REPUTATION_*
            >= 4580 and <= 4582 => true, // ERROR_SYSTEM_INTEGRITY_REPUTATION_UNFRIENDLY_FILE / UNATTAINABLE / EXPLICIT_DENY
            8235 => true, // ERROR_DS_REFERRAL (UAC ValidateAdminCodeSignatures)
            _ => false
        };
    }

    /// <summary>
    /// Maps the app's effective UI culture (LocalizationService.CurrentCultureName)
    /// to the installer language names declared in installer/DeskBox.iss — the
    /// exact reverse of InstallLanguageCode in that script, which writes
    /// HKCU\Software\DeskBox\InstallLanguage after each install. Both sides
    /// and the [Languages] sections must be extended together when a language
    /// is added; DeskBox.Updater.KnownInstallerLanguages whitelists the same
    /// names before they reach the installer command line.
    /// </summary>
    internal static string? MapAppCultureToInstallerLanguage(string? appCultureName)
    {
        return appCultureName switch
        {
            LocalizationService.LanguageChinese => "chinesesimplified",
            LocalizationService.LanguageChineseTraditional => "chinesetraditional",
            LocalizationService.LanguageEnglish => "english",
            LocalizationService.LanguageJapanese => "japanese",
            LocalizationService.LanguageGerman => "german",
            LocalizationService.LanguagePortuguese => "brazilianportuguese",
            LocalizationService.LanguageHindi => "hindi",
            LocalizationService.LanguageSpanish => "spanish",
            LocalizationService.LanguageFrench => "french",
            LocalizationService.LanguageArabic => "arabic",
            LocalizationService.LanguageBengali => "bengali",
            LocalizationService.LanguageRussian => "russian",
            LocalizationService.LanguageKorean => "korean",
            _ => null,
        };
    }

    internal static bool TryGetInstallDirectory(string? appPath, out string installDirectory)
    {
        installDirectory = string.Empty;
        if (string.IsNullOrWhiteSpace(appPath) || !File.Exists(appPath))
        {
            return false;
        }

        try
        {
            string fullAppPath = Path.GetFullPath(appPath);
            if (!string.Equals(
                    Path.GetFileName(fullAppPath),
                    "DeskBox.exe",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string? directory = Path.GetDirectoryName(fullAppPath);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return false;
            }

            installDirectory = directory;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static string PrepareDetachedUpdaterHelper(string appDirectory, string updateRootPath)
    {
        string sourceHelperPath = Path.Combine(appDirectory, "DeskBox.Updater.exe");
        if (!File.Exists(sourceHelperPath))
        {
            return sourceHelperPath;
        }

        string helperRoot = Path.Combine(updateRootPath, "helper");
        if ((Directory.Exists(updateRootPath) && (File.GetAttributes(updateRootPath) & FileAttributes.ReparsePoint) != 0) ||
            (Directory.Exists(helperRoot) && (File.GetAttributes(helperRoot) & FileAttributes.ReparsePoint) != 0))
        {
            throw new IOException("Refusing to stage detached updater helper inside a reparse-point directory.");
        }

        // Clean up stale helper directories from previous updates.
        try
        {
            if (Directory.Exists(helperRoot))
            {
                foreach (var oldDir in Directory.GetDirectories(helperRoot))
                {
                    try
                    {
                        Directory.Delete(oldDir, recursive: true);
                    }
                    catch (Exception ex)
                    {
                        App.Log($"[Update] Failed to clean old helper directory '{oldDir}': {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log($"[Update] Failed to enumerate helper directories: {ex.Message}");
        }

        string helperDirectory = Path.Combine(
            helperRoot,
            string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Environment.ProcessId}"));
        Directory.CreateDirectory(helperDirectory);

        foreach (var sourcePath in Directory.EnumerateFiles(appDirectory, "DeskBox.Updater.*", SearchOption.TopDirectoryOnly))
        {
            string targetPath = Path.Combine(helperDirectory, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, targetPath, overwrite: true);
        }

        return Path.Combine(helperDirectory, "DeskBox.Updater.exe");
    }

    private static bool HasReparsePointInHierarchy(string fullTargetPath, string fullStopRootPath)
    {
        try
        {
            if (File.Exists(fullTargetPath) &&
                (File.GetAttributes(fullTargetPath) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            string? current = Path.GetDirectoryName(fullTargetPath);
            while (!string.IsNullOrWhiteSpace(current))
            {
                if (Directory.Exists(current) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }

                if (string.Equals(current, fullStopRootPath, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = Path.GetDirectoryName(current);
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    public static string GetCurrentAppVersion()
    {
        return Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
            .Split('+')[0] ??
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ??
            "0.0.0";
    }

    public static bool IsRemoteVersionNewer(string currentVersion, string remoteVersion)
    {
        if (!TryParseVersion(currentVersion, out var current) ||
            !TryParseVersion(remoteVersion, out var remote))
        {
            return false;
        }

        return remote > current;
    }

    public static bool TryParseVersion(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = value.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
        {
            normalized = normalized[1..];
        }

        int suffixIndex = normalized.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
        {
            normalized = normalized[..suffixIndex];
        }

        return Version.TryParse(normalized, out version!);
    }

    public static bool IsManifestUsable(AppUpdateManifest? manifest)
    {
        return manifest is not null &&
            manifest.SchemaVersion == 1 &&
            !string.IsNullOrWhiteSpace(manifest.Version) &&
            Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out Uri? downloadUri) &&
            IsTrustedInstallerDownloadUri(downloadUri) &&
            (string.IsNullOrWhiteSpace(manifest.Arm64DownloadUrl) ||
                (Uri.TryCreate(manifest.Arm64DownloadUrl, UriKind.Absolute, out Uri? arm64Uri) &&
                    IsTrustedInstallerDownloadUri(arm64Uri)));
    }

    /// <summary>
    /// Fetches the published manifest purely for display surfaces (release
    /// notes, update summary). Unlike <see cref="IsManifestUsable"/>, this
    /// validation only requires the content fields: the installer-pinning
    /// rules exist to protect the download/install path and must not gate
    /// plain text display — that gate is what left Store builds (whose
    /// synthesized manifest carries a ms-windowsstore:// download target)
    /// with an eternally empty release-notes window.
    /// </summary>
    public static async Task<AppUpdateManifest?> FetchContentManifestAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await FetchContentManifestAsync(DefaultManifestUrl, s_contentHttpClient, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    internal static async Task<AppUpdateManifest?> FetchContentManifestAsync(
        string manifestUrl,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(manifestUrl, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var manifest = await JsonSerializer.DeserializeAsync(
            stream,
            AppUpdateJsonContext.Default.UpdateManifest,
            cancellationToken);
        if (manifest is { SchemaVersion: 1 } &&
            string.Equals(manifestUrl, DefaultManifestUrl, StringComparison.OrdinalIgnoreCase))
        {
            UpdateSharedBlockedVersions(manifest.BlockedVersions);
        }

        return IsContentManifestUsable(manifest) ? manifest : null;
    }

    internal static bool IsContentManifestUsable(AppUpdateManifest? manifest)
    {
        return manifest is not null &&
            manifest.SchemaVersion == 1 &&
            !string.IsNullOrWhiteSpace(manifest.Version) &&
            manifest.HasReleaseNotesOrUrl;
    }

    /// <summary>
    /// Normalizes a server manifest before handing it to release-notes display
    /// surfaces so an emergency push pause (sentinel version <c>1.0.0</c> with
    /// <c>pushPaused: true</c>) or a rolled-back feed never pollutes the
    /// release-notes header, version rail, or disk cache under <c>1.0.0</c>.
    /// </summary>
    public static AppUpdateManifest NormalizeManifestForReleaseNotes(
        AppUpdateManifest? manifest,
        string currentVersion)
    {
        string safeCurrent = string.IsNullOrWhiteSpace(currentVersion)
            ? GetCurrentAppVersion()
            : currentVersion.Trim();

        if (manifest is null)
        {
            return CreateReleaseNotesOnlyManifest(safeCurrent);
        }

        List<string> blocked = manifest.BlockedVersions is { Count: > 0 }
            ? [.. manifest.BlockedVersions]
            : [];

        bool isSentinelPause =
            manifest.PushPaused ||
            string.Equals(AppUpdateManifest.NormalizeVersionToken(manifest.Version), "1.0.0", StringComparison.OrdinalIgnoreCase);

        if (isSentinelPause)
        {
            string candidatePublic = manifest.PublicVersion?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(candidatePublic) &&
                !string.Equals(AppUpdateManifest.NormalizeVersionToken(candidatePublic), "1.0.0", StringComparison.OrdinalIgnoreCase) &&
                !manifest.IsVersionBlocked(candidatePublic) &&
                (!IsRemoteVersionNewer(candidatePublic, safeCurrent) || manifest.IsVersionBlocked(safeCurrent)))
            {
                return new AppUpdateManifest
                {
                    SchemaVersion = manifest.SchemaVersion,
                    Channel = manifest.Channel,
                    Version = AppUpdateManifest.NormalizeVersionToken(candidatePublic),
                    ReleaseDate = manifest.ReleaseDate,
                    ReleaseNotesUrl = manifest.ReleaseNotesUrl,
                    Summary = new Dictionary<string, string>(manifest.Summary, StringComparer.OrdinalIgnoreCase),
                    ReleaseNotes = new Dictionary<string, string>(manifest.ReleaseNotes, StringComparer.OrdinalIgnoreCase),
                    BlockedVersions = blocked,
                };
            }

            AppUpdateManifest fallback = CreateReleaseNotesOnlyManifest(safeCurrent);
            fallback.BlockedVersions = blocked;
            return fallback;
        }

        if (manifest.IsVersionBlocked(manifest.Version) ||
            (IsRemoteVersionNewer(manifest.Version, safeCurrent) && !manifest.IsVersionBlocked(safeCurrent)))
        {
            AppUpdateManifest fallback = CreateReleaseNotesOnlyManifest(safeCurrent);
            fallback.BlockedVersions = blocked;
            return fallback;
        }

        return manifest;
    }

    public static bool IsVersionBlockedForReleaseNotes(string? version, AppUpdateManifest? activeManifest = null)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return true;
        }

        string normalized = AppUpdateManifest.NormalizeVersionToken(version);
        if (string.Equals(normalized, "1.0.0", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (activeManifest is not null && activeManifest.IsVersionBlocked(normalized))
        {
            return true;
        }

        HashSet<string> sharedBlocked = Volatile.Read(ref s_sharedBlockedVersions);
        return sharedBlocked.Contains(normalized);
    }

    /// <summary>
    /// Builds a display-only manifest that resolves notes for an exact
    /// version through the project's GitHub release tag; the release-notes
    /// loader converts github.com tag pages to the API endpoint and caches
    /// the body locally for offline viewing. Used when no full manifest is
    /// reachable or when the published manifest already moved on to a newer
    /// version than the one that needs showing.
    /// </summary>
    public static AppUpdateManifest CreateReleaseNotesOnlyManifest(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        bool isStore = AppDistributionService.Current.IsMicrosoftStore ||
                       AppDistributionService.Current.IsPackaged;
        return new AppUpdateManifest
        {
            Channel = isStore ? "store" : "direct",
            Version = version.Trim(),
            ReleaseNotesUrl = isStore
                ? string.Empty
                : $"https://github.com/Tianyu199509/DeskBox/releases/tag/v{version.Trim()}",
        };
    }

    /// <summary>
    /// The installer may only come from DeskBox's own distribution hosts over
    /// HTTPS. The manifest hash proves integrity but not authenticity: a
    /// compromised feed can serve a malicious installer together with its own
    /// correct hash, so the origin itself has to be pinned.
    /// </summary>
    private static bool IsTrustedInstallerDownloadUri(Uri uri)
    {
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsHostOrSubdomain(uri, "deskbox.fun"))
        {
            return true;
        }

        // GitHub hosts third-party repositories, so trusting the whole domain
        // would let a tampered manifest point at any attacker repository with
        // a matching hash. Only this project's own release downloads count;
        // the actual asset bytes arrive via redirect from
        // objects.githubusercontent.com, which the HTTP client follows and
        // which therefore must never be trusted as a manifest origin itself.
        return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith(
                "/Tianyu199509/DeskBox/releases/download/",
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHostOrSubdomain(Uri uri, string domain)
    {
        return uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the installer metadata for the requested architecture.
    /// FARC-05: the ARM64 promotion happens on a clone — the manifest
    /// instance flows into the <see cref="LastCheckResult"/> cache and must
    /// keep its original payload intact, so <see cref="DownloadUpdateAsync"/>
    /// works on the returned copy while the cached original is never
    /// rewritten in place. Returns null when no compatible installer exists.
    /// </summary>
    internal static AppUpdateManifest? SelectInstallerForArchitecture(
        AppUpdateManifest manifest,
        string architectureSuffix)
    {
        if (string.Equals(architectureSuffix, "x64", StringComparison.OrdinalIgnoreCase))
        {
            return IsInstallerDownloadCompatibleWithArchitecture(
                manifest.DownloadUrl,
                architectureSuffix)
                ? manifest
                : null;
        }

        if (!string.Equals(architectureSuffix, "arm64", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(manifest.Arm64DownloadUrl))
        {
            // Backward compatibility for an ARM64-only manifest that already
            // used the primary installer fields.
            return IsInstallerDownloadCompatibleWithArchitecture(
                manifest.DownloadUrl,
                architectureSuffix)
                ? manifest
                : null;
        }

        // R18-S1-001: a manifest that advertises an arm64 installer but omits
        // its hash cannot be used by this architecture at all — the caller
        // rejects the empty Sha256 and falls back to the GitHub release check.
        // Say so explicitly, otherwise a support ticket only ever sees
        // "could not check for updates" with no actionable cause.
        if (string.IsNullOrWhiteSpace(manifest.Arm64Sha256))
        {
            App.Log(
                "[AppUpdate] The update manifest carries arm64DownloadUrl but no arm64Sha256; " +
                "this arm64 process rejects it as InvalidManifest and falls back to the GitHub " +
                "release check. Publish arm64Sha256 (and arm64Size) together with arm64DownloadUrl.");
        }

        var selected = new AppUpdateManifest
        {
            SchemaVersion = manifest.SchemaVersion,
            Channel = manifest.Channel,
            Version = manifest.Version,
            ReleaseDate = manifest.ReleaseDate,
            MinimumSupportedVersion = manifest.MinimumSupportedVersion,
            Mandatory = manifest.Mandatory,
            DownloadUrl = manifest.Arm64DownloadUrl,
            Arm64DownloadUrl = manifest.Arm64DownloadUrl,
            ManualDownloadUrl = manifest.ManualDownloadUrl,
            MirrorUrl = manifest.MirrorUrl,
            Sha256 = manifest.Arm64Sha256,
            Arm64Sha256 = manifest.Arm64Sha256,
            Size = manifest.Arm64Size,
            Arm64Size = manifest.Arm64Size,
            ReleaseNotesUrl = manifest.ReleaseNotesUrl,
            Summary = manifest.Summary,
            ReleaseNotes = manifest.ReleaseNotes
        };
        return IsInstallerDownloadCompatibleWithArchitecture(
            selected.DownloadUrl,
            architectureSuffix)
            ? selected
            : null;
    }

    private async Task<AppUpdateManifest?> CreateManifestFromGitHubReleaseAsync(
        GitHubReleaseResponse? release,
        CancellationToken cancellationToken)
    {
        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
        {
            return null;
        }

        var installerAsset = release.Assets.FirstOrDefault(IsInstallerAsset);
        if (installerAsset is null || string.IsNullOrWhiteSpace(installerAsset.BrowserDownloadUrl))
        {
            return null;
        }

        string sha256 = ExtractSha256FromDigest(installerAsset.Digest);
        if (string.IsNullOrWhiteSpace(sha256))
        {
            var shaAsset = release.Assets.FirstOrDefault(asset =>
                string.Equals(asset.Name, installerAsset.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
            sha256 = await DownloadSha256FromAssetAsync(shaAsset, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(sha256))
        {
            return null;
        }

        string version = NormalizeVersionText(release.TagName);
        return new AppUpdateManifest
        {
            SchemaVersion = 1,
            Channel = "stable",
            Version = version,
            DownloadUrl = installerAsset.BrowserDownloadUrl,
            ManualDownloadUrl = DefaultManualDownloadUrl,
            MirrorUrl = DefaultManualDownloadUrl,
            Sha256 = sha256,
            Size = Math.Max(0, installerAsset.Size),
            ReleaseNotesUrl = release.HtmlUrl,
            ReleaseNotes = string.IsNullOrWhiteSpace(release.Body)
                ? []
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["en-US"] = release.Body
                },
            Summary = []
        };
    }

    private async Task<string> DownloadSha256FromAssetAsync(GitHubReleaseAsset? shaAsset, CancellationToken cancellationToken)
    {
        if (shaAsset is null || string.IsNullOrWhiteSpace(shaAsset.BrowserDownloadUrl))
        {
            return string.Empty;
        }

        using var response = await _httpClient.GetAsync(shaAsset.BrowserDownloadUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        string content = await response.Content.ReadAsStringAsync(cancellationToken);
        return ExtractSha256FromText(content);
    }

    private AppUpdateCheckResult SetLastCheckResult(AppUpdateCheckResult result)
    {
        LastCheckResult = result;
        LastCheckTimeUtc = DateTime.UtcNow;

        // A downloaded installer only stays valid for the version it was
        // downloaded for: a check offering a different version retires it,
        // and so does an up-to-date answer (the running build IS the
        // downloaded one). A periodic re-check offering the SAME version
        // must keep it — that is exactly the downloaded-but-not-yet-
        // installed state the 24h loop would otherwise strand.
        if (_installerHelperArmed)
        {
            // The running helper owns the downloaded payload until exit.
        }
        else if (result.IsUpdateAvailable && result.Manifest is { } offered &&
            (_lastDownloadedVersion is null ||
             !string.Equals(
                 AppUpdateManifest.NormalizeVersionToken(offered.Version),
                 AppUpdateManifest.NormalizeVersionToken(_lastDownloadedVersion),
                 StringComparison.OrdinalIgnoreCase)))
        {
            if (!_installerHelperArmed)
            {
                TryDeleteRetiredInstallerDirectory();
            }

            ClearLastDownloadedInstaller();
        }
        else if ((result.Status == AppUpdateCheckStatus.UpToDate ||
                  (_lastDownloadedVersion is not null && IsKnownBlockedVersion(_lastDownloadedVersion))) &&
                 _lastDownloadedInstallerPath is not null)
        {
            // B3: an up-to-date answer normally means the running build IS
            // the downloaded one, so retiring is right. But a degraded or
            // channel-switched check can call the RUNNING build up-to-date
            // while a genuinely newer download is still pending install —
            // keep the download in that case.
            if (!IsRemoteVersionNewer(result.CurrentVersion, _lastDownloadedVersion!))
            {
                TryDeleteRetiredInstallerDirectory();
                ClearLastDownloadedInstaller();
            }
        }

        CheckCompleted?.Invoke(result);
        return result;
    }

    private void RecordBlockedVersions(IReadOnlyCollection<string>? blockedVersions)
    {
        var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (blockedVersions is not null)
        {
            foreach (string raw in blockedVersions)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    next.Add(AppUpdateManifest.NormalizeVersionToken(raw));
                }
            }
        }

        lock (_blockedVersionsGate)
        {
            _cachedBlockedVersions = next;
            try
            {
                if (next.Count == 0)
                {
                    DeskBox.Platform.CustomWidgetStorageFileOps.DeleteFileIfExists(_blockedVersionsPath);
                }
                else
                {
                    Directory.CreateDirectory(_updateRootPath);
                    DeskBox.Platform.CustomWidgetStorageFileOps.ReplaceTextFileAtomically(
                        _blockedVersionsPath,
                        string.Join(Environment.NewLine, next.OrderBy(v => v, StringComparer.OrdinalIgnoreCase)));
                }
            }
            catch (Exception ex)
            {
                App.Log($"[Update] Failed to persist blocked versions: {ex.Message}");
            }
        }

        if (string.Equals(
                Path.GetFullPath(_updateRootPath),
                Path.GetFullPath(DeskBoxDataPathService.Current.UpdatesDirectory),
                StringComparison.OrdinalIgnoreCase))
        {
            UpdateSharedBlockedVersions(next);
        }
    }

    internal bool IsKnownBlockedVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        string normalized = AppUpdateManifest.NormalizeVersionToken(version);
        lock (_blockedVersionsGate)
        {
            if (_cachedBlockedVersions is null)
            {
                var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(_blockedVersionsPath))
                    {
                        foreach (string line in File.ReadAllLines(_blockedVersionsPath))
                        {
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                loaded.Add(AppUpdateManifest.NormalizeVersionToken(line));
                            }
                        }
                    }
                }
                catch
                {
                }

                _cachedBlockedVersions = loaded;
            }

            return _cachedBlockedVersions.Contains(normalized);
        }
    }

    private static void UpdateSharedBlockedVersions(IEnumerable<string>? blockedVersions)
    {
        var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (blockedVersions is not null)
        {
            foreach (string raw in blockedVersions)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    next.Add(AppUpdateManifest.NormalizeVersionToken(raw));
                }
            }
        }

        Volatile.Write(ref s_sharedBlockedVersions, next);
    }

    internal static string GetInstallerFileName(Uri downloadUri, string version)
    {
        string fileName = Path.GetFileName(downloadUri.LocalPath);
        return string.IsNullOrWhiteSpace(fileName) ||
            !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? $"DeskBox_Setup_{SanitizePathSegment(version)}_{CurrentInstallerArchitectureSuffix}.exe"
            : SanitizeFileName(fileName);
    }

    internal static string GetInstallerArchitectureSuffix(Architecture architecture)
    {
        return architecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => string.Empty
        };
    }

    private static string SanitizePathSegment(string value)
    {
        string sanitized = SanitizeFileName(value);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "latest";
        }

        // "." and ".." survive the filename sanitizer (dots are legal name
        // chars) but combine into path traversal; a remote version string
        // must never resolve outside the update root.
        return sanitized is "." or ".." ? "_" : sanitized;
    }

    private static string SanitizeFileName(string value)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(ch => invalidChars.Contains(ch) ? '_' : ch));
    }

    private static string NormalizeSha256(string sha256)
    {
        return sha256.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
    }

    private static bool IsInstallerAsset(GitHubReleaseAsset asset)
    {
        return IsInstallerAssetName(asset.Name, CurrentInstallerArchitectureSuffix);
    }

    internal static bool IsInstallerAssetName(string assetName, string architectureSuffix)
    {
        return !string.IsNullOrWhiteSpace(architectureSuffix) &&
            assetName.StartsWith("DeskBox_Setup_", StringComparison.OrdinalIgnoreCase) &&
            assetName.EndsWith($"_{architectureSuffix}.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInstallerDownloadCompatibleWithArchitecture(
        string downloadUrl,
        string architectureSuffix)
    {
        if (string.IsNullOrWhiteSpace(architectureSuffix) ||
            !Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        string fileName = Path.GetFileName(uri.LocalPath);
        if (!fileName.StartsWith("DeskBox_Setup_", StringComparison.OrdinalIgnoreCase))
        {
            // Keep compatibility with a server endpoint that returns a
            // redirect or content-disposition filename instead of exposing
            // the final installer name in the URL.
            return true;
        }

        return fileName.EndsWith($"_{architectureSuffix}.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractSha256FromDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return string.Empty;
        }

        const string prefix = "sha256:";
        string value = digest.Trim();
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[prefix.Length..];
        }

        return IsSha256Hex(value) ? NormalizeSha256(value) : string.Empty;
    }

    private static string ExtractSha256FromText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        foreach (var token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string normalized = NormalizeSha256(token);
            if (IsSha256Hex(normalized))
            {
                return normalized;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// R1-059: streams the file and compares its SHA256 against the expected
    /// hex digest. False means "do not launch this" — either the content
    /// changed or the file could not be read.
    /// </summary>
    internal static async Task<bool> TryVerifyInstallerHashAsync(
        string installerPath,
        string expectedSha256)
    {
        try
        {
            await using var stream = new FileStream(
                installerPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1024 * 128,
                useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1024 * 128];
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer)) > 0)
            {
                hash.AppendData(buffer, 0, bytesRead);
            }

            return string.Equals(
                Convert.ToHexString(hash.GetHashAndReset()),
                NormalizeSha256(expectedSha256),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log($"[Update] Installer hash verification could not read '{installerPath}': {ex.Message}");
            return false;
        }
    }

    private static bool IsSha256Hex(string value)
    {
        return value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    // R20-S10-02: durable home for the download-time digest. The updater must
    // never be asked to run an installer whose digest nobody remembers.
    internal static string InstallerSidecarPath(string installerPath) => installerPath + ".sha256";

    private static void WriteInstallerSidecarHash(string installerPath, string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256))
        {
            return;
        }

        try
        {
            File.WriteAllText(InstallerSidecarPath(installerPath), NormalizeSha256(sha256));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log($"[Update] Could not persist the installer digest beside '{installerPath}': {ex.Message}");
        }
    }

    internal static string ReadInstallerSidecarHash(string installerPath)
    {
        try
        {
            string sidecar = InstallerSidecarPath(installerPath);
            if (!File.Exists(sidecar))
            {
                return string.Empty;
            }

            string raw = File.ReadAllText(sidecar).Trim();
            return IsSha256Hex(raw) ? NormalizeSha256(raw) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log($"[Update] Could not read the installer digest beside '{installerPath}': {ex.Message}");
            return string.Empty;
        }
    }

    private static string NormalizeVersionText(string value)
    {
        string normalized = value.Trim();
        return normalized.StartsWith('v') || normalized.StartsWith('V')
            ? normalized[1..]
            : normalized;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class GitHubReleaseResponse
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = string.Empty;

        [JsonPropertyName("body")]
        public string Body { get; set; } = string.Empty;

        public GitHubReleaseAsset[] Assets { get; set; } = [];
    }

    private sealed class GitHubReleaseAsset
    {
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;

        public long Size { get; set; }

        public string Digest { get; set; } = string.Empty;
    }

    [JsonSourceGenerationOptions(
        JsonSerializerDefaults.Web,
        GenerationMode = JsonSourceGenerationMode.Metadata,
        PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(AppUpdateManifest), TypeInfoPropertyName = "UpdateManifest")]
    [JsonSerializable(typeof(GitHubReleaseResponse), TypeInfoPropertyName = "GitHubRelease")]
    private sealed partial class AppUpdateJsonContext : JsonSerializerContext
    {
    }
}
