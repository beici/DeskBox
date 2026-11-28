using DeskBox.Helpers;
using DeskBox.Models;
using DeskBox.Platform;
using DeskBox.Services;
using DeskBox.Services.DragDrop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DeskBox.Controls;

public readonly record struct FileItemDragPackageResult(
    IReadOnlyList<string> SourcePaths,
    bool HasStorageItems,
    bool UsesNativeShellDataObject,
    IReadOnlyList<string>? PhysicalPaths = null,
    bool IsProtectedCopyOnly = false,
    bool IsDefaultCopySpecialMedia = false,
    bool ContainsAppExecutionAlias = false,
    bool ContainsNetworkPath = false);

/// <summary>
/// Creates the common file-item drag payload. Hosts remain responsible for
/// deciding which items are dragged and how the completed drop is reconciled.
/// </summary>
public static class FileItemDragPackage
{
    // The transport permission advertised through DragStartingEventArgs
    // .AllowedOperations, for internal and external drags alike. Copy|Move
    // lets Explorer complete the drop natively (same-volume move, cross-
    // volume copy) while third-party receivers can still fall back to a copy.
    // The completion firewall in FileDragSourceGuardDataObject keeps a Move
    // reply from ever reaching the Shell source object, and DeskBox itself
    // never deletes a source based on the reported drop result.
    // IMPORTANT (WinUI 3 C++ contract §4.1 & §8.1.1b): CUIElement::OnDragStarting
    // initializes DragStartingEventArgs.AllowedOperations to the 3-bit mask
    // Copy | Move | Link (0x7) and checks `if (allowedOperations != 0x7)` to
    // detect whether the app customized AllowedOperations. Setting 0x7 when
    // RequestedOperation == None causes WinUI 3 to skip put_AllowedOperations
    // and fall back to RequestedOperation (0x0), collapsing AllowedOperations
    // to None for both XAML intra-widget arrangement and external DoDragDrop!
    internal const DataPackageOperation SupportedOperations =
        DataPackageOperation.Copy | DataPackageOperation.Move;

    // Retained as an alias for SupportedOperations (0x3 != 0x7) so callers and
    // tests referencing FollowWindows operations on Windows 11 never hit the
    // WinUI 3 0x7 sentinel trap while RequestedOperation == None.
    internal const DataPackageOperation FullFollowWindowsOperations =
        SupportedOperations;

    // Protected sources (Start Menu, Public Desktop, Program Files, Windows)
    // must never advertise Move, but on Windows 11 advertising Copy | Link (0x5 != 0x7,
    // with PreferredOperation = Copy) keeps drops safe while allowing Taskbar / Start
    // Menu pinning and Alt+Drag shortcut creation.
    internal const DataPackageOperation ProtectedWin11Operations =
        DataPackageOperation.Copy | DataPackageOperation.Link;

    // The user's drag-out preference becomes the OLE preferred drop effect:
    // receivers honoring it take it as the default, receivers ignoring it
    // fall back to their own rules. FollowWindows maps to None so the
    // target applies its native volume/modifier defaults unchanged. The
    // preference only reaches Windows 11 targets; Windows 10 decides solely
    // from the advertised effect set (see ResolveDragOutAllowedOperations).
    internal static DataPackageOperation ResolveDragOutPreferredOperation(
        string? action,
        IEnumerable<string>? sourcePaths = null,
        bool? isProtectedCopyOnly = null,
        Func<string, bool>? appExecLinkProbe = null,
        bool? isDefaultCopySpecialMedia = null,
        bool controlPressed = false,
        bool oneShotCopyFallback = false)
    {
        // AppExecutionAlias (IO_REPARSE_TAG_APPEXECLINK in WindowsApps\*.exe) is a
        // 0-byte reparse stub whose raw copy fails with 0x80070780; prefer Link so
        // Explorer creates a shortcut instead of showing an OS copy error dialog.
        if (ContainsAppExecutionAliasSource(sourcePaths, appExecLinkProbe))
        {
            return DataPackageOperation.Link;
        }

        if (isProtectedCopyOnly ?? IsProtectedCopyOnlySource(sourcePaths))
        {
            return DataPackageOperation.Copy;
        }

        // D3: special media (USB/removable drives, network/UNC shares, IM chat
        // caches, unhydrated cloud placeholders) default to Copy on drag-out so
        // mapped folders over external or cloud storage never lose originals on a
        // plain drag, while keeping Copy|Move available when Shift is held.
        if (isDefaultCopySpecialMedia ?? IsDefaultCopySpecialMediaSource(sourcePaths))
        {
            return DataPackageOperation.Copy;
        }

        return action switch
        {
            SettingsService.ManagedDragOutActionMove =>
                (controlPressed || oneShotCopyFallback)
                    ? DataPackageOperation.Copy
                    : DataPackageOperation.Move,
            SettingsService.ManagedDragOutActionCopy => DataPackageOperation.Copy,
            _ => DataPackageOperation.None
        };
    }

