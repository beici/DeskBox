using DeskBox.Controls;
using DeskBox.Platform;
using DeskBox.Services;
using System.Collections.Concurrent;
using System.Text;

namespace DeskBox.Helpers;

/// <summary>
/// Coordinates bounded network reachability probes for outbound Shell file drag
/// payloads and suppresses expected Desktop arrival paths so auto-organization
/// does not immediately re-absorb files the user intentionally dropped onto Desktop.
/// </summary>
internal static class DesktopOutboundDropCoordinator
{
    private const int NetworkProbeQueueTimeoutMs = 250;
    private const int DropOriginPolicyCacheTtlMs = 5_000;
    private const int MaxDropOriginPolicyCacheEntries = 128;
    private const int MaxDropOriginPolicyPrewarms = 3;
    private static readonly BoundedStaOperationRunner s_networkProbeRunner = new(
        maxConcurrency: 1,
        maxQueued: 2,
        queueTimeout: TimeSpan.FromMilliseconds(NetworkProbeQueueTimeoutMs),
        threadName: "DeskBox.NetworkPathProbe");
    private static readonly ConcurrentDictionary<string, CachedDropOriginPolicy>
        s_dropOriginPolicyCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte>
        s_dropOriginPolicyProbesInFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim s_dropOriginPolicyPrewarmAdmission =
        new(MaxDropOriginPolicyPrewarms, MaxDropOriginPolicyPrewarms);

    private sealed record CachedDropOriginPolicy(
        DropOriginPolicySnapshot Snapshot,
        long ExpiresTick64);

    /// <summary>
    /// Lexical-only network candidate check. Filesystem attributes, mapped-drive
    /// type, and reparse targets are inspected only by the bounded STA runner.
    /// </summary>
    internal static bool IsFastNetworkCandidatePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path.StartsWith(@"\\", StringComparison.Ordinal);
    }

    internal static bool MightTouchNetworkPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return IsFastNetworkCandidatePath(path);
    }

    internal static bool HasReparsePointComponent(string path)
    {
        try
        {
            string fullPath = Path.GetFullPath(path.Trim());
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return true;
            }

            string current = root;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            foreach (string segment in fullPath[root.Length..].Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                FileAttributes attributes;
                try
                {
                    // Read the component itself, then stop before a child can
                    // traverse through a reparse target.
                    attributes = File.GetAttributes(current);
                }
                catch (FileNotFoundException)
                {
                    return false;
                }
                catch (DirectoryNotFoundException)
                {
                    return false;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            // Route uncertain paths to the bounded worker and fail closed there.
            return true;
        }
    }

    internal enum BoundedPathProbeStatus
    {
        Completed,
        TimedOut,
        QueueSaturated,
        Failed,
        Cancelled
    }

    internal readonly record struct BoundedSourcePathProbeResult(
        BoundedPathProbeStatus Status,
        string[] ExistingPaths,
        bool ContainsNetworkPath = false,
        string[]? ExistingDirectories = null);

    internal readonly record struct BoundedProbeExecutionResult<T>(
        BoundedPathProbeStatus Status,
        T? Value = default);

    internal readonly record struct SourcePolicyProbeSnapshot(
        SourceOriginSnapshot Origin,
        bool IsProtectedCopyOnly);

    internal readonly record struct DropOriginPolicySnapshot(
        SourcePolicyProbeSnapshot SourcePolicy,
        bool SameVolume);

    internal readonly record struct BoundedMissingPathProbeResult(
        BoundedPathProbeStatus Status,
        string[] MissingPaths,
        bool ContainsNetworkOrReparsePath = false);

    internal readonly record struct ElevatedSourcePreparationResult(
        BoundedPathProbeStatus Status,
        string[] ExistingPaths,
        string[] ExistingDirectories,
        SourcePolicyProbeSnapshot? SourcePolicy);

    internal static async Task<ElevatedSourcePreparationResult> PrepareElevatedSourcesAsync(
        IReadOnlyList<string> sourcePaths,
        int timeoutMs,
        string probeName,
        CancellationToken cancellationToken = default)
    {
        string[] snapshot = sourcePaths.ToArray();
        BoundedProbeExecutionResult<ElevatedSourcePreparationResult> result =
            await RunBoundedStaOperationAsync(
                () =>
                {
                    var existing = new List<string>(snapshot.Length);
                    var directories = new List<string>();
                    bool touchesNetwork = false;
                    foreach (string path in snapshot)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                        {
                            continue;
                        }

                        bool mayReachNetwork = IsFastNetworkCandidatePath(path) ||
                            FileService.IsNetworkVolumePath(path) ||
                            HasReparsePointComponent(path);
                        touchesNetwork |= mayReachNetwork;
                        if (PathExistsSafely(path, out bool isDirectory))
                        {
                            existing.Add(path);
                            if (isDirectory)
                            {
                                directories.Add(path);
                            }
                        }
                    }

                    SourceOriginSnapshot origin = PathOriginClassifier.ClassifySources(existing);
                    bool protectedCopyOnly =
                        FileItemDragPackage.IsProtectedCopyOnlySource(existing) ||
                        DriveMediaInterop.ContainsProtectedInboundCopySource(existing);
                    return new ElevatedSourcePreparationResult(
                        BoundedPathProbeStatus.Completed,
                        [.. existing],
                        [.. directories],
                        new SourcePolicyProbeSnapshot(origin, protectedCopyOnly));
                },
                timeoutMs,
                probeName,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.Status == BoundedPathProbeStatus.Completed && result.Value is { } value
            ? value with { Status = BoundedPathProbeStatus.Completed }
            : new ElevatedSourcePreparationResult(result.Status, [], [], null);
    }

    internal static Task<BoundedProbeExecutionResult<SourcePolicyProbeSnapshot>>
        ProbeSourcePolicyAsync(
            IReadOnlyList<string> sourcePaths,
            int timeoutMs,
            string probeName)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        return RunBoundedStaOperationAsync(
            () =>
            {
                SourceOriginSnapshot origin = PathOriginClassifier.ClassifySources(paths);
                bool protectedCopyOnly =
                    FileItemDragPackage.IsProtectedCopyOnlySource(paths) ||
                    DriveMediaInterop.ContainsProtectedInboundCopySource(paths);
                return new SourcePolicyProbeSnapshot(origin, protectedCopyOnly);
            },
            timeoutMs,
            probeName);
    }

    internal static Task<BoundedProbeExecutionResult<DropOriginPolicySnapshot>>
        ProbeDropOriginPolicyAsync(
            IReadOnlyList<string> sourcePaths,
            string destinationPath,
            int timeoutMs,
            string probeName)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        return RunBoundedStaOperationAsync(
            () =>
            {
                SourceOriginSnapshot origin = PathOriginClassifier.ClassifySources(paths);
                bool protectedCopyOnly =
                    FileItemDragPackage.IsProtectedCopyOnlySource(paths) ||
                    DriveMediaInterop.ContainsProtectedInboundCopySource(paths);
                bool sameVolume = paths.Length == 0 ||
                    (!string.IsNullOrWhiteSpace(destinationPath) &&
                     PathOriginClassifier.AreAllOnSameVolume(paths, destinationPath));
                return new DropOriginPolicySnapshot(
                    new SourcePolicyProbeSnapshot(origin, protectedCopyOnly),
                    sameVolume);
            },
            timeoutMs,
            probeName);
    }

    /// <summary>Reads only a completed, short-lived hover snapshot. This method never probes the filesystem.</summary>
    internal static bool TryGetCachedDropOriginPolicy(
        IReadOnlyList<string> sourcePaths,
        string destinationPath,
        out DropOriginPolicySnapshot snapshot)
    {
        snapshot = default;
        string key = CreateDropOriginPolicyCacheKey(sourcePaths, destinationPath);
        if (!s_dropOriginPolicyCache.TryGetValue(key, out CachedDropOriginPolicy? cached))
        {
            return false;
        }

        if (Environment.TickCount64 >= cached.ExpiresTick64)
        {
            s_dropOriginPolicyCache.TryRemove(key, out _);
            return false;
        }

        snapshot = cached.Snapshot;
        return true;
    }

    /// <summary>Starts at most one bounded STA policy probe for this hover key and returns immediately.</summary>
    internal static void RequestDropOriginPolicyPrewarm(
        IReadOnlyList<string> sourcePaths,
        string destinationPath)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        if (paths.Length == 0)
        {
            return;
        }

        string key = CreateDropOriginPolicyCacheKey(paths, destinationPath);
        if (TryGetCachedDropOriginPolicy(paths, destinationPath, out _) ||
            !s_dropOriginPolicyPrewarmAdmission.Wait(0))
        {
            return;
        }

        if (!s_dropOriginPolicyProbesInFlight.TryAdd(key, 0))
        {
            s_dropOriginPolicyPrewarmAdmission.Release();
            return;
        }

        _ = CompleteDropOriginPolicyPrewarmAsync(key, paths, destinationPath);
    }

    private static async Task CompleteDropOriginPolicyPrewarmAsync(
        string key,
        string[] sourcePaths,
        string destinationPath)
    {
        try
        {
            BoundedProbeExecutionResult<DropOriginPolicySnapshot> result =
                await ProbeDropOriginPolicyAsync(
                    sourcePaths,
                    destinationPath,
                    timeoutMs: 1_000,
                    probeName: "drag-hover-origin-policy").ConfigureAwait(false);
            if (result.Status != BoundedPathProbeStatus.Completed)
            {
                return;
            }

            DropOriginPolicySnapshot snapshot = result.Value;

            if (s_dropOriginPolicyCache.Count >= MaxDropOriginPolicyCacheEntries)
            {
                long now = Environment.TickCount64;
                foreach (KeyValuePair<string, CachedDropOriginPolicy> entry in s_dropOriginPolicyCache)
                {
                    if (now >= entry.Value.ExpiresTick64)
                    {
                        s_dropOriginPolicyCache.TryRemove(entry.Key, out _);
                    }
                }

                if (s_dropOriginPolicyCache.Count >= MaxDropOriginPolicyCacheEntries)
                {
                    s_dropOriginPolicyCache.Clear();
                }
            }

            s_dropOriginPolicyCache[key] = new CachedDropOriginPolicy(
                snapshot,
                Environment.TickCount64 + DropOriginPolicyCacheTtlMs);
        }
        catch (Exception ex)
        {
            App.LogVerbose(
                $"[DragProtocol] drag-hover origin policy prewarm failed: {ex.Message}");
        }
        finally
        {
            s_dropOriginPolicyProbesInFlight.TryRemove(key, out _);
            s_dropOriginPolicyPrewarmAdmission.Release();
        }
    }

    private static string CreateDropOriginPolicyCacheKey(
        IReadOnlyList<string> sourcePaths,
        string destinationPath)
    {
        var builder = new StringBuilder();
        AppendCacheKeyPart(builder, destinationPath);
        foreach (string path in sourcePaths)
        {
            AppendCacheKeyPart(builder, path);
        }

        return builder.ToString();
    }

    private static void AppendCacheKeyPart(StringBuilder builder, string? value)
    {
        string part = value?.Trim() ?? string.Empty;
        builder.Append(part.Length).Append(':').Append(part).Append(';');
    }

    internal static Task<BoundedProbeExecutionResult<bool>> ProbeSameVolumeAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationPath,
        int timeoutMs,
        string probeName)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        return RunBoundedStaOperationAsync(
            () => PathOriginClassifier.AreAllOnSameVolume(paths, destinationPath),
            timeoutMs,
            probeName);
    }

    internal static Task<BoundedProbeExecutionResult<bool>> ProbeUnsafeDirectoryTransferAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationPath,
        int timeoutMs,
        string probeName)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        return RunBoundedStaOperationAsync(
            () => FileService.IsUnsafeDirectoryTransfer(paths, destinationPath),
            timeoutMs,
            probeName);
    }

    internal static async Task<bool> AreAllSourcesDirectlyInDirectoryResolvedAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationPath,
        int timeoutMs,
        string probeName)
    {
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            return false;
        }

        BoundedProbeExecutionResult<bool> result = await RunBoundedStaOperationAsync(
            () => paths.All(path => FileService.IsEntryDirectlyInDirectoryResolved(
                path,
                destinationPath)),
            timeoutMs,
            probeName);
        return result.Status != BoundedPathProbeStatus.Completed || result.Value is true;
    }

    internal static BoundedSourcePathProbeResult FilterExistingPathsWithBoundedNetworkProbe(
        IReadOnlyList<string> sourcePaths,
        int timeoutMs = 650)
    {
        return FilterExistingPathsWithBoundedNetworkProbeAsync(
                sourcePaths,
                timeoutMs)
            .GetAwaiter()
            .GetResult();
    }

    internal static async Task<BoundedSourcePathProbeResult> FilterExistingPathsWithBoundedNetworkProbeAsync(
        IReadOnlyList<string> sourcePaths,
        int timeoutMs = 650)
    {
        if (sourcePaths.Count == 0)
        {
            return new BoundedSourcePathProbeResult(
                BoundedPathProbeStatus.Completed,
                []);
        }

        string[] snapshot = sourcePaths.ToArray();
        BoundedProbeExecutionResult<(
            string[] ExistingPaths,
            bool ContainsNetworkPath,
            string[] ExistingDirectories)> probe =
            await RunBoundedStaOperationAsync<(
                string[] ExistingPaths,
                bool ContainsNetworkPath,
                string[] ExistingDirectories)>(
                () =>
                {
                    var existing = new List<string>(snapshot.Length);
                    var existingDirectories = new List<string>();
                    bool containsNetworkPath = false;
                    foreach (string path in snapshot)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                        {
                            continue;
                        }

                        bool mayReachNetwork = IsFastNetworkCandidatePath(path) ||
                            FileService.IsNetworkVolumePath(path) ||
                            HasReparsePointComponent(path);
                        containsNetworkPath |= mayReachNetwork;
                        if (PathExistsSafely(path, out bool isDirectory))
                        {
                            existing.Add(path);
                            if (isDirectory)
                            {
                                existingDirectories.Add(path);
                            }
                        }
                    }

                    return ([.. existing], containsNetworkPath, [.. existingDirectories]);
                },
                timeoutMs,
                "source-path").ConfigureAwait(false);
        if (probe.Status != BoundedPathProbeStatus.Completed)
        {
            return new BoundedSourcePathProbeResult(probe.Status, []);
        }

        var value = probe.Value;

        return new BoundedSourcePathProbeResult(
            BoundedPathProbeStatus.Completed,
            value.ExistingPaths,
            value.ContainsNetworkPath,
            value.ExistingDirectories);
    }

    /// <summary>
    /// Confirms disappeared direct children by enumerating each parent on the shared STA.
    /// If any candidate reaches a network volume or reparse point, no path is reported missing.
    /// </summary>
    internal static async Task<BoundedMissingPathProbeResult> FindConfirmedMissingPathsAsync(
        IReadOnlyCollection<string> candidatePaths,
        int timeoutMs,
        string probeName,
        CancellationToken cancellationToken = default)
    {
        string[] snapshot = candidatePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (snapshot.Length == 0)
        {
            return new BoundedMissingPathProbeResult(
                BoundedPathProbeStatus.Completed,
                []);
        }

        BoundedProbeExecutionResult<(string[] MissingPaths, bool ContainsNetworkOrReparsePath)> result =
            await RunBoundedStaOperationAsync(
                () =>
                {
                    string[] fullPaths = snapshot.Select(Path.GetFullPath).ToArray();
                    foreach (string path in fullPaths)
                    {
                        if (IsFastNetworkCandidatePath(path) ||
                            FileService.IsNetworkVolumePath(path) ||
                            HasReparsePointComponent(path))
                        {
                            return (Array.Empty<string>(), true);
                        }
                    }

                    var missing = new List<string>();
                    foreach (IGrouping<string, string> group in fullPaths
                                 .GroupBy(
                                     static path => Path.GetDirectoryName(path) ?? string.Empty,
                                     StringComparer.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(group.Key))
                        {
                            throw new IOException("A source path has no parent directory.");
                        }

                        HashSet<string> entries = Directory.EnumerateFileSystemEntries(group.Key)
                            .Select(Path.GetFullPath)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (string path in group)
                        {
                            if (!entries.Contains(path) && !PathExistsSafely(path, out _))
                            {
                                missing.Add(path);
                            }
                        }
                    }

                    return (missing.ToArray(), false);
                },
                timeoutMs,
                probeName,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.Status == BoundedPathProbeStatus.Completed && result.Value is { } value
            ? new BoundedMissingPathProbeResult(
                BoundedPathProbeStatus.Completed,
                value.MissingPaths,
                value.ContainsNetworkOrReparsePath)
            : new BoundedMissingPathProbeResult(
                result.Status,
                []);
    }

    private static bool PathExistsSafely(string path, out bool isDirectory)
    {
        try
        {
            isDirectory = Directory.Exists(path);
            return isDirectory || File.Exists(path);
        }
        catch
        {
            isDirectory = false;
            return false;
        }
    }

    internal static async Task<BoundedProbeExecutionResult<T>> RunBoundedStaOperationAsync<T>(
        Func<T> probe,
        int timeoutMs,
        string probeName,
        Action<T>? discardLateResult = null,
        CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completionGate = new object();
        bool callerAbandoned = false;
        bool hasCompletedValue = false;
        T? completedValue = default;
        T ExecuteProbe()
        {
            T value = probe();
            bool discard;
            lock (completionGate)
            {
                discard = callerAbandoned;
                if (discard)
                {
                    completedValue = default;
                    hasCompletedValue = false;
                }
                else
                {
                    completedValue = value;
                    hasCompletedValue = true;
                }
            }

            if (discard)
            {
                try
                {
                    discardLateResult?.Invoke(value);
                }
                catch (Exception ex)
                {
                    App.Log(
                        $"[DragProtocol] bounded {probeName} late-result cleanup failed on its STA: " +
                        ex.Message);
                }

                return default!;
            }

            return value;
        }

        Task<StaOperationResult<T>> pending = s_networkProbeRunner.RunAsync(
            ExecuteProbe,
            cancellation.Token);
        Task timeout = Task.Delay(Math.Max(1, timeoutMs));
        Task cancelled = cancellationToken.CanBeCanceled
            ? Task.Delay(Timeout.Infinite, cancellationToken)
            : Task.Delay(Timeout.Infinite);
        Task finished = await Task.WhenAny(pending, timeout, cancelled).ConfigureAwait(false);
        if (!ReferenceEquals(finished, pending))
        {
            lock (completionGate)
            {
                if (hasCompletedValue)
                {
                    T value = completedValue!;
                    completedValue = default;
                    hasCompletedValue = false;
                    return new BoundedProbeExecutionResult<T>(
                        BoundedPathProbeStatus.Completed,
                        value);
                }

                callerAbandoned = true;
            }

            cancellation.Cancel();
            ObserveLateProbeFailure(pending, probeName);
            if (ReferenceEquals(finished, cancelled))
            {
                return new BoundedProbeExecutionResult<T>(
                    BoundedPathProbeStatus.Cancelled);
            }

            App.LogVerbose(
                $"[DragProtocol] bounded {probeName} probe timed out; " +
                "any started operation retains its STA slot until completion");
            return new BoundedProbeExecutionResult<T>(
                BoundedPathProbeStatus.TimedOut);
        }

        try
        {
            StaOperationResult<T> result = await pending.ConfigureAwait(false);
            if (!result.Started)
            {
                App.LogVerbose(
                    $"[DragProtocol] bounded {probeName} probe rejected because " +
                    "the shared STA queue is saturated");
                return new BoundedProbeExecutionResult<T>(
                    BoundedPathProbeStatus.QueueSaturated);
            }

            return new BoundedProbeExecutionResult<T>(
                BoundedPathProbeStatus.Completed,
                result.Value);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                return new BoundedProbeExecutionResult<T>(
                    BoundedPathProbeStatus.Cancelled);
            }

            App.Log(
                $"[DragProtocol] bounded {probeName} probe failed: {ex.Message}");
            return new BoundedProbeExecutionResult<T>(
                BoundedPathProbeStatus.Failed);
        }
    }

    private static void ObserveLateProbeFailure<T>(
        Task<StaOperationResult<T>> probeTask,
        string probeName)
    {
        _ = probeTask.ContinueWith(
            static (completed, state) =>
            {
                var pending = (Task<StaOperationResult<T>>)completed;
                Exception? error = pending.Exception?.GetBaseException();
                if (error is not null)
                {
                    App.Log(
                        $"[DragProtocol] bounded {state} probe failed after its caller timed out: " +
                        error.Message);
                    return;
                }

            },
            probeName,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal static nint TryCreateShellDataObjectWithTimeout(
        IReadOnlyList<string> sourcePaths,
        int timeoutMs) =>
        TryCreateShellDataObjectWithTimeout(sourcePaths, timeoutMs, out _);

    internal static nint TryCreateShellDataObjectWithTimeout(
        IReadOnlyList<string> sourcePaths,
        int timeoutMs,
        out string[] resolvedPhysicalPaths,
        bool networkReachabilityVerified = false)
    {
        resolvedPhysicalPaths = [];
        if (networkReachabilityVerified)
        {
            return TryCreateShellDataObjectSafe(sourcePaths, out resolvedPhysicalPaths);
        }

        bool touchesNetwork = false;
        for (int i = 0; i < sourcePaths.Count; i++)
        {
            string? path = sourcePaths[i];
            if (!string.IsNullOrWhiteSpace(path) && MightTouchNetworkPath(path))
            {
                touchesNetwork = true;
                break;
            }
        }

        if (!touchesNetwork)
        {
            return TryCreateShellDataObjectSafe(sourcePaths, out resolvedPhysicalPaths);
        }

        // Warm and bound SMB / \\wsl / mapped-network / network-reparse reachability on
        // a background STA thread so CreateShellDataObject itself always runs on the calling
        // UI STA thread (keeping Shell COM proxies apartment-safe without freezing).
        BoundedSourcePathProbeResult probe = FilterExistingPathsWithBoundedNetworkProbe(
            sourcePaths,
            timeoutMs);
        if (probe.Status != BoundedPathProbeStatus.Completed ||
            probe.ExistingPaths.Length != sourcePaths.Count)
        {
            return 0;
        }

        return TryCreateShellDataObjectSafe(probe.ExistingPaths, out resolvedPhysicalPaths);
    }

    private static nint TryCreateShellDataObjectSafe(
        IReadOnlyList<string> sourcePaths,
        out string[] resolvedPhysicalPaths)
    {
        resolvedPhysicalPaths = [];
        try
        {
            return NativeShellFileDragProvider.CreateShellDataObject(
                sourcePaths,
                out resolvedPhysicalPaths);
        }
        catch (Exception ex)
        {
            App.Log($"[DragProtocol] CreateShellDataObject failed: {ex.Message}");
            return 0;
        }
    }

    internal static Task<bool> IsDestinationDirectoryReachableAsync(
        string? destinationFolder,
        int timeoutMs = 450)
    {
        if (string.IsNullOrWhiteSpace(destinationFolder))
        {
            return Task.FromResult(false);
        }

        return IsDestinationDirectoryReachableCoreAsync(
            destinationFolder,
            timeoutMs);
    }

    private static async Task<bool> IsDestinationDirectoryReachableCoreAsync(
        string destinationFolder,
        int timeoutMs)
    {
        BoundedProbeExecutionResult<bool> result = await RunBoundedStaOperationAsync(
            () => Directory.Exists(destinationFolder),
            timeoutMs,
            "destination-directory").ConfigureAwait(false);
        return result.Status == BoundedPathProbeStatus.Completed &&
               result.Value is true;
    }

    internal static bool IsUserDesktopPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        string userDesktop = Environment.GetFolderPath(
            Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(userDesktop))
        {
            return false;
        }

        try
        {
            string normalizedFolder = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(folderPath.Trim()));
            string normalizedDesktop = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(userDesktop.Trim()));
            return string.Equals(
                normalizedFolder,
                normalizedDesktop,
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static async Task SuppressDesktopArrivalsAsync(
        SettingsService? settingsService,
        OrganizerService? organizerService,
        IReadOnlyCollection<string> sourcePaths,
        string sourceTag)
    {
        if (organizerService is not null && sourcePaths.Count > 0)
        {
            // User explicitly dragged items onto a chosen desktop location:
            // clear any pre-organization coordinates so a later move or
            // refresh never pulls them back to an older spot.
            organizerService.DesktopIconPositions?.ForgetEntriesInBackground(sourcePaths);
        }

        if (settingsService is null ||
            organizerService is null ||
            sourcePaths.Count == 0 ||
            !settingsService.Settings.DesktopOrganization.DesktopAutoOrganizationEnabled)
        {
            return;
        }

        try
        {
            TimeSpan organizationDelay = DesktopAutoOrganizationPolicy.GetDelay(
                settingsService.Settings);
            string userDesktop = Environment.GetFolderPath(
                Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(userDesktop))
            {
                return;
            }

            // Desktop auto-organization monitors only the user's personal Desktop,
            // never CommonDesktopDirectory. Restricting candidates to the personal
            // desktop and the active culture + English copy/shortcut names prevents
            // multi-file drags (16+ items) from overflowing MaxEntries and evicting
            // their own claims.
            BoundedSourcePathProbeResult sourceProbe =
                await FilterExistingPathsWithBoundedNetworkProbeAsync(
                    sourcePaths.ToArray(),
                    timeoutMs: 650);
            bool probeCompleted =
                sourceProbe.Status == BoundedPathProbeStatus.Completed;
            var existingPaths = probeCompleted
                ? new HashSet<string>(
                    sourceProbe.ExistingPaths,
                    StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existingDirectories = probeCompleted
                ? new HashSet<string>(
                    sourceProbe.ExistingDirectories ?? [],
                    StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var arrivals = new List<(string SourcePath, string DestinationPath)>(
                sourcePaths.Count * 8);
            foreach (string sourcePath in sourcePaths)
            {
                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    continue;
                }

                string name = Path.GetFileName(sourcePath.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                bool existsAsDirectory = existingDirectories.Contains(sourcePath);
                bool existsAsFile = existingPaths.Contains(sourcePath) && !existsAsDirectory;
                if (existsAsDirectory || existsAsFile || !name.Contains('.'))
                {
                    foreach (string candidateName in GetDesktopArrivalNameCandidates(name, existsAsDirectory))
                    {
                        arrivals.Add((sourcePath, Path.Combine(userDesktop, candidateName)));
                    }
                }
                else
                {
                    // Same-volume Move can relocate a dotted folder (e.g. "Project.v2")
                    // before DropCompleted runs; when the source is already gone, claim
                    // both file- and directory-style conflict names.
                    var perSourceSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string candidateName in GetDesktopArrivalNameCandidates(name, isDirectory: false)
                        .Concat(GetDesktopArrivalNameCandidates(name, isDirectory: true)))
                    {
                        if (perSourceSeen.Add(candidateName))
                        {
                            arrivals.Add((sourcePath, Path.Combine(userDesktop, candidateName)));
                        }
                    }
                }
            }

            if (arrivals.Count == 0)
            {
                return;
            }

            organizerService.AutoOrganizationSuppressions.SuppressDraggedArrivals(
                arrivals,
                organizationDelay);
            App.LogVerbose(
                $"[DragProtocol] stage=DesktopArrivalSuppressed " +
                $"source={sourceTag} names={arrivals.Count}");
        }
        catch (Exception ex)
        {
            App.Log(
                $"[DragProtocol] Desktop arrival suppression failed " +
                $"source={sourceTag}: {ex.Message}");
        }
    }

    internal static IEnumerable<string> GetDesktopArrivalNameCandidates(
        string name,
        bool isDirectory,
        string? uiLanguageName = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(List<string> target, string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
            {
                target.Add(value);
            }
        }

        var results = new List<string>(10);
        AddIfNew(results, name);

        string activeCulture = !string.IsNullOrWhiteSpace(uiLanguageName)
            ? uiLanguageName
            : System.Globalization.CultureInfo.CurrentUICulture.Name;
        (string? localizedCopySuffix, string? localizedShortcutSuffix) =
            ResolveLocalizedSuffixesForCulture(activeCulture);

        string stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        string extension = isDirectory ? string.Empty : Path.GetExtension(name);
        if (string.IsNullOrEmpty(stem))
        {
            stem = name;
            extension = string.Empty;
        }

        AddIfNew(results, $"{stem} (2){extension}");
        AddIfNew(results, $"{stem} (3){extension}");
        AddIfNew(results, $"{stem} - Copy{extension}");
        if (!string.IsNullOrEmpty(localizedCopySuffix))
        {
            AddIfNew(results, $"{stem}{localizedCopySuffix}{extension}");
        }

        // Alt+Drag / Ctrl+Shift+Drag creates a .lnk shortcut on Desktop.
        if (!string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            AddIfNew(results, $"{name}.lnk");
            AddIfNew(results, $"{stem}.lnk");
            AddIfNew(results, $"{stem} - Shortcut.lnk");
            if (!string.IsNullOrEmpty(localizedShortcutSuffix))
            {
                AddIfNew(results, $"{stem}{localizedShortcutSuffix}.lnk");
                AddIfNew(results, $"{name}{localizedShortcutSuffix}.lnk");
            }
        }

        return results;
    }

    private static readonly (string CulturePrefix, string CopySuffix, string? ShortcutSuffix)[] LocalizedCultureSuffixes =
    [
        ("zh-TW", " - 複製", " - 捷徑"),
        ("zh-HK", " - 複製", " - 捷徑"),
        ("zh-Hant", " - 複製", " - 捷徑"),
        ("zh", " - 副本", " - 快捷方式"),
        ("ja", " - コピー", " - ショートカット"),
        ("ko", " - 복사본", " - 바로 가기"),
        ("de", " - Kopie", " - Verknüpfung"),
        ("fr", " - Copie", " - Raccourci"),
        ("es", " - Copia", null),
        ("pt", " - Cópia", null),
        ("ru", " - копия", null),
        ("ar", " - نسخة", null),
        ("hi", " - प्रतिलिपि", null),
        ("bn", " - প্রতিलिपि", null),
    ];

    private static (string? CopySuffix, string? ShortcutSuffix) ResolveLocalizedSuffixesForCulture(
        string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
        {
            return (null, null);
        }

        foreach ((string prefix, string copySuffix, string? shortcutSuffix) in LocalizedCultureSuffixes)
        {
            if (cultureName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (copySuffix, shortcutSuffix);
            }
        }

        return (null, null);
    }

    internal static IEnumerable<string> GetAllArrivalNameCandidates(string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string candidate in GetArrivalNameCandidates(name, isDirectory: false))
        {
            if (seen.Add(candidate))
            {
                yield return candidate;
            }
        }

        if (name.Contains('.'))
        {
            foreach (string dirCandidate in GetArrivalNameCandidates(name, isDirectory: true))
            {
                if (seen.Add(dirCandidate))
                {
                    yield return dirCandidate;
                }
            }
        }
    }

    private static readonly string[] LocalizedCopySuffixes =
    [
        " - Copy",
        " - 副本",
        " - 複製",
        " - コピー",
        " - 복사본",
        " - Kopie",
        " - Copie",
        " — Copie",
        " - Copia",
        " - Cópia",
        " - копия",
        " - نسخة",
        " - प्रतिलिपि",
        " - প্রতিলিপি",
    ];

    internal static IEnumerable<string> GetArrivalNameCandidates(
        string name,
        bool isDirectory = false)
    {
        yield return name;
        if (isDirectory)
        {
            yield return $"{name} (2)";
            yield return $"{name} (3)";
            foreach (string copySuffix in LocalizedCopySuffixes)
            {
                yield return $"{name}{copySuffix}";
            }

            yield break;
        }

        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        if (string.IsNullOrEmpty(stem))
        {
            yield return $"{name} (2)";
            yield return $"{name} (3)";
            foreach (string copySuffix in LocalizedCopySuffixes)
            {
                yield return $"{name}{copySuffix}";
            }

            yield break;
        }

        yield return $"{stem} (2){extension}";
        yield return $"{stem} (3){extension}";
        foreach (string copySuffix in LocalizedCopySuffixes)
        {
            yield return $"{stem}{copySuffix}{extension}";
        }

        if (!string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            yield return $"{name}.lnk";
            yield return $"{stem}.lnk";
            yield return $"{stem} - Shortcut.lnk";
        }
    }
}