    // Windows 10's Explorer shows its copy/move picker on EVERY drop whose
    // brokered drag advertises more than one effect: the drop arrives
    // without mouse-button state and the shell cannot confirm a unique
    // default, so it asks (verified on a Win10 19045 VM across all three
    // settings tiers; a single-effect offer is the only silent shape — see
    // docs/articles/win10-drag-out-incident-20260930.md §7). The advertised
    // set therefore stays collapsed to one bit on Windows 10. Which bit:
    // an explicit Move/Copy setting performs exactly what it says, while
    // the default (FollowWindows) and unknown values resolve to Copy. The
    // silent single-bit shape cannot carry Windows' volume-dependent
    // default, and Move-only forces IM-style receivers (the WeChat send
    // box, feedback 500) to resolve the drop to Move and delete the
    // original into the Recycle Bin themselves — announcing Copy is the
    // safe side of the forced choice: originals stay, copy-only receivers
    // (VS Code, Chromium, WinForms) accept the drag, and users who want
    // moves select the Move tier explicitly. The OS flag is injectable so
    // tests pin both branches on any host.
    private static readonly Lazy<string[]> s_startMenuRoots = new(static () =>
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.CommonStartMenu,
            Environment.SpecialFolder.Programs,
            Environment.SpecialFolder.CommonPrograms
        ];

        return folders
            .Select(Environment.GetFolderPath)
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path =>
            {
                try
                {
                    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) +
                           Path.DirectorySeparatorChar;
                }
                catch
                {
                    return string.Empty;
                }
            })
            .Where(static path => !string.IsNullOrEmpty(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    });

    internal static bool IsStartMenuShortcutSource(IEnumerable<string>? sourcePaths)
    {
        if (sourcePaths is null)
        {
            return false;
        }

        string[] roots = s_startMenuRoots.Value;
        if (roots.Length == 0)
        {
            return false;
        }

        foreach (string rawPath in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                string substResolved = PathOriginClassifier.ResolveSubstPath(rawPath);
                fullPath = Path.GetFullPath(
                    string.IsNullOrWhiteSpace(substResolved) ? rawPath : substResolved);
            }
            catch
            {
                continue;
            }

            foreach (string root in roots)
            {
                if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool ContainsAppExecutionAliasSource(
        IEnumerable<string>? sourcePaths,
        Func<string, bool>? appExecLinkProbe = null)
    {
        if (sourcePaths is null)
        {
            return false;
        }

        Func<string, bool> probe = appExecLinkProbe ??
            StorageMigrationNativeMethods.IsAppExecutionAliasReparsePoint;
        foreach (string rawPath in sourcePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) ||
                !string.Equals(Path.GetExtension(rawPath), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (appExecLinkProbe is null &&
                DesktopOutboundDropCoordinator.IsFastNetworkCandidatePath(rawPath))
            {
                continue;
            }

            try
            {
                if (probe(rawPath))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    internal static bool IsProtectedCopyOnlySource(IEnumerable<string>? sourcePaths) =>
        IsStartMenuShortcutSource(sourcePaths) ||
        DriveMediaInterop.IsProtectedDragOutSource(sourcePaths) ||
        StoreVirtualizedPathPolicy.IsCopyOnlyVirtualizedSource(sourcePaths);

    internal static bool IsProtectedCopyOnlySource(FileItemDragPackageResult result) =>
        IsProtectedCopyOnlySource(result.SourcePaths) ||
        (result.PhysicalPaths is { Count: > 0 } physicalPaths &&
         IsProtectedCopyOnlySource(physicalPaths));

    internal static bool IsDefaultCopySpecialMediaSource(IEnumerable<string>? sourcePaths) =>
        sourcePaths is not null &&
        DriveMediaInterop.ClassifyInboundDropSources(sourcePaths) ==
            InboundSourceProtectionKind.ExternalRemovableOrNetwork;

    internal static bool IsDefaultCopySpecialMediaSource(FileItemDragPackageResult result) =>
        IsDefaultCopySpecialMediaSource(result.SourcePaths) ||
        (result.PhysicalPaths is { Count: > 0 } physicalPaths &&
         IsDefaultCopySpecialMediaSource(physicalPaths));

    internal static DataPackageOperation ResolveDragOutAllowedOperations(
        string? action,
        bool? isWindows11OrLater = null,
        IEnumerable<string>? sourcePaths = null,
        bool? isProtectedCopyOnly = null,
        Func<string, bool>? appExecLinkProbe = null,
        bool controlPressed = false,
        bool oneShotCopyFallback = false,
        bool? isDefaultCopySpecialMedia = null)
    {
        bool win11OrLater = isWindows11OrLater ??
            Services.WindowsCompatibilityService.IsWindows11OrLater;

        // AppExecutionAlias stubs cannot be copied (0x80070780) or moved; offer
        // single-bit Link (0x4 != 0x7 sentinel) on both Win10 and Win11 so Ctrl+Drag
        // or copy-only targets never attempt to copy a 0-byte reparse stub.
        if (ContainsAppExecutionAliasSource(sourcePaths, appExecLinkProbe))
        {
            return DataPackageOperation.Link;
        }

        // Protected launcher/system directories (Start Menu, Public Desktop,
        // Program Files, Windows, AppCache) forbid Move on every OS, while
        // offering Copy | Link (0x5 != 0x7) on Win11 so Taskbar / Start Menu
        // pinning and Alt+Drag shortcut creation work seamlessly.
        if (isProtectedCopyOnly ?? IsProtectedCopyOnlySource(sourcePaths))
        {
            return win11OrLater
                ? ProtectedWin11Operations
                : DataPackageOperation.Copy;
        }

        // D3: special media (USB/removable drives, UNC/network shares, IM chat
        // caches, unhydrated cloud placeholders) default to Copy. On Win11,
        // Preferred DropEffect = Copy governs plain drags while Copy | Move keeps
        // Shift+Drag available; on Win10, Explorer ignores Preferred DropEffect
        // and obeys single-bit AllowedOperations, so collapse to single-bit Copy
        // to prevent deleting originals on external, network, chat, or cloud media.
        if (!win11OrLater &&
            (isDefaultCopySpecialMedia ?? IsDefaultCopySpecialMediaSource(sourcePaths)))
        {
            return DataPackageOperation.Copy;
        }

        if (string.Equals(action, SettingsService.ManagedDragOutActionCopy, StringComparison.Ordinal))
        {
            // Decision 1B: on Win11, Preferred DropEffect = Copy makes Explorer
            // default to Copy (even on same-volume drops) while SupportedOperations
            // (Copy | Move = 0x3 != 0x7) allows holding Shift to temporarily
            // override to Move. Win10 ignores Preferred DropEffect and requires
            // single-bit Copy to avoid Explorer's #32768 multi-effect menu.
            return win11OrLater
                ? SupportedOperations
                : DataPackageOperation.Copy;
        }

        if (string.Equals(action, SettingsService.ManagedDragOutActionMove, StringComparison.Ordinal))
        {
            // Win11 honors Preferred DropEffect = Move while keeping Copy as a
            // fallback for copy-only drop targets (browsers, editors); Win10
            // requires single-bit Move to avoid Explorer's multi-effect menu,
            // except when the user holds Ctrl at drag start or retries a batch
            // that a copy-only app just rejected (one-shot Copy promotion).
            if (win11OrLater)
            {
                return SupportedOperations;
            }

            return (controlPressed || oneShotCopyFallback)
                ? DataPackageOperation.Copy
                : DataPackageOperation.Move;
        }

        // FollowWindows (default):
        // - Windows 11 advertises Copy | Move (0x3 != 0x7) with no preferred
        //   operation: WinUI 3 C++ writes AllowedOperations into CDragOperation
        //   without hitting the 0x7 unset-sentinel bug, internal XAML arrangement
        //   routes receive Copy | Move, Explorer applies native same-volume Move /
        //   cross-volume Copy, and third-party apps (WeChat, browsers, Electron,
        //   editors) pick Copy without ever deleting originals.
        // - Windows 10 collapses to single-bit Copy so Explorer completes
        //   silently without its multi-effect (#32768) picker while keeping
        //   source files 100% safe across WeChat/browsers; a one-time bottom
        //   HUD pill offers a one-click switch to Move when dropping onto
        //   Desktop or Explorer.
        return win11OrLater
            ? SupportedOperations
            : DataPackageOperation.Copy;
    }

    public static IReadOnlyList<WidgetItem> ResolveDraggedItems(
        IReadOnlyList<WidgetItem> eventItems,
        IReadOnlyList<WidgetItem> selectedItems)
    {
        WidgetItem[] distinctEventItems = eventItems.Distinct().ToArray();
        WidgetItem[] distinctSelectedItems = selectedItems.Distinct().ToArray();
        if (distinctSelectedItems.Length <= 1 || distinctEventItems.Length == 0)
        {
            return distinctEventItems;
        }

        // Some WinUI ListView input paths report only the pointer anchor in
        // DragItemsStarting even though it belongs to a larger selection. The
        // visible selection is authoritative whenever the event anchor is one
        // of its members.
        return distinctEventItems.Any(distinctSelectedItems.Contains)
            ? distinctSelectedItems
            : distinctEventItems;
    }

    // Synchronous adapter retained for non-production compatibility callers.
    // Drag-start UI handlers must await TryPreparePathsAsync instead.
    internal static bool TryPreparePaths(
        DataPackage dataPackage,
        IEnumerable<string> paths,
        Func<IEnumerable<string>, Task<IReadOnlyList<IStorageItem>>> getStorageItemsAsync,
        Func<IReadOnlyList<string>, string> getTitle,
        string logSource,
        out FileItemDragPackageResult result,
        bool preferNativeShellDataObject = true,
        DataPackageOperation requestedOperation = DataPackageOperation.None)
    {
        (bool prepared, FileItemDragPackageResult preparedResult) = TryPreparePathsAsync(
                dataPackage,
                paths,
                getStorageItemsAsync,
                getTitle,
                logSource,
                preferNativeShellDataObject,
                requestedOperation)
            .GetAwaiter()
            .GetResult();
        result = preparedResult;
        return prepared;
    }

    internal static async Task<(bool Prepared, FileItemDragPackageResult Result)> TryPreparePathsAsync(
        DataPackage dataPackage,
        IEnumerable<string> paths,
        Func<IEnumerable<string>, Task<IReadOnlyList<IStorageItem>>> getStorageItemsAsync,
        Func<IReadOnlyList<string>, string> getTitle,
        string logSource,
        bool preferNativeShellDataObject = true,
        DataPackageOperation requestedOperation = DataPackageOperation.None,
        int timeoutMs = 650,
        bool allowPartialPaths = false,
        Func<IReadOnlyList<string>, IReadOnlyList<string>>? prepareSourcePathsOnSta = null)
    {
        ArgumentNullException.ThrowIfNull(dataPackage);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(getStorageItemsAsync);
        ArgumentNullException.ThrowIfNull(getTitle);

        string[] sourcePaths;
        try
        {
            sourcePaths = paths
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            App.Log($"[DragStart] Invalid source path source={logSource}: {ex.Message}");
            return (false, default);
        }

        if (sourcePaths.Length == 0)
        {
            return (false, default);
        }

        BoundedPathPreparation preparation = await PreparePathsOnBoundedStaAsync(
            sourcePaths,
            preferNativeShellDataObject,
            timeoutMs,
            logSource,
            prepareSourcePathsOnSta,
            allowPartialPaths).ConfigureAwait(true);
        if (preparation.Status != DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed ||
            preparation.ExistingPaths.Length == 0 ||
            (!allowPartialPaths && preparation.ExistingPaths.Length != preparation.CandidatePaths.Length))
        {
            App.Log(
                $"[DragStart] Canceled file drag because bounded path preparation " +
                $"was unavailable status={preparation.Status} paths={sourcePaths.Length} source={logSource}");
            return (false, default);
        }

        bool usesNativeShellDataObject = false;
        string[] physicalPaths = [];
        if (preparation.MarshaledShellDataObject is { } marshaledShellDataObject)
        {
            using (marshaledShellDataObject)
            {
                usesNativeShellDataObject = NativeShellFileDragProvider.TryAttachPreparedDataObject(
                    dataPackage,
                    marshaledShellDataObject,
                    sourcePaths.Length,
                    out physicalPaths);
            }
        }

        bool requiresStorageBrokerBypass = preparation.ExistingPaths.Any(static path =>
            string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase));
        if (!usesNativeShellDataObject && requiresStorageBrokerBypass)
        {
            App.Log(
                $"[DragStart] Canceled broker-blocked file drag because a native " +
                $"Shell payload could not be created paths={sourcePaths.Length} source={logSource}");
            return (false, default);
        }

        if (!usesNativeShellDataObject)
        {
            string[] storagePaths = preparation.ExistingPaths;
            dataPackage.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                DataProviderDeferral deferral = request.GetDeferral();
                try
                {
                    IReadOnlyList<IStorageItem> items = await getStorageItemsAsync(storagePaths);
                    if (items.Count == storagePaths.Length)
                    {
                        request.SetData(items);
                    }
                    else
                    {
                        App.Log(
                            $"[DragStart] Deferred StorageItems payload was incomplete " +
                            $"resolved={items.Count} requested={storagePaths.Length} source={logSource}");
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"[DragStart] Deferred StorageItems provider failed source={logSource}: {ex}");
                }
                finally
                {
                    deferral.Complete();
                }
            });
        }

        dataPackage.RequestedOperation = requestedOperation;
        dataPackage.Properties.Title = getTitle(preparation.ExistingPaths);
        FileItemDragPackageResult result = new(
            preparation.ExistingPaths,
            HasStorageItems: true,
            usesNativeShellDataObject,
            usesNativeShellDataObject ? physicalPaths : null,
            preparation.IsProtectedCopyOnly,
            preparation.IsDefaultCopySpecialMedia,
            preparation.ContainsAppExecutionAlias,
            preparation.ContainsNetworkPath);
        return (true, result);
    }

    internal static async Task<bool> FileExistsOnBoundedStaAsync(
        string path,
        string logSource,
        int timeoutMs = 650)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return false;
        }

        DesktopOutboundDropCoordinator.BoundedProbeExecutionResult<bool> result =
            await DesktopOutboundDropCoordinator.RunBoundedStaOperationAsync(
                () =>
                {
                    _ = DesktopOutboundDropCoordinator.IsFastNetworkCandidatePath(fullPath) ||
                        FileService.IsNetworkVolumePath(fullPath) ||
                        DesktopOutboundDropCoordinator.HasReparsePointComponent(fullPath);
                    return File.Exists(fullPath);
                },
                timeoutMs,
                $"drag-file-exists:{logSource}").ConfigureAwait(false);

        return result.Status == DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed &&
               result.Value is true;
    }

    internal static async Task<(bool Prepared, FileItemDragPackageResult Result)> TryPrepareWidgetPathsAsync(
        DataPackage dataPackage,
        IReadOnlyList<WidgetItem> draggedItems,
        string sourceWidgetId,
        Func<IEnumerable<string>, Task<IReadOnlyList<IStorageItem>>> getStorageItemsAsync,
        Func<IReadOnlyList<string>, string> getTitle,
        string logSource,
        bool preferNativeShellDataObject = false,
        bool allowPartialPaths = false,
        Func<IReadOnlyList<string>, IReadOnlyList<string>>? prepareSourcePathsOnSta = null)
    {
        if (draggedItems.Count == 0)
        {
            return (false, default);
        }

        (bool prepared, FileItemDragPackageResult preparedResult) = await TryPreparePathsAsync(
            dataPackage,
            draggedItems.Select(static item => item.Path),
            getStorageItemsAsync,
            getTitle,
            logSource,
            preferNativeShellDataObject,
            DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link,
            allowPartialPaths: allowPartialPaths,
            prepareSourcePathsOnSta: prepareSourcePathsOnSta);
        if (!prepared)
        {
            return (false, default);
        }

        dataPackage.Properties[DeskBoxDragData.SourceWidgetIdProperty] = sourceWidgetId;
        dataPackage.Properties[DeskBoxDragData.SourcePathsProperty] = preparedResult.SourcePaths;
        dataPackage.Properties[DeskBoxDragData.InternalFileDragTokenProperty] =
            DeskBoxDragData.InternalFileDragToken;
        return (true, preparedResult);
    }

    private sealed record BoundedPathPreparation(
        DesktopOutboundDropCoordinator.BoundedPathProbeStatus Status,
        string[] CandidatePaths,
        string[] ExistingPaths,
        bool ContainsNetworkPath,
        bool IsProtectedCopyOnly,
        bool IsDefaultCopySpecialMedia,
        bool ContainsAppExecutionAlias,
        NativeShellFileDragProvider.MarshaledShellDataObject? MarshaledShellDataObject);

    private static async Task<BoundedPathPreparation> PreparePathsOnBoundedStaAsync(
        string[] sourcePaths,
        bool preferNativeShellDataObject,
        int timeoutMs,
        string logSource,
        Func<IReadOnlyList<string>, IReadOnlyList<string>>? prepareSourcePathsOnSta,
        bool allowPartialPaths)
    {
        DesktopOutboundDropCoordinator.BoundedProbeExecutionResult<BoundedPathPreparation> result =
            await DesktopOutboundDropCoordinator.RunBoundedStaOperationAsync(
                () =>
                {
                    string[] candidatePaths = prepareSourcePathsOnSta is null
                        ? sourcePaths
                        : prepareSourcePathsOnSta(sourcePaths)
                            .Where(static path => !string.IsNullOrWhiteSpace(path))
                            .Select(Path.GetFullPath)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                    var existing = new List<string>(candidatePaths.Length);
                    bool containsNetworkPath = false;
                    foreach (string path in candidatePaths)
                    {
                        bool mayReachNetwork = DesktopOutboundDropCoordinator.IsFastNetworkCandidatePath(path) ||
                            FileService.IsNetworkVolumePath(path) ||
                            DesktopOutboundDropCoordinator.HasReparsePointComponent(path);
                        containsNetworkPath |= mayReachNetwork;
                        if (File.Exists(path) || Directory.Exists(path))
                        {
                            existing.Add(path);
                        }
                    }

                    string[] existingPaths = [.. existing];
                    if (existingPaths.Length == 0 ||
                        (!allowPartialPaths && existingPaths.Length != candidatePaths.Length))
                    {
                        return new BoundedPathPreparation(
                            DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed,
                            candidatePaths,
                            existingPaths,
                            containsNetworkPath,
                            false,
                            false,
                            false,
                            null);
                    }

                    bool hasShortcut = existingPaths.Any(static path =>
                        string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase));
                    var policyPaths = new List<string>(existingPaths);
                    NativeShellFileDragProvider.MarshaledShellDataObject? marshaledShellDataObject = null;
                    if ((preferNativeShellDataObject || hasShortcut) &&
                        NativeShellFileDragProvider.CanAttachPaths(
                            existingPaths,
                            static _ => true))
                    {
                        try
                        {
                            marshaledShellDataObject = NativeShellFileDragProvider.CreateMarshaledShellDataObject(
                                existingPaths);
                            policyPaths.AddRange(marshaledShellDataObject.ResolvedPhysicalPaths);
                        }
                        catch (Exception ex)
                        {
                            App.LogVerbose(
                                $"[DragStart] Native Shell data object preparation failed " +
                                $"source={logSource}: {ex.Message}");
                            marshaledShellDataObject?.Dispose();
                            marshaledShellDataObject = null;
                        }
                    }

                    bool protectedCopyOnly = IsProtectedCopyOnlySource(policyPaths) ||
                        DriveMediaInterop.ContainsProtectedInboundCopySource(policyPaths);
                    bool specialMedia = IsDefaultCopySpecialMediaSource(policyPaths);
                    bool appAlias = ContainsAppExecutionAliasSource(policyPaths);
                    return new BoundedPathPreparation(
                        DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed,
                        candidatePaths,
                        existingPaths,
                        containsNetworkPath,
                        protectedCopyOnly,
                        specialMedia,
                        appAlias,
                        marshaledShellDataObject);
                },
                timeoutMs,
                $"drag-payload:{logSource}",
                static preparation => preparation.MarshaledShellDataObject?.Dispose()).ConfigureAwait(false);

        return result.Status == DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed &&
               result.Value is { } preparation
            ? preparation
            : new BoundedPathPreparation(
                result.Status,
                [],
                [],
                false,
                false,
                false,
                false,
                null);
    }

    /// <summary>
    /// Synchronous compatibility helper for non-production callers. UI drag
    /// handlers must use <see cref="TryPrepareWidgetPathsAsync"/>.
    /// </summary>
    public static bool TryPrepare(
        DataPackage dataPackage,
        IReadOnlyList<WidgetItem> draggedItems,
        string sourceWidgetId,
        Func<IEnumerable<string>, IReadOnlyList<IStorageItem>> getStorageItems,
        Func<IReadOnlyList<string>, string> getTitle,
        out FileItemDragPackageResult result,
        bool allowNativeShellDataObject = true)
    {
        result = default;
        if (draggedItems.Count == 0)
        {
            return false;
        }

        if (!TryPreparePaths(
                dataPackage,
                draggedItems.Select(item => item.Path),
                getStorageItems,
                getTitle,
                "widget",
                out result,
                allowNativeShellDataObject))
        {
            return false;
        }

        // Widget drags are internal: origin markers let in-app drop targets
        // treat them as associations instead of file transfers (see
        // DeskBoxDragData.IsInternalFileDrag). Externally-facing hosts such
        // as search must call TryPreparePaths directly and stay unstamped.
        dataPackage.Properties[DeskBoxDragData.SourceWidgetIdProperty] =
            sourceWidgetId;
        dataPackage.Properties[DeskBoxDragData.SourcePathsProperty] =
            result.SourcePaths;
        dataPackage.Properties[
            DeskBoxDragData.InternalFileDragTokenProperty] =
            DeskBoxDragData.InternalFileDragToken;
        return true;
    }

    /// <summary>
    /// Synchronous compatibility helper for non-production callers. The
    /// production drag-start path uses <see cref="TryPreparePathsAsync"/>,
    /// which performs source probing and native Shell preparation on the
    /// shared bounded STA runner before attaching the payload on the UI thread.
    /// </summary>
    public static bool TryPreparePaths(
        DataPackage dataPackage,
        IEnumerable<string> paths,
        Func<IEnumerable<string>, IReadOnlyList<IStorageItem>> getStorageItems,
        Func<IReadOnlyList<string>, string> getTitle,
        string logSource,
        out FileItemDragPackageResult result,
        bool allowNativeShellDataObject = true)
    {
        result = default;
        string[] sourcePaths = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourcePaths.Length == 0)
        {
            return false;
        }

        bool networkReachabilityVerified = false;
        if (sourcePaths.Any(DesktopOutboundDropCoordinator.MightTouchNetworkPath))
        {
            DesktopOutboundDropCoordinator.BoundedSourcePathProbeResult networkProbe =
                DesktopOutboundDropCoordinator.FilterExistingPathsWithBoundedNetworkProbe(
                    sourcePaths,
                    timeoutMs: 650);
            if (networkProbe.Status !=
                DesktopOutboundDropCoordinator.BoundedPathProbeStatus.Completed)
            {
                App.Log(
                    $"[DragStart] Canceled file drag because bounded network probe " +
                    $"was unavailable status={networkProbe.Status} paths={sourcePaths.Length} source={logSource}");
                return false;
            }

            sourcePaths = networkProbe.ExistingPaths;
            if (sourcePaths.Length == 0)
            {
                App.Log(
                    $"[DragStart] Canceled file drag because no source paths " +
                    $"exist after network probe source={logSource}");
                return false;
            }

            networkReachabilityVerified = true;
        }

        // Prefer a native Shell IDataObject for every file drag. It is what
        // Explorer itself produces, so external targets see the same formats
        // and Explorer owns the desktop drop position. It also sidesteps the
        // WinRT StorageFile broker, which can reject .lnk files (including
        // ones whose filesystem attributes look normal) and which this UI-STA
        // event would otherwise have to wait on synchronously. The guard
        // wrapper consumes completion receipts so a receiver's Move or Paste
        // Succeeded reply can never ask the Shell object to clean its source.
        string[] attachedPhysicalPaths = [];
        bool usesNativeShellDataObject =
            allowNativeShellDataObject && NativeShellFileDragProvider.TryAttach(
                dataPackage,
                sourcePaths,
                out attachedPhysicalPaths,
                networkReachabilityVerified);
        IReadOnlyList<IStorageItem> storageItems = [];
        if (!usesNativeShellDataObject)
        {
            if (NativeShellFileDragProvider.RequiresStorageBrokerBypass(
                    sourcePaths))
            {
                App.Log(
                    $"[DragStart] Canceled broker-blocked file drag because " +
                    $"a native Shell payload could not be created paths=" +
                    $"{sourcePaths.Length} source={logSource}");
                return false;
            }

            // Never advertise a partial selection or fall back to a
            // coordinate-free filesystem move after Drop.
            storageItems = getStorageItems(sourcePaths);
            if (storageItems.Count != sourcePaths.Length)
            {
                App.Log(
                    $"[DragStart] Canceled file drag because only a " +
                    $"partial StorageItems payload was available " +
                    $"paths={sourcePaths.Length} source={logSource}");
                return false;
            }

            dataPackage.SetStorageItems(storageItems, readOnly: true);
        }

        // No preferred operation: Shell file sources advertise none, so a
        // receiver resolves its own default instead of inheriting one from us.
        // For Explorer that means the native volume rules (same-volume move,
        // cross-volume copy, modifiers); for third parties it means whatever
        // the receiver considers natural for a file payload. The allowed set
        // lives on DragStartingEventArgs.AllowedOperations and is written by
        // the caller — the two must never be merged into one value again.
        dataPackage.RequestedOperation = DataPackageOperation.None;

        // No text representation: Chromium turns CF_UNICODETEXT paths into
        // text/plain plus text/uri-list, and Electron drop zones then treat
        // the drag as text or a link instead of files. Explorer offers none.
        dataPackage.Properties.Title = getTitle(sourcePaths);

        result = new FileItemDragPackageResult(
            sourcePaths,
            storageItems.Count > 0 || usesNativeShellDataObject,
            usesNativeShellDataObject,
            usesNativeShellDataObject && attachedPhysicalPaths.Length > 0
                ? attachedPhysicalPaths
                : null);
        return true;
    }

    /// <summary>
    /// Synchronous compatibility helper for non-production callers. It is not
    /// safe to call from a UI drag-start handler; production UI sources must
    /// await <see cref="TryPrepareWidgetPathsAsync"/>.
    /// </summary>
    public static bool TryPrepareDeferred(
        DataPackage dataPackage,
        IReadOnlyList<WidgetItem> draggedItems,
        string sourceWidgetId,
        FileService fileService,
        Func<IReadOnlyList<string>, string> getTitle,
        out FileItemDragPackageResult result)
    {
        result = default;
        if (draggedItems.Count == 0)
        {
            return false;
        }

        string[] sourcePaths = draggedItems
            .Select(item => item.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourcePaths.Length == 0)
        {
            return false;
        }

        bool requiresStorageBrokerBypass =
            NativeShellFileDragProvider.RequiresStorageBrokerBypass(
                sourcePaths);
        bool usesNativeShellDataObject =
            requiresStorageBrokerBypass &&
            NativeShellFileDragProvider.TryAttach(dataPackage, sourcePaths);
        if (requiresStorageBrokerBypass && !usesNativeShellDataObject)
        {
            App.Log(
                $"[DragStart] Canceled broker-blocked file drag because a " +
                $"native Shell payload could not be created paths=" +
                $"{sourcePaths.Length}");
            return false;
        }

        if (!usesNativeShellDataObject)
        {
            // Deferred payload: resolved on the thread pool when the drop
            // target requests StorageItems, never on the UI STA.
            dataPackage.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    IReadOnlyList<IStorageItem> items =
                        await fileService.GetStorageItemsAsync(sourcePaths);
                    if (items.Count == sourcePaths.Length)
                    {
                        request.SetData(items);
                    }
                    else
                    {
                        App.Log(
                            $"[DragStart] Drop target requested StorageItems but " +
                            $"only a partial payload was available " +
                            $"resolved={items.Count} requested={sourcePaths.Length}");
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"[DragStart] Deferred StorageItems provider failed: {ex}");
                }
                finally
                {
                    deferral.Complete();
                }
            });
        }

        dataPackage.RequestedOperation =
            DataPackageOperation.Copy |
            DataPackageOperation.Move |
            DataPackageOperation.Link;

        dataPackage.Properties[DeskBoxDragData.SourceWidgetIdProperty] =
            sourceWidgetId;
        dataPackage.Properties[DeskBoxDragData.SourcePathsProperty] =
            sourcePaths;
        dataPackage.Properties[
            DeskBoxDragData.InternalFileDragTokenProperty] =
            DeskBoxDragData.InternalFileDragToken;
        dataPackage.Properties.Title = getTitle(sourcePaths);
        // No text representation here either: the synchronous path above
        // documents why (Chromium/Electron treat CF_UNICODETEXT as a text or
        // link drop instead of files), and the deferred variant must not
        // reintroduce it.

        result = new FileItemDragPackageResult(
            sourcePaths,
            HasStorageItems: true,
            usesNativeShellDataObject);
        return true;
    }
}
