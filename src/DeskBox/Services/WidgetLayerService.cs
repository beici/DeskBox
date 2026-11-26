using DeskBox.Helpers;
using DeskBox.Platform;
using System.Runtime.InteropServices;

namespace DeskBox.Services;

/// <summary>
/// Centralizes desktop widget Z-order operations so future layer modes can be
/// implemented without duplicating Win32 calls across each widget window type.
/// </summary>
public static class WidgetLayerService
{
    internal const int StartupDesktopReadyRequiredStableSamples = 5;
    internal const int StartupDesktopReadyMaxProbeAttempts = 48;
    internal static readonly TimeSpan StartupDesktopReadyProbeInterval =
        TimeSpan.FromMilliseconds(250);

    private static readonly object s_desktopLayerLock = new();
    private static readonly Dictionary<IntPtr, DesktopLayerAttachment> s_desktopLayerAttachments = [];
    private static IntPtr s_cachedDesktopIconView;
    private static bool s_startupDesktopLayerAttachmentDeferred;
    [ThreadStatic]
    private static bool t_lastAttachMovedZOrder;
    private static long s_lastAnyWidgetMouseActivateTick;

    // Coalescing window for the backdrop-sample invalidation that follows a real
    // move. A group restore moves twelve windows in a few milliseconds; one
    // invalidation pass after the burst is enough, and the pass itself is one
    // SetWindowPos per window.
    private const long BackdropInvalidationCoalesceMilliseconds = 250;
    private static long s_lastBackdropInvalidationTicks;

    /// <summary>
    /// Registered by <see cref="WidgetManager"/> so this layer can ask for a
    /// backdrop refresh without reaching for the application singleton: the
    /// layer owns the Win32 funnels that really move windows, but only the
    /// manager knows which windows those are.
    /// </summary>
    internal static Action? BackdropSampleInvalidationRequested { get; set; }

    /// <summary>
    /// Invalidates the acrylic backdrop sample of every widget window after a
    /// Z-order or owner transaction really moved them.
    ///
    /// DWM freezes the backdrop sample of a window that sits inside a move
    /// transaction and keeps the frozen sample until something forces a frame,
    /// which is why capsules come back from Show Desktop with a darker backdrop
    /// until the first hover. Every funnel that really moves windows reports
    /// here; a burst is coalesced into a single invalidation pass.
    /// </summary>
    private static void InvalidateBackdropSampleAfterMove()
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref s_lastBackdropInvalidationTicks);
        if (now - last < BackdropInvalidationCoalesceMilliseconds ||
            Interlocked.CompareExchange(ref s_lastBackdropInvalidationTicks, now, last) != last)
        {
            return;
        }

        BackdropSampleInvalidationRequested?.Invoke();
    }

    internal static void BeginStartupDesktopLayerAttachmentDeferral()
    {
        Volatile.Write(ref s_startupDesktopLayerAttachmentDeferred, true);
        InvalidateDesktopIconViewCache();
        App.Log("[Startup] Explorer desktop-layer attachment deferred without delaying widget restore");
    }

    internal static void EndStartupDesktopLayerAttachmentDeferral()
    {
        Volatile.Write(ref s_startupDesktopLayerAttachmentDeferred, false);
    }

    /// <summary>
    /// Waits until Explorer's existing desktop icon host has remained stable long
    /// enough for login-time icon restoration to finish. This is intentionally
    /// used only for startup launches; normal launches should remain immediate.
    /// </summary>
    internal static async Task<bool> WaitForDesktopIconViewReadyAsync(
        CancellationToken cancellationToken = default)
    {
        var stabilityTracker = new DesktopIconViewStabilityTracker(
            StartupDesktopReadyRequiredStableSamples);

        for (int attempt = 1; attempt <= StartupDesktopReadyMaxProbeAttempts; attempt++)
        {
            IntPtr desktopIconView = FindDesktopIconView();
            if (stabilityTracker.Observe(desktopIconView))
            {
                App.Log(
                    $"[Startup] Explorer desktop layer stable after {attempt} probes " +
                    $"hwnd=0x{desktopIconView.ToInt64():X}");
                return true;
            }

            if (attempt < StartupDesktopReadyMaxProbeAttempts)
            {
                await Task.Delay(StartupDesktopReadyProbeInterval, cancellationToken);
            }
        }

        double maximumWaitMilliseconds =
            StartupDesktopReadyProbeInterval.TotalMilliseconds *
            (StartupDesktopReadyMaxProbeAttempts - 1);
        App.Log(
            $"[Startup] Explorer desktop layer was not stable within " +
            $"{maximumWaitMilliseconds:0}ms; restoring widgets with the safe fallback layer");
        return false;
    }

    internal static bool IsPeerDeskBoxWindow(IntPtr candidateRootHwnd, IntPtr selfHwnd) =>
        candidateRootHwnd != IntPtr.Zero &&
        candidateRootHwnd != selfHwnd &&
        App.Current?.IsDeskBoxWindow(candidateRootHwnd) == true;

    public static bool MoveToDesktopBottom(
        IntPtr windowHandle,
        bool showWindow = true)
    {
        ApplyDesktopPinnedActivationStyle(windowHandle);

        // Desktop-pinned mode always rests inside Explorer. Dynamic mode uses
        // the same owner only when the user wants widgets to survive Win+D.
        if (ShouldAttachRestingWindowToDesktop() &&
            TryAttachToDesktopIconLayer(
                windowHandle,
                showWindow: showWindow))
        {
            return t_lastAttachMovedZOrder;
        }

        DetachFromDesktopIconLayerIfNeeded(windowHandle);
        Win32Helper.ClearWindowTopMost(windowHandle);
        Win32Helper.SetWindowToBottom(windowHandle);
        return true;
    }

    /// <summary>
    /// Returns a widget to the resting band by inserting it directly below a
    /// peer that is already resting there, instead of sinking it with
    /// HWND_BOTTOM.
    /// <para>
    /// The sink is the one Z-order call that must let Windows move the shared
    /// Explorer owner - blocking that puts the widget under the wallpaper
    /// (DEF-058) - and moving the owner re-stacks every widget attached to it,
    /// so all of them re-sample their acrylic backdrop. Users see the whole
    /// group dim for a frame at the end of every capsule collapse. Inserting
    /// after a resting peer reaches the same band with one owner-preserving
    /// move, so only the returning widget re-composites.
    /// </para>
    /// </summary>
    internal static bool TryReturnToRestingBandBelow(
        IntPtr windowHandle,
        IntPtr insertAfter)
    {
        if (windowHandle == IntPtr.Zero ||
            insertAfter == IntPtr.Zero ||
            insertAfter == windowHandle ||
            !Win32Helper.IsWindow(windowHandle) ||
            !Win32Helper.IsWindow(insertAfter) ||
            // A topmost anchor would leave the widget at the top of the normal
            // band, i.e. above every application window.
            Win32Helper.IsWindowTopMost(insertAfter))
        {
            return false;
        }

        ApplyDesktopPinnedActivationStyle(windowHandle);
        if (ShouldAttachRestingWindowToDesktop() &&
            !TryAttachToDesktopIconLayer(
                windowHandle,
                placeAtBottom: false))
        {
            return false;
        }

        if (Win32Helper.IsWindowTopMost(windowHandle))
        {
            Win32Helper.ClearWindowTopMost(windowHandle);
        }

        if (!Win32Helper.PlaceWindowBelow(windowHandle, insertAfter))
        {
            return false;
        }

        App.LogVerbose(
            $"[ZOrder] Resting band rejoin hwnd=0x{windowHandle.ToInt64():X} " +
            $"below=0x{insertAfter.ToInt64():X}");
        return true;
    }

    internal static IntPtr ClearTopMostPreservingForeground(
        IntPtr windowHandle,
        out RelativeLayerRestoreDisposition disposition,
        bool forceDesktopBottom = false)
    {
        ApplyDesktopPinnedActivationStyle(windowHandle);

        if (forceDesktopBottom)
        {
            MoveToDesktopBottom(windowHandle, showWindow: false);
            disposition = RelativeLayerRestoreDisposition.DesktopBottom;
            return Win32Helper.GetForegroundWindow();
        }

        if (UsesDesktopPinnedMode())
        {
            if (!TryAttachToDesktopIconLayer(windowHandle, showWindow: false))
            {
                MoveToDynamicDesktopBottom(windowHandle, showWindow: false);
            }

            disposition = RelativeLayerRestoreDisposition.DesktopBottom;
            return Win32Helper.GetForegroundWindow();
        }

        IntPtr foreground = Win32Helper.GetForegroundWindow();
        IntPtr foregroundRoot = GetForegroundRoot(foreground);
        bool hasForeground =
            foregroundRoot != IntPtr.Zero &&
            Win32Helper.IsWindow(foregroundRoot);
        disposition = RelativeLayerRestorePolicy.Decide(
            hasForeground,
            hasForeground && IsDesktopShellWindow(foregroundRoot),
            foregroundRoot == windowHandle,
            hasForeground && IsDeskBoxWidgetBandSessionWindow(foregroundRoot));

        switch (disposition)
        {
            case RelativeLayerRestoreDisposition.DesktopBottom:
                MoveToDesktopBottom(windowHandle, showWindow: false);
                break;

            case RelativeLayerRestoreDisposition.PreservePeerOrder:
                DetachFromDesktopIconLayerIfNeeded(windowHandle);
                if (Win32Helper.IsWindowTopMost(windowHandle))
                {
                    Win32Helper.ClearWindowTopMost(windowHandle);
                }
                break;

            case RelativeLayerRestoreDisposition.BehindForeground:
                _ = TryPlaceDynamicWindowBehindForeground(
                    windowHandle,
                    foregroundRoot,
                    "restore");
                break;
        }

        App.LogVerbose(
            $"[ZOrder] Relative restore widget=0x{windowHandle.ToInt64():X} " +
            $"foreground=0x{foregroundRoot.ToInt64():X} disposition={disposition}");

        return foreground;
    }

    /// <summary>
    /// Restores a raised widget group as one Z-order unit. When another
    /// application owns the foreground, the whole group is inserted directly
    /// behind that application instead of being flattened to HWND_BOTTOM.
    /// </summary>
    internal static bool RestoreGroupPreservingForeground(
        IReadOnlyList<IntPtr> windowHandles,
        string reason) =>
        RestoreGroupPreservingForeground(windowHandles, reason, out _);

    internal static bool RestoreGroupPreservingForeground(
        IReadOnlyList<IntPtr> windowHandles,
        string reason,
        out RelativeLayerRestoreDisposition disposition,
        bool forceDesktopBottom = false)
    {
        List<IntPtr> handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count == 0)
        {
            disposition = RelativeLayerRestoreDisposition.DesktopBottom;
            return true;
        }

        if (forceDesktopBottom || UsesDesktopPinnedMode())
        {
            disposition = RelativeLayerRestoreDisposition.DesktopBottom;
            bool pinnedApplied = RestoreGroupToDesktopBottomAtomically(
                handles,
                $"pinned-{reason}");
            App.LogVerbose(
                $"[ZOrder] Group restore reason={reason} mode=DesktopPinned " +
                $"count={handles.Count} applied={pinnedApplied}");
            return pinnedApplied;
        }

        IntPtr foreground = Win32Helper.GetForegroundWindow();
        IntPtr foregroundRoot = GetForegroundRoot(foreground);
        bool hasForeground =
            foregroundRoot != IntPtr.Zero &&
            Win32Helper.IsWindow(foregroundRoot);
        disposition = RelativeLayerRestorePolicy.Decide(
            hasForeground,
            hasForeground && IsDesktopShellWindow(foregroundRoot),
            handles.Contains(foregroundRoot),
            hasForeground && IsDeskBoxWidgetBandSessionWindow(foregroundRoot));

        bool applied;
        switch (disposition)
        {
            case RelativeLayerRestoreDisposition.DesktopBottom:
                applied = RestoreGroupToDesktopBottomAtomically(handles, reason);
                break;

            case RelativeLayerRestoreDisposition.PreservePeerOrder:
                foreach (IntPtr handle in handles)
                {
                    DetachFromDesktopIconLayerIfNeeded(handle);
                    if (Win32Helper.IsWindowTopMost(handle))
                    {
                        Win32Helper.ClearWindowTopMost(handle);
                    }
                }

                applied = ApplyPeerOrderHighestToLowest(handles);
                break;

            case RelativeLayerRestoreDisposition.BehindForeground:
                foreach (IntPtr handle in handles)
                {
                    PrepareRestingWindowForRelativePlacement(handle);
                }

                IntPtr boundary = Win32Helper.IsWindowTopMost(foregroundRoot)
                    ? Win32Helper.HWND_TOP
                    : foregroundRoot;
                applied = ApplyWindowOrderHighestToLowest(
                    handles,
                    boundary,
                    $"group-restore-{reason}");
                break;

            default:
                applied = false;
                break;
        }

        App.LogVerbose(
            $"[ZOrder] Group restore reason={reason} count={handles.Count} " +
            $"foreground=0x{foregroundRoot.ToInt64():X} " +
            $"disposition={disposition} applied={applied}");
        return applied;
    }

    public static void ClearTopMost(IntPtr windowHandle)
    {
        ApplyDesktopPinnedActivationStyle(windowHandle);

        if (UsesDesktopPinnedMode())
        {
            if (!TryAttachToDesktopIconLayer(windowHandle, showWindow: false))
            {
                MoveToDynamicDesktopBottom(windowHandle, showWindow: false);
            }

            return;
        }

        MoveToDesktopBottom(windowHandle, showWindow: false);
    }

    /// <summary>
    /// Releases transient layer state after the HWND has been hidden. A hidden
    /// window has no resting band to join: preserve its owner bookkeeping and
    /// let the next prepared show select the desktop or raised layer. Reattaching
    /// here would restack Explorer and resample visible sibling backdrops.
    /// </summary>
    internal static void ReleaseHiddenWindowLayer(IntPtr windowHandle)
    {
        // Title editing can temporarily clear NOACTIVATE in desktop-pinned
        // mode. Restore it before the next AppWindow.Show can activate the HWND.
        ApplyDesktopPinnedActivationStyle(windowHandle);
        if (Win32Helper.IsWindowTopMost(windowHandle))
        {
            Win32Helper.ClearWindowTopMost(windowHandle);
        }
    }

    public static void HoldTemporaryTopMost(
        IntPtr windowHandle,
        bool showWindow = true)
    {
        ApplyDesktopPinnedActivationStyle(windowHandle);

        if (UsesDesktopPinnedMode())
        {
            if (!TryAttachToDesktopIconLayer(
                    windowHandle,
                    showWindow: showWindow))
            {
                MoveToDynamicDesktopBottom(windowHandle, showWindow);
            }

            return;
        }

        DetachFromDesktopIconLayerIfNeeded(windowHandle);
        RaiseWindowToNormalBandFront(windowHandle, showWindow);
    }

    /// <summary>
    /// Raises one dynamically layered widget to the top of the normal band in
    /// a single transaction. The historical implementation pulsed
    /// HWND_TOPMOST followed by HWND_NOTOPMOST: every pulse visited the
    /// topmost band and contested its tail with resident topmost floaters
    /// (IME candidate windows, magnifiers), which both sides read as
    /// flicker (#375). HWND_TOP on a non-topmost window already places it
    /// above every normal application window with the same end state.
    /// </summary>
    private static void RaiseWindowToNormalBandFront(
        IntPtr windowHandle,
        bool showWindow)
    {
        uint flags = Win32Helper.SWP_NOMOVE |
            Win32Helper.SWP_NOSIZE |
            Win32Helper.SWP_NOACTIVATE;
        if (showWindow)
        {
            flags |= Win32Helper.SWP_SHOWWINDOW;
        }

        _ = Win32Helper.SetWindowPos(
            windowHandle,
            Win32Helper.HWND_TOP,
            0,
            0,
            0,
            0,
            flags);
    }

    /// <summary>
    /// Keeps a transient overlay group in the topmost band without activating
    /// any member. Callers must clear the state when the exit animation ends.
    /// The input order is visually highest to lowest.
    /// </summary>
    public static void HoldGroupTopMostWithoutActivation(
        IReadOnlyList<IntPtr> windowHandles)
    {
        List<IntPtr> handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();

        // Set the lowest peer first so the final call leaves the first input
        // handle visually highest inside the topmost band.
        for (int index = handles.Count - 1; index >= 0; index--)
        {
            IntPtr handle = handles[index];
            ApplyDesktopPinnedActivationStyle(handle);
            DetachFromDesktopIconLayerIfNeeded(handle);
            Win32Helper.SetWindowTopMost(handle);
        }

        App.LogVerbose(
            $"[ZOrder] Topmost overlay group held count={handles.Count}");
    }

    public static void BringToFront(IntPtr windowHandle)
    {
        ApplyDesktopPinnedActivationStyle(windowHandle);

        if (UsesDesktopPinnedMode())
        {
            if (!TryAttachToDesktopIconLayer(windowHandle))
            {
                MoveToDynamicDesktopBottom(windowHandle);
            }

            return;
        }

        DetachFromDesktopIconLayerIfNeeded(windowHandle);
        Win32Helper.BringWindowToFront(windowHandle);
    }

    /// <summary>
    /// Lifts a resting widget above the raised desktop layer so it stays
    /// visible while Show Desktop is active.
    ///
    /// This deliberately does not go through <see cref="BringToFront"/>: that
    /// path drops the desktop-layer owner first, and the owner is what keeps the
    /// widget out of the shell's minimize storm in the first place — trading one
    /// Show Desktop failure for the next one. The raise is verified rather than
    /// assumed, because a widget that stayed under the desktop after a
    /// successful-looking SetWindowPos is exactly the symptom being fixed.
    /// </summary>
    internal static bool RaiseAboveDesktopLayer(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        if (Win32Helper.IsWindowTopMost(windowHandle))
        {
            // The raised band is the top of the NORMAL band. A topmost widget
            // would stay above every application after Show Desktop ends.
            Win32Helper.ClearWindowTopMost(windowHandle);
        }

        Win32Helper.BringWindowToFront(windowHandle);
        if (!IsDesktopLayerAboveWindow(windowHandle))
        {
            return true;
        }

        // HWND_TOP only re-orders the window inside its own owner band. A
        // DeskBox content window shares that band with the rest of the app's
        // windows, so the raise stops just above them and the raised desktop
        // root is still above the widget — measured on the reporting machine:
        // SetWindowPos(HWND_TOP) moved the widget from Z 586 to 575 while
        // Progman sat at 590, and the call reported success. A topmost
        // round-trip is the only transaction that crosses the band: the window
        // is parked in the topmost band and HWND_NOTOPMOST then drops it back
        // into the normal band at the top (Z 46 in the same measurement), which
        // is above the raised desktop. Both calls are issued back to back with
        // nothing in between, and the NOTOPMOST half runs even on a throw so a
        // widget is never left topmost.
        Win32Helper.SetWindowTopMost(windowHandle);
        try
        {
            // Parked in the topmost band; the pair must stay back to back, so
            // nothing runs here. The NOTOPMOST half in the finally is what
            // drops the widget back into the normal band at its top.
        }
        finally
        {
            Win32Helper.ClearWindowTopMost(windowHandle);
        }

        // The round trip is reported as the verification, not the two
        // SetWindowPos return values: a widget that ended up under the desktop
        // root anyway is exactly the symptom being fixed, and HWND_NOTOPMOST
        // landing in the normal band is not proof of where it landed relative
        // to the raised root.
        return !IsDesktopLayerAboveWindow(windowHandle);
    }

    /// <summary>
    /// Holds a DeskBox-owned auxiliary window (search popup, settings, desktop
    /// organization) in the topmost band above a raised quick-reveal widget
    /// group. The caller owns the release; see <see cref="ReleaseRaisedBandWindow"/>.
    /// </summary>
    internal static void HoldWindowAboveRaisedWidgets(IntPtr windowHandle)
    {
        Win32Helper.SetWindowTopMost(windowHandle);
    }

    /// <summary>
    /// Returns a raised-band guest to the normal Z-order band. When the session
    /// ended because the user activated a foreign application, the guest is
    /// placed directly below that window in a single transaction so it never
    /// covers the app the user just switched to; otherwise it lands at the top
    /// of the normal band as the still-active surface.
    /// </summary>
    internal static void ReleaseRaisedBandWindow(
        IntPtr windowHandle,
        RaisedBandReleasePlacement placement,
        IntPtr foreignForegroundRoot)
    {
        if (placement == RaisedBandReleasePlacement.BelowForeignForeground &&
            foreignForegroundRoot != IntPtr.Zero &&
            Win32Helper.IsWindow(foreignForegroundRoot))
        {
            Win32Helper.SetWindowPos(
                windowHandle,
                foreignForegroundRoot,
                0,
                0,
                0,
                0,
                Win32Helper.SWP_NOMOVE |
                    Win32Helper.SWP_NOSIZE |
                    Win32Helper.SWP_NOACTIVATE |
                    Win32Helper.SWP_NOOWNERZORDER);
            return;
        }

        Win32Helper.ClearWindowTopMost(windowHandle);
    }

    /// <summary>
    /// Raises one widget above its peers without activating it. In desktop-pinned
    /// mode the window remains attached to the desktop icon layer and only its
    /// sibling order changes.
    /// </summary>
    public static void BringAbovePeerWidgets(IntPtr windowHandle)
    {
        if (UsesDesktopPinnedMode())
        {
            MoveToDesktopBottom(windowHandle);
            return;
        }

        DetachFromDesktopIconLayerIfNeeded(windowHandle);
        Win32Helper.BringWindowTemporarilyToFront(windowHandle);
    }

    /// <summary>
    /// Raises a widget only within the Explorer desktop owner group. This is
    /// used by a capsule expanding in place: it must cover sibling widgets,
    /// but it must remain protected from Show Desktop when that preference is
    /// enabled. Tray-raised widgets intentionally use
    /// <see cref="BringAbovePeerWidgets"/> instead so they can appear above
    /// normal application windows.
    /// </summary>
    public static bool TryBringAbovePeerWidgetsAtDesktopLayer(IntPtr windowHandle)
    {
        // Ownership of SHELLDLL_DefView only enforces a minimum position
        // (above the owner); it never confines the window to the owner band.
        // HWND_TOP therefore reaches the top of the whole normal band — above
        // every application — so the expanded capsule is instead inserted
        // directly below the nearest visible foreign window above the group:
        // above sibling widgets, beneath every application (#574).
        if (!ShouldAttachRestingWindowToDesktop() ||
            !TryAttachToDesktopIconLayer(windowHandle, placeAtBottom: false))
        {
            return false;
        }

        return Win32Helper.SetWindowPos(
            windowHandle,
            FindInsertBelowAnchorForDesktopLayerRaise(windowHandle),
            0,
            0,
            0,
            0,
            Win32Helper.SWP_NOMOVE |
                Win32Helper.SWP_NOSIZE |
                Win32Helper.SWP_NOACTIVATE |
                Win32Helper.SWP_NOOWNERZORDER |
                Win32Helper.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Resolves the z-order ceiling for a desktop-layer peer raise: the
    /// nearest visible foreign window above the widget's group. The returned
    /// handle is used as the SetWindowPos insert-after anchor, so the raised
    /// widget lands directly below it. When no foreign window sits above the
    /// group, HWND_TOP is equivalent because nothing can be jumped over.
    /// DeskBox-owned surfaces, shell desktop windows, and invisible windows
    /// do not constrain the ceiling.
    /// </summary>
    private static IntPtr FindInsertBelowAnchorForDesktopLayerRaise(
        IntPtr windowHandle)
    {
        const int wsMinimizeStyle = 0x20000000;
        IntPtr current = Win32Helper.GetWindow(windowHandle, Win32Helper.GW_HWNDPREV);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            if (ClassifyWindowForBedding(current, wsMinimizeStyle) ==
                    DesktopLayerBeddingWindowKind.ForeignAppWindow &&
                !WidgetManager.IsTaskbarWindow(current))
            {
                return Win32Helper.ResolvePeerZOrderAnchor(windowHandle, current);
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDPREV);
        }

        return Win32Helper.HWND_TOP;
    }

    /// <summary>
    /// Guarantees the expanded capsule owns the top of the widget group, and
    /// verifies it, because a successful SetWindowPos call is not sufficient
    /// for windows owned by Explorer - Windows may still preserve an older
    /// owner-group order.
    /// <para>
    /// The escalation is deliberately ordered cheapest-first. This runs
    /// synchronously on the UI thread one statement before the expand morph
    /// starts, and a DeferWindowPos batch over the whole group makes DWM
    /// re-sample every acrylic widget: measured on a 165Hz display it cost a
    /// 110ms compositor stall and dropped 34 of the morph's 46 frames, while
    /// the collapse morph - whose peer-order pass is deferred until after the
    /// animation - stayed at 0 dropped frames. So the full order is only
    /// re-imposed when raising the active window alone did not achieve it.
    /// </para>
    /// </summary>
    public static bool EnsurePeerOrderHighestToLowest(
        IReadOnlyList<IntPtr> windowHandles)
    {
        List<IntPtr> handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count < 2)
        {
            return handles.Count == 1;
        }

        IntPtr activeWindow = handles[0];
        if (IsHighestPeer(activeWindow, handles))
        {
            return true;
        }

        bool raised = TryBringAbovePeerWidgetsAtDesktopLayer(activeWindow) ||
            TryBringAbovePeerWidgetsBehindForeground(activeWindow);
        if (!raised)
        {
            BringAbovePeerWidgets(activeWindow);
        }

        if (IsHighestPeer(activeWindow, handles))
        {
            return true;
        }

        bool reapplied = ApplyPeerOrderHighestToLowest(handles);
        bool verified = IsHighestPeer(activeWindow, handles);
        App.LogVerbose(
            $"[ZOrder] Expanded peer order fallback " +
            $"active=0x{activeWindow.ToInt64():X} " +
            $"raised={raised} reapplied={reapplied} verified={verified}");
        return verified;
    }

    private static bool IsPeerOrderAlreadyApplied(IReadOnlyList<IntPtr> handles)
    {
        var peers = new HashSet<IntPtr>(handles);
        var peersAboveHighest = new List<IntPtr>();
        IntPtr cursor = Win32Helper.GetWindow(handles[0], Win32Helper.GW_HWNDPREV);
        while (cursor != IntPtr.Zero)
        {
            if (peers.Contains(cursor))
            {
                peersAboveHighest.Add(cursor);
            }

            cursor = Win32Helper.GetWindow(cursor, Win32Helper.GW_HWNDPREV);
        }

        var orderFromHighest = new List<IntPtr>();
        cursor = handles[0];
        while (cursor != IntPtr.Zero)
        {
            if (peers.Contains(cursor))
            {
                orderFromHighest.Add(cursor);
            }

            cursor = Win32Helper.GetWindow(cursor, Win32Helper.GW_HWNDNEXT);
        }

        return IdleWidgetZOrderPolicy.MatchesRequestedOrder(
            handles,
            peersAboveHighest,
            orderFromHighest);
    }

    public static bool IsHighestPeer(
        IntPtr windowHandle,
        IReadOnlyCollection<IntPtr> peerWindowHandles)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        HashSet<IntPtr> peers = peerWindowHandles
            .Where(handle => handle != IntPtr.Zero && handle != windowHandle)
            .ToHashSet();
        IntPtr current = Win32Helper.GetWindow(windowHandle, Win32Helper.GW_HWNDPREV);
        while (current != IntPtr.Zero)
        {
            if (peers.Contains(current))
            {
                return false;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDPREV);
        }

        return true;
    }

    /// <summary>
    /// Moves a dynamically layered widget above its DeskBox peers without
    /// overtaking the current foreground application. This is used when a
    /// compact widget expands from hover after a tray-raised session has
    /// already returned control to another application.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a foreign foreground window was found and
    /// the widget was positioned behind it; otherwise <see langword="false"/>.
    /// </returns>
    public static bool TryBringAbovePeerWidgetsBehindForeground(IntPtr windowHandle)
    {
        if (UsesDesktopPinnedMode() ||
            windowHandle == IntPtr.Zero ||
            !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        IntPtr foregroundRoot = GetForegroundRoot(Win32Helper.GetForegroundWindow());

        if (foregroundRoot == IntPtr.Zero ||
            foregroundRoot == windowHandle ||
            !Win32Helper.IsWindow(foregroundRoot) ||
            IsDeskBoxWidgetBandSessionWindow(foregroundRoot) ||
            IsDesktopShellWindow(foregroundRoot))
        {
            return false;
        }

        return TryPlaceDynamicWindowBehindForeground(
            windowHandle,
            foregroundRoot,
            "peer-raise");
    }

    private static bool TryPlaceDynamicWindowBehindForeground(
        IntPtr windowHandle,
        IntPtr foregroundRoot,
        string reason)
    {
        bool attachedToDesktop = PrepareRestingWindowForRelativePlacement(windowHandle);

        // A topmost foreground window already owns the higher Z-order band, so
        // HWND_TOP safely places this non-topmost widget at the head of the
        // normal band. For a normal foreground window, inserting immediately
        // after it keeps that application visibly above the expanding widget.
        IntPtr insertAfter = Win32Helper.IsWindowTopMost(foregroundRoot)
            ? Win32Helper.HWND_TOP
            : foregroundRoot;
        bool moved = Win32Helper.SetWindowPos(
            windowHandle,
            insertAfter,
            0,
            0,
            0,
            0,
            Win32Helper.SWP_NOMOVE |
                Win32Helper.SWP_NOSIZE |
                Win32Helper.SWP_NOACTIVATE |
                Win32Helper.SWP_NOOWNERZORDER |
                Win32Helper.SWP_SHOWWINDOW);
        App.LogVerbose(
            $"[ZOrder] Place behind foreground reason={reason} " +
            $"widget=0x{windowHandle.ToInt64():X} " +
            $"foreground=0x{foregroundRoot.ToInt64():X} " +
            $"desktopAttached={attachedToDesktop} moved={moved}");
        return moved;
    }

    private static bool PrepareRestingWindowForRelativePlacement(IntPtr windowHandle)
    {
        bool attachedToDesktop =
            TryAttachRestingWindowWithoutChangingLevel(windowHandle);
        if (!attachedToDesktop)
        {
            DetachFromDesktopIconLayerIfNeeded(windowHandle);
        }

        if (Win32Helper.IsWindowTopMost(windowHandle))
        {
            Win32Helper.ClearWindowTopMost(windowHandle);
        }

        return attachedToDesktop;
    }

    internal static IntPtr GetForegroundRoot(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        // DeskBox widgets with KeepWidgetsVisibleOnShowDesktop attach their
        // GWLP_HWNDPARENT to Explorer's SHELLDLL_DefView. A raw GA_ROOTOWNER
        // walk crosses that boundary and resolves an active DeskBox widget or
        // owned popup to Progman/WorkerW, misclassifying DeskBox foregrounds
        // as desktop shell windows. Stop at the highest DeskBox window before
        // crossing into Explorer's desktop host.
        if (App.Current?.IsDeskBoxWindow(foreground) == true)
        {
            IntPtr highestDeskBox = foreground;
            IntPtr current = foreground;
            for (int depth = 0; depth < 32 && current != IntPtr.Zero; depth++)
            {
                IntPtr owner = Win32Helper.GetWindow(current, Win32Helper.GW_OWNER);
                IntPtr next = owner != IntPtr.Zero
                    ? owner
                    : Win32Helper.GetParent(current);
                if (next == IntPtr.Zero ||
                    next == current ||
                    IsDesktopShellWindow(next) ||
                    App.Current?.IsDeskBoxWindow(next) != true)
                {
                    break;
                }

                highestDeskBox = next;
                current = next;
            }

            return highestDeskBox;
        }

        IntPtr foregroundRoot = Win32Helper.GetAncestor(
            foreground,
            Win32Helper.GA_ROOTOWNER);
        return foregroundRoot == IntPtr.Zero
            ? foreground
            : foregroundRoot;
    }

    public static void BringGroupTemporarilyToFront(
        IReadOnlyList<IntPtr> windowHandles,
        IntPtr activeWindowHandle)
    {
        if (UsesDesktopPinnedMode())
        {
            return;
        }

        var handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count == 0)
        {
            return;
        }

        foreach (IntPtr handle in handles)
        {
            DetachFromDesktopIconLayerIfNeeded(handle);
        }

        // The whole group takes the top of the normal band in one atomic
        // relative ordering. The historical implementation pulsed every
        // window through HWND_TOPMOST and back (2N+2 transactions), which
        // visited the topmost band on every raise and contested its tail
        // with resident topmost floaters — IME candidate bars especially —
        // producing continuous flicker for both sides (#375). The end state
        // is unchanged: the group sits above all normal application windows
        // with the active window highest.
        IntPtr activeHandle = handles.Contains(activeWindowHandle)
            ? activeWindowHandle
            : handles[^1];
        List<IntPtr> orderedHandles = handles
            .Where(handle => handle != activeHandle)
            .Prepend(activeHandle)
            .ToList();
        ApplyWindowOrderHighestToLowest(
            orderedHandles,
            Win32Helper.HWND_TOP,
            "group-raise-normal-band");
        Win32Helper.BringWindowToFront(activeHandle);
        // #553: the trailing activation is redundant on every hot path — the
        // title click or tray activation already moved the foreground onto a
        // raised window by the time this runs — and this synchronous kernel
        // call deadlocked the UI thread when the input queue was still
        // draining after a long shell operation (drag/import). Skip it once
        // the raised band already owns the foreground; the skipped call was
        // only trying to establish exactly that state.
        IntPtr foregroundAtRaise = Win32Helper.GetForegroundWindow();
        if (foregroundAtRaise != IntPtr.Zero &&
            (handles.Contains(foregroundAtRaise) ||
                handles.Contains(GetForegroundRoot(foregroundAtRaise))))
        {
            return;
        }

        // (Literal call kept: pinned by WidgetZOrderRestoreContractTests
        // GroupRaise_TrailingActivationSkipsWhenBandOwnsForeground, which also
        // requires this to stay behind the foreground-ownership skip above.)
        Win32Helper.SetForegroundWindow(activeHandle);
        if (orderedHandles.Count > 1 &&
            Win32Helper.GetForegroundWindow() == activeHandle)
        {
            // When DeskBox entered BringGroupTemporarilyToFront as a background
            // process, the pre-activation HWND_TOP batch was clamped below the
            // prior foreground window while SetForegroundWindow lifted only
            // activeHandle above it. Re-applying the peer order now lifts the
            // rest of the band immediately instead of leaving it split for 220ms.
            ApplyWindowOrderHighestToLowest(
                orderedHandles,
                Win32Helper.HWND_TOP,
                "group-raise-post-activate");
            Win32Helper.BringWindowToFront(activeHandle);
        }
    }

    /// <summary>
    /// Raises the widget group when a title bar is clicked: the clicked
    /// widget is brought to the front and every peer is inserted behind it
    /// with one DeferWindowPos batch (a single same-band relative ordering —
    /// no widget crosses z-order bands on this path).
    ///
    /// History: before #375 this path flipped every widget through
    /// HWND_TOPMOST and back, which migrated each peer across DWM z-order
    /// bands twice per title click and recomposited untouched widgets
    /// (visible flicker). #375 replaced the pulse with the same-band
    /// insertion below, and the z-order contract (§2) now forbids moving
    /// peers through the topmost band — do not reintroduce it.
    /// </summary>
    public static void BringTitleActivatedGroupToFront(
        IReadOnlyList<IntPtr> windowHandles,
        IntPtr activeWindowHandle)
    {
        if (UsesDesktopPinnedMode())
        {
            return;
        }

        var handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count == 0)
        {
            return;
        }

        IntPtr activeHandle = handles.Contains(activeWindowHandle)
            ? activeWindowHandle
            : handles[0];

        // The clicked widget keeps the established transient-raise trick:
        // a brief TOPMOST placement drops it at the top of the normal band
        // when cleared, above every application window.
        DetachFromDesktopIconLayerIfNeeded(activeHandle);
        Win32Helper.SetWindowTopMost(activeHandle);
        Win32Helper.ClearWindowTopMost(activeHandle);
        Win32Helper.BringWindowToFront(activeHandle);
        // #553 (R22-S7-01): the title click already moved the foreground onto
        // the clicked widget, so this trailing activation is redundant in the
        // common path — and it is the same synchronous kernel call that
        // deadlocked the UI thread while the input queue drained after a long
        // shell operation. Skip it only when the clicked window itself owns the
        // foreground; a peer or a foreign window still gets the activation.
        IntPtr foregroundBeforeActivation = Win32Helper.GetForegroundWindow();
        bool activeOwnsForeground = foregroundBeforeActivation != IntPtr.Zero &&
            (foregroundBeforeActivation == activeHandle ||
                GetForegroundRoot(foregroundBeforeActivation) == activeHandle);
        if (!activeOwnsForeground)
        {
            Win32Helper.TrySetForegroundWindow(activeHandle, "title-activated-group");
        }

        List<IntPtr> peers = handles
            .Where(handle => handle != activeHandle)
            .ToList();
        if (peers.Count == 0)
        {
            return;
        }

        lock (s_desktopLayerLock)
        {
            foreach (IntPtr handle in peers)
            {
                DetachFromDesktopIconLayerIfNeeded(handle);
            }

            const uint flags =
                Win32Helper.SWP_NOMOVE |
                Win32Helper.SWP_NOSIZE |
                Win32Helper.SWP_NOACTIVATE |
                Win32Helper.SWP_NOOWNERZORDER |
                Win32Helper.SWP_SHOWWINDOW;

            IntPtr deferred = Win32Helper.BeginDeferWindowPos(peers.Count);
            IntPtr insertAfter = activeHandle;
            if (deferred != IntPtr.Zero)
            {
                foreach (IntPtr handle in peers)
                {
                    deferred = Win32Helper.DeferWindowPos(
                        deferred,
                        handle,
                        insertAfter,
                        0,
                        0,
                        0,
                        0,
                        flags);
                    if (deferred == IntPtr.Zero)
                    {
                        break;
                    }

                    insertAfter = handle;
                }

                if (deferred != IntPtr.Zero && Win32Helper.EndDeferWindowPos(deferred))
                {
                    App.LogVerbose(
                        $"[ZOrder] Title group raised batch active=0x{activeHandle.ToInt64():X} " +
                        $"count={peers.Count}");
                    return;
                }
            }

            // Fallback: same ordering with per-window calls, still without
            // any topmost round-trip on the peers. A failed move leaves the
            // chain anchored at the previous successful window so the group
            // stays contiguous.
            IntPtr fallbackInsertAfter = activeHandle;
            foreach (IntPtr handle in peers)
            {
                if (Win32Helper.SetWindowPos(
                    handle,
                    fallbackInsertAfter,
                    0,
                    0,
                    0,
                    0,
                    flags))
                {
                    fallbackInsertAfter = handle;
                }
            }

            App.LogVerbose(
                $"[ZOrder] Title group raised fallback active=0x{activeHandle.ToInt64():X} " +
                $"count={peers.Count}");
        }
    }

    /// <summary>
    /// Applies a deterministic peer order without activating, moving, or
    /// resizing any widget. The first handle is the visually highest peer.
    /// The current highest DeskBox peer supplies the global Z-order boundary,
    /// so normal desktop widgets do not jump above unrelated applications.
    /// </summary>
    public static bool ApplyPeerOrderHighestToLowest(
        IReadOnlyList<IntPtr> windowHandles)
    {
        List<IntPtr> handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count < 2)
        {
            return true;
        }

        // Avoid redundant SetWindowPos transactions when the relative peer
        // order is already applied.
        if (IsPeerOrderAlreadyApplied(handles))
        {
            App.LogVerbose(
                $"[ZOrder] Peer order unchanged count={handles.Count} " +
                $"highest=0x{handles[0].ToInt64():X}");
            return true;
        }

        IntPtr currentHighest = FindHighestPeer(handles);
        IntPtr boundary = currentHighest == IntPtr.Zero
            ? IntPtr.Zero
            : Win32Helper.GetWindow(currentHighest, Win32Helper.GW_HWNDPREV);
        return ApplyWindowOrderHighestToLowest(
            handles,
            Win32Helper.ResolvePeerZOrderAnchor(currentHighest, boundary),
            "idle-peer-order");
    }

    internal static bool ApplyPeerOrderWithinCurrentBands(IReadOnlyList<IntPtr> windowHandles)
    {
        List<IntPtr> handles = windowHandles
            .Where(handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct().ToList();
        if (handles.Count < 2)
        {
            return true;
        }

        var peers = handles.ToHashSet();
        var seen = new HashSet<IntPtr>();
        var observed = new List<WidgetPeerOrderWindow>();
        IntPtr cursor = FindHighestPeer(handles);
        while (cursor != IntPtr.Zero && observed.Count < MaxBeddingWalkWindows)
        {
            bool visible = Win32Helper.IsWindowVisible(cursor) &&
                !Win32Helper.IsWindowCloaked(cursor) &&
                !Win32Helper.IsIconic(cursor);
            observed.Add(new WidgetPeerOrderWindow(
                cursor, visible, Win32Helper.IsWindowTopMost(cursor)));
            if (peers.Contains(cursor) && seen.Add(cursor) && seen.Count == peers.Count)
            {
                break;
            }

            cursor = Win32Helper.GetWindow(cursor, Win32Helper.GW_HWNDNEXT);
        }

        IReadOnlyList<IReadOnlyList<IntPtr>>? bands =
            WidgetPeerOrderBandPolicy.Plan(handles, observed);
        if (bands is null)
        {
            App.LogVerbose("[ZOrder] Capsule peer repair deferred; native band snapshot incomplete");
            return false;
        }

        bool applied = true;
        foreach (IReadOnlyList<IntPtr> band in bands)
        {
            applied &= ApplyPeerOrderHighestToLowest(band);
        }

        return applied;
    }

    private static bool IsWindowChainAlreadyHighestToLowest(
        IReadOnlyList<IntPtr> handles,
        IntPtr boundary)
    {
        if (handles.Count == 0)
        {
            return false;
        }

        for (int index = 0; index < handles.Count - 1; index++)
        {
            if (Win32Helper.GetWindow(handles[index], Win32Helper.GW_HWNDNEXT) !=
                handles[index + 1])
            {
                return false;
            }
        }

        // HWND_TOP is a sentinel rather than a real window. It is only chosen
        // when the highest peer already had nothing above it, so the anchor is
        // verified by the same condition: no window sits above the first
        // handle. Returning false here unconditionally used to send every
        // title release and every capsule expand into an explicit reorder even
        // when the chain was already correct, and each of those moves makes
        // DWM re-sample the widget's acrylic backdrop - the edge flash users
        // reported on title-bar clicks.
        if (boundary == Win32Helper.HWND_TOP)
        {
            return Win32Helper.GetWindow(handles[0], Win32Helper.GW_HWNDPREV) ==
                IntPtr.Zero;
        }

        return Win32Helper.GetWindow(handles[0], Win32Helper.GW_HWNDPREV) == boundary;
    }

    /// <summary>
    /// Applies the target order by moving only the windows that are actually
    /// out of place. A title release, expand lease, or collapse changes the
    /// position of a single widget while every peer keeps its relative
    /// order; re-issuing DeferWindowPos for the untouched peers makes DWM
    /// re-sample each acrylic backdrop and shows up as an edge flash across
    /// the whole bar. <see cref="WidgetPeerOrderMovePlanner"/> owns the plan.
    /// Returns false when the live chain cannot be scanned reliably so the
    /// caller can fall back to the full reorder.
    /// </summary>
    private static bool TryApplyMinimalWindowMoves(
        IReadOnlyList<IntPtr> handles,
        IntPtr boundary,
        string reason)
    {
        var handleSet = new HashSet<IntPtr>(handles);
        List<IntPtr> current = [];
        IntPtr cursor = FindHighestPeer(handles);
        while (cursor != IntPtr.Zero)
        {
            if (handleSet.Contains(cursor))
            {
                current.Add(cursor);
            }

            cursor = Win32Helper.GetWindow(cursor, Win32Helper.GW_HWNDNEXT);
        }

        IReadOnlyList<WidgetPeerOrderMovePlanner.PeerOrderMove>? movers =
            WidgetPeerOrderMovePlanner.Plan(handles, current, boundary);
        if (movers is null)
        {
            return false;
        }

        if (movers.Count == 0)
        {
            return true;
        }

        const uint flags =
            Win32Helper.SWP_NOMOVE |
            Win32Helper.SWP_NOSIZE |
            Win32Helper.SWP_NOACTIVATE |
            Win32Helper.SWP_NOOWNERZORDER;

        IntPtr deferred = Win32Helper.BeginDeferWindowPos(movers.Count);
        foreach (WidgetPeerOrderMovePlanner.PeerOrderMove move in movers)
        {
            deferred = Win32Helper.DeferWindowPos(
                deferred,
                move.Handle,
                move.InsertAfter,
                0,
                0,
                0,
                0,
                flags);
            if (deferred == IntPtr.Zero)
            {
                break;
            }
        }

        if (deferred != IntPtr.Zero && Win32Helper.EndDeferWindowPos(deferred))
        {
            App.Log(
                $"[ZOrder] Window order minimized reason={reason} " +
                $"total={handles.Count} moved={movers.Count} " +
                $"kept={handles.Count - movers.Count} " +
                $"boundary=0x{boundary.ToInt64():X} highest=0x{handles[0].ToInt64():X}");
            // SetWindowPos retains native invalidation. Recalculating every
            // widget's nonclient frame here would restart unrelated material
            // composition after a single peer changed order.
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reasserts the raised band after one of its windows takes activation.
    /// A tray raise lifts the group while DeskBox may still be a background
    /// process, and Windows pins such windows below the foreground
    /// application — only the activating widget crosses that line. When the
    /// walk below the active widget still finds a foreign window before the
    /// remaining peers, the band is split and only the full group lift
    /// (which now runs from the foreground process) can repair it; an intact
    /// band keeps the repaint-free peer reorder.
    /// </summary>
    public static bool ApplyRaisedGroupReassertOrder(
        IReadOnlyList<IntPtr> orderedHandles,
        IntPtr activeWindowHandle)
    {
        if (UsesDesktopPinnedMode())
        {
            return false;
        }

        if (RaisedGroupReassertPolicy.Resolve(
                IsForeignWindowAboveRaisedPeers(orderedHandles)) ==
            RaisedGroupReassertPolicy.ReassertAction.LiftGroupAboveForeignWindows)
        {
            App.LogVerbose(
                "[ZOrder] Raised band split by foreign window; lifting group " +
                $"active=0x{activeWindowHandle.ToInt64():X} count={orderedHandles.Count}");
            BringGroupTemporarilyToFront(orderedHandles, activeWindowHandle);
            return true;
        }

        return ApplyPeerOrderHighestToLowest(orderedHandles);
    }

    /// <summary>
    /// Reports whether any window that DeskBox does not own sits between the
    /// active raised widget and its remaining peers — the raised band's
    /// integrity check. Invisible, cloaked, and minimized windows never split
    /// the band, and neither do DeskBox's own auxiliary surfaces.
    /// </summary>
    internal static bool IsForeignWindowAboveRaisedPeers(
        IReadOnlyList<IntPtr> orderedHandles,
        bool exemptShellDesktopWindows = false)
    {
        if (orderedHandles.Count < 2 ||
            orderedHandles[0] == IntPtr.Zero ||
            !Win32Helper.IsWindow(orderedHandles[0]))
        {
            return false;
        }

        const int WS_MINIMIZE = 0x20000000;
        var peers = new HashSet<IntPtr>(orderedHandles);
        int remainingPeers = orderedHandles.Count - 1;
        IntPtr current = Win32Helper.GetWindow(orderedHandles[0], Win32Helper.GW_HWNDNEXT);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            if (!peers.Contains(current))
            {
                DesktopLayerBeddingWindowKind kind =
                    ClassifyWindowForBedding(current, WS_MINIMIZE);
                if (kind != DesktopLayerBeddingWindowKind.IgnoredWindow &&
                    kind != DesktopLayerBeddingWindowKind.DeskBoxWindow &&
                    !(exemptShellDesktopWindows &&
                        kind == DesktopLayerBeddingWindowKind.ShellDesktopWindow))
                {
                    return true;
                }
            }
            else if (--remainingPeers == 0)
            {
                return false;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return false;
    }


    private static bool ApplyWindowOrderHighestToLowest(
        IReadOnlyList<IntPtr> handles,
        IntPtr boundary,
        string reason)
    {
        if (handles.Count == 0)
        {
            return true;
        }

        if (IsWindowChainAlreadyHighestToLowest(handles, boundary))
        {
            App.LogVerbose(
                $"[ZOrder] Window order already correct reason={reason} " +
                $"count={handles.Count} boundary=0x{boundary.ToInt64():X} " +
                $"highest=0x{handles[0].ToInt64():X}");
            return true;
        }

        lock (s_desktopLayerLock)
        {
            if (TryApplyMinimalWindowMoves(handles, boundary, reason))
            {
                return true;
            }
        }

        // Re-check window order after releasing the first lock. The chain
        // can change in that window — another thread applying a reorder, or
        // an out-of-lock topmost pulse on this thread — so a chain already
        // at the target order makes the DeferWindowPos fallback a no-op.
        if (IsWindowChainAlreadyHighestToLowest(handles, boundary))
        {
            App.LogVerbose(
                $"[ZOrder] Window order re-checked and already correct " +
                $"reason={reason} count={handles.Count}");
            return true;
        }

        lock (s_desktopLayerLock)
        {
            IntPtr insertAfter = boundary;
            const uint flags =
                Win32Helper.SWP_NOMOVE |
                Win32Helper.SWP_NOSIZE |
                Win32Helper.SWP_NOACTIVATE |
                Win32Helper.SWP_NOOWNERZORDER;

            IntPtr deferred = Win32Helper.BeginDeferWindowPos(handles.Count);
            if (deferred != IntPtr.Zero)
            {
                foreach (IntPtr handle in handles)
                {
                    deferred = Win32Helper.DeferWindowPos(
                        deferred,
                        handle,
                        insertAfter,
                        0,
                        0,
                        0,
                        0,
                        flags);
                    if (deferred == IntPtr.Zero)
                    {
                        break;
                    }

                    insertAfter = handle;
                }

                if (deferred != IntPtr.Zero && Win32Helper.EndDeferWindowPos(deferred))
                {
                    App.LogVerbose(
                        $"[ZOrder] Window order applied reason={reason} " +
                        $"count={handles.Count} boundary=0x{boundary.ToInt64():X} " +
                        $"highest=0x{handles[0].ToInt64():X}");
                    return true;
                }
            }

            insertAfter = boundary;
            bool succeeded = true;
            foreach (IntPtr handle in handles)
            {
                succeeded &= Win32Helper.SetWindowPos(
                    handle,
                    insertAfter,
                    0,
                    0,
                    0,
                    0,
                    flags);
                insertAfter = handle;
            }

            App.LogVerbose(
                $"[ZOrder] Window order fallback reason={reason} " +
                $"count={handles.Count} boundary=0x{boundary.ToInt64():X} " +
                $"highest=0x{handles[0].ToInt64():X} succeeded={succeeded}");
            return succeeded;
        }
    }

    public static void ReleaseWindow(IntPtr windowHandle)
    {
        DetachFromDesktopIconLayerIfNeeded(windowHandle);
    }

    public static void InvalidateDesktopIconViewCache()
    {
        lock (s_desktopLayerLock)
        {
            s_cachedDesktopIconView = IntPtr.Zero;
        }
    }

    public static bool UsesDesktopPinnedMode()
    {
        var settings = TryGetCurrentSettings();
        string mode = SettingsService.NormalizeWidgetLayerModeSetting(settings?.WidgetLayerMode);
        return string.Equals(mode, SettingsService.WidgetLayerModeDesktopPinned, StringComparison.Ordinal);
    }

    public static bool UsesQuickRevealMode()
    {
        var settings = TryGetCurrentSettings();
        string mode = SettingsService.NormalizeWidgetLayerModeSetting(settings?.WidgetLayerMode);
        return string.Equals(mode, SettingsService.WidgetLayerModeQuickReveal, StringComparison.Ordinal);
    }

    /// <summary>
    /// Determines whether a pointer press must leave the current foreground
    /// application active. Desktop-pinned widgets behave like desktop content:
    /// an exposed part can still receive the mouse message, but it must not
    /// activate and jump above another application. Suppression applies both
    /// when a foreign application owns the foreground and when the widget is
    /// geometrically covered by a foreign window — activating a DefView-owned
    /// HWND promotes the whole owner band above such windows even while the
    /// desktop shell owns the foreground (#574). Dynamic mode keeps the
    /// existing interactive raise behavior.
    /// </summary>
    public static bool ShouldSuppressPointerActivation(IntPtr windowHandle)
    {
        IntPtr foregroundRoot = GetForegroundRoot(Win32Helper.GetForegroundWindow());
        bool hasForeground =
            foregroundRoot != IntPtr.Zero &&
            Win32Helper.IsWindow(foregroundRoot);
        bool foregroundIsWidget =
            foregroundRoot == windowHandle ||
            App.Current?.WidgetManager?.IsWidgetWindow(foregroundRoot) == true ||
            DeskBox.Controls.WidgetContents.FileSurfaceContent.IsActiveStackPopoverWindow(foregroundRoot) ||
            DeskBox.Views.WidgetEditorPopoverWindow.IsActivePopoverWindow(foregroundRoot);

        return WidgetLayerPointerActivationPolicy.ShouldSuppress(
            UsesDesktopPinnedMode(),
            hasForeground,
            hasForeground && IsDesktopShellWindow(foregroundRoot),
            foregroundIsWidget,
            IsWindowCoveredByForeignWindow(windowHandle));
    }

    /// <summary>
    /// Keeps the activating mouse message when a user clicks a widget that was
    /// shown by Quick Reveal. Only one window in the revealed group can be the
    /// foreground window, so every other widget must explicitly opt out of the
    /// default activate-and-eat behavior for its first click.
    /// </summary>
    public static bool ShouldPreserveQuickRevealActivatingClick()
    {
        return WidgetLayerPointerActivationPolicy.ShouldPreserveActivatingClick(
            UsesQuickRevealMode(),
            App.Current?.WidgetManager?.WidgetsRaisedFromTray == true);
    }

    /// <summary>
    /// Allows a desktop-pinned widget to become active only when the current
    /// foreground belongs to the desktop shell or another widget. The
    /// WS_EX_NOACTIVATE resting style makes this decision before the routed
    /// pointer event, so clicking an exposed blank area cannot raise the whole
    /// HWND above a foreign application.
    /// </summary>
    public static bool TryAllowDesktopPinnedPointerActivation(IntPtr windowHandle)
    {
        if (!UsesDesktopPinnedMode())
        {
            SetWindowNoActivate(windowHandle, enabled: false);
            return true;
        }

        if (ShouldSuppressPointerActivation(windowHandle))
        {
            SetWindowNoActivate(windowHandle, enabled: true);
            return false;
        }

        SetWindowNoActivate(windowHandle, enabled: false);
        return true;
    }

    /// <summary>
    /// Temporarily removes the desktop-pinned no-activate style for an explicit
    /// keyboard-input interaction. The caller must restore the resting desktop
    /// layer immediately after activating the window.
    /// </summary>
    public static void PrepareForDesktopPinnedKeyboardInput(IntPtr windowHandle)
    {
        SetWindowNoActivate(windowHandle, enabled: false);
    }

    public static bool IsWindowNoActivate(IntPtr windowHandle)
    {
        return windowHandle != IntPtr.Zero &&
            (Win32Helper.GetWindowLong(windowHandle, Win32Helper.GWL_EXSTYLE) &
                Win32Helper.WS_EX_NOACTIVATE) != 0;
    }

    internal static void ApplyDesktopPinnedRestingActivationStyle(IntPtr windowHandle)
    {
        SetWindowNoActivate(windowHandle, UsesDesktopPinnedMode());
    }

    private static void ApplyDesktopPinnedActivationStyle(IntPtr windowHandle)
    {
        SetWindowNoActivate(windowHandle, UsesDesktopPinnedMode());
    }

    private static void SetWindowNoActivate(IntPtr windowHandle, bool enabled)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return;
        }

        int extendedStyle = Win32Helper.GetWindowLong(
            windowHandle,
            Win32Helper.GWL_EXSTYLE);
        int updatedStyle = enabled
            ? extendedStyle | Win32Helper.WS_EX_NOACTIVATE
            : extendedStyle & ~Win32Helper.WS_EX_NOACTIVATE;
        if (updatedStyle == extendedStyle)
        {
            return;
        }

        _ = Win32Helper.SetWindowLong(
            windowHandle,
            Win32Helper.GWL_EXSTYLE,
            updatedStyle);
        _ = Win32Helper.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            Win32Helper.SWP_NOMOVE |
                Win32Helper.SWP_NOSIZE |
                Win32Helper.SWP_NOZORDER |
                Win32Helper.SWP_NOACTIVATE |
                Win32Helper.SWP_FRAMECHANGED);
        App.LogVerbose(
            $"[WidgetLayer] no-activate style hwnd=0x{windowHandle.ToInt64():X} " +
            $"enabled={enabled}");
    }

    private static bool ShouldAttachRestingWindowToDesktop()
    {
        bool keepVisible = TryGetCurrentSettings()?
            .KeepWidgetsVisibleOnShowDesktop ?? true;
        return RelativeLayerRestorePolicy.ShouldAttachToDesktop(
            UsesDesktopPinnedMode(),
            keepVisible);
    }

    /// <summary>
    /// Public gate for visibility self-heals: resting widgets must be rescued
    /// from shell Show Desktop minimize/cloak storms only when the user asked
    /// for widgets to stay visible on Show Desktop.
    /// </summary>
    internal static bool ShouldKeepWidgetsVisibleOnShowDesktop()
    {
        return ShouldAttachRestingWindowToDesktop();
    }

    private static bool TryAttachRestingWindowWithoutChangingLevel(
        IntPtr windowHandle)
    {
        return ShouldAttachRestingWindowToDesktop() &&
               TryAttachToDesktopIconLayer(
                   windowHandle,
                   placeAtBottom: false);
    }

    private static bool TryAttachToDesktopIconLayer(
        IntPtr windowHandle,
        bool placeAtBottom = true,
        bool showWindow = true)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        if (Volatile.Read(ref s_startupDesktopLayerAttachmentDeferred))
        {
            App.LogVerbose(
                $"[Startup] Desktop-layer attach deferred hwnd=0x{windowHandle.ToInt64():X}");
            return false;
        }

        IntPtr desktopIconView = FindDesktopLayerOwner();
        if (desktopIconView == IntPtr.Zero)
        {
            App.Log("[WidgetLayer] DesktopPinned attach skipped: desktop layer owner not found");
            return false;
        }

        lock (s_desktopLayerLock)
        {
            bool ownerWasAlreadyAttached =
                s_desktopLayerAttachments.ContainsKey(windowHandle) &&
                Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT) == desktopIconView;
            if (!s_desktopLayerAttachments.ContainsKey(windowHandle))
            {
                s_desktopLayerAttachments[windowHandle] = new DesktopLayerAttachment(
                    Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT));
            }
            else
            {
                // R8 B15 (round-2 P3-08): the recorded original owner goes
                // stale when the owner was re-bound externally between
                // attaches (for example a failed raise). Re-capture the live
                // owner — unless it is already the desktop layer, in which
                // case the first capture still holds the true original.
                IntPtr reboundOwner = Win32Helper.GetWindowLongPtr(
                    windowHandle,
                    Win32Helper.GWLP_HWNDPARENT);
                if (reboundOwner != desktopIconView)
                {
                    s_desktopLayerAttachments[windowHandle] =
                        new DesktopLayerAttachment(reboundOwner);
                }
            }

            int attachError = 0;
            if (Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT) != desktopIconView)
            {
                Win32Helper.SetLastError(0);
                _ = Win32Helper.SetWindowLongPtr(
                    windowHandle,
                    Win32Helper.GWLP_HWNDPARENT,
                    desktopIconView);
                attachError = Marshal.GetLastPInvokeError();
            }

            IntPtr actualOwner = Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT);
            if (actualOwner != desktopIconView)
            {
                App.Log($"[WidgetLayer] DesktopPinned owner attach failed hwnd=0x{windowHandle.ToInt64():X} desktopLayerOwner=0x{desktopIconView.ToInt64():X} actual=0x{actualOwner.ToInt64():X} error={attachError}");
                RestoreOriginalOwner(windowHandle);
                s_cachedDesktopIconView = IntPtr.Zero;
                return false;
            }

            // A suppressed desktop-pinned click funnels through here on every
            // message (WM_MOUSEACTIVATE plus the XAML routed event). When the
            // owner is unchanged and the window already rests in the desktop
            // band, re-issuing HWND_BOTTOM / HWND_NOTOPMOST transactions only
            // repaints the DefView owner band and reads as flicker under a
            // covering application (#241/#249/#449). HWND_NOTOPMOST on an
            // already non-topmost window is documented as a no-op, so both
            // transactions are skipped for an already-bedded window.
            if (ownerWasAlreadyAttached &&
                !Win32Helper.IsWindowTopMost(windowHandle) &&
                (!placeAtBottom || IsWindowBeddedAtDesktopLayer(windowHandle)))
            {
                // Peer-only expansion asks for the existing owner without a
                // placement change. It must also skip the backdrop refresh
                // below: no native transaction happened to invalidate it.
                return true;
            }

            bool clearedTopMost = false;
            if (Win32Helper.IsWindowTopMost(windowHandle))
            {
                Win32Helper.ClearWindowTopMost(windowHandle);
                clearedTopMost = true;
            }

            if (placeAtBottom)
            {
                // No SWP_NOOWNERZORDER here. Sinking an owned window to the
                // bottom only keeps it visible because Windows moves its owner
                // - Explorer's desktop view - down with it. Blocking that put
                // the widget underneath the wallpaper, and it rendered blank
                // until some later Z-order pass lifted it back.
                uint flags = Win32Helper.SWP_NOMOVE |
                    Win32Helper.SWP_NOSIZE |
                    Win32Helper.SWP_NOACTIVATE;
                if (showWindow)
                {
                    flags |= Win32Helper.SWP_SHOWWINDOW;
                }

                Win32Helper.SetWindowPos(
                    windowHandle,
                    Win32Helper.HWND_BOTTOM,
                    0,
                    0,
                    0,
                    0,
                    flags);
            }

            t_lastAttachMovedZOrder = placeAtBottom || clearedTopMost;
            App.LogVerbose(
                $"[WidgetLayer] Desktop owner attached hwnd=0x{windowHandle.ToInt64():X} " +
                $"defView=0x{desktopIconView.ToInt64():X} bottom={placeAtBottom}");
            // Re-owning a window re-stacks it and, when it sinks, moves the
            // shared Explorer owner with it - both are move transactions that
            // freeze the acrylic backdrop sample of every widget in the band.
            InvalidateBackdropSampleAfterMove();
            return true;
        }
    }

    /// <summary>
    /// Walks the Z order below a desktop-pinned widget and reports whether it
    /// already rests in the Explorer desktop band: only DeskBox-owned windows,
    /// shell desktop windows (Progman/WorkerW/SHELLDLL_DefView), and visually
    /// meaningless windows (hidden, minimized, cloaked) may sit between the
    /// widget and the band bottom. A visible foreign application window below
    /// the widget means the group is floating above that application.
    /// </summary>
    internal static bool IsWindowBeddedAtDesktopLayer(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        const int WS_MINIMIZE = 0x20000000;
        var observations = new List<DesktopLayerBeddingWindowKind>();
        IntPtr current = Win32Helper.GetWindow(windowHandle, Win32Helper.GW_HWNDNEXT);
        while (current != IntPtr.Zero && observations.Count < MaxBeddingWalkWindows)
        {
            DesktopLayerBeddingWindowKind kind = ClassifyWindowForBedding(current, WS_MINIMIZE);
            if (kind == DesktopLayerBeddingWindowKind.ShellDesktopWindow &&
                Win32Helper.IsWindowTopMost(current))
            {
                // During Win+D / Aero Peek, Explorer temporarily promotes the
                // DefView WorkerW to WS_EX_TOPMOST while Progman stays at the
                // bottom of the normal band; only a non-topmost shell window
                // marks the true normal-band desktop floor.
                kind = DesktopLayerBeddingWindowKind.IgnoredWindow;
            }

            observations.Add(kind);
            if (kind == DesktopLayerBeddingWindowKind.ShellDesktopWindow)
            {
                break;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return DesktopLayerBeddingPolicy.IsBeddedAtDesktopLayer(observations);
    }

    /// <summary>
    /// Resolves the first foreign window found below a desktop-pinned widget,
    /// or <see cref="IntPtr.Zero"/> when the widget is safely bedded. The
    /// returned handle identifies the leak witness for conservative
    /// confirmations across repeated observations.
    /// </summary>
    internal static IntPtr FindForeignWindowBelow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return IntPtr.Zero;
        }

        const int WS_MINIMIZE = 0x20000000;
        IntPtr current = Win32Helper.GetWindow(windowHandle, Win32Helper.GW_HWNDNEXT);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            DesktopLayerBeddingWindowKind kind = ClassifyWindowForBedding(current, WS_MINIMIZE);
            if (kind == DesktopLayerBeddingWindowKind.ShellDesktopWindow &&
                !Win32Helper.IsWindowTopMost(current))
            {
                return IntPtr.Zero;
            }

            if (kind == DesktopLayerBeddingWindowKind.ForeignAppWindow)
            {
                return current;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// True when this window can be what hides another window: on screen, in the
    /// normal band, and not one of this application's own surfaces.
    ///
    /// Every clause is load-bearing, and each one was a live defect:
    /// <list type="bullet">
    /// <item>Minimized windows are not drawn, so they hide nothing — and Show
    /// Desktop leaves the whole normal band in exactly that state.</item>
    /// <item>DWM-cloaked windows are composed away (Explorer cloaks whole
    /// virtual-desktop groups that way), so they are invisible even while
    /// <c>IsWindowVisible</c> reports true.</item>
    /// <item>Topmost windows sit <em>above</em> the desktop layer, so they can
    /// never be what the desktop covers something with. The taskbar and any
    /// always-on-top overlay (a security suite's shield, a GPU overlay) are
    /// permanently above Progman; counting them made "is anything visible above
    /// the desktop root" answer yes forever, so the desktop never read as
    /// raised and the heal undid its own raise on the next watchdog tick.</item>
    /// <item>This application's own widgets are skipped because the Show Desktop
    /// heal deliberately raises them above the desktop layer; counting them
    /// would make that raise look like "an application came back".</item>
    /// </list>
    /// </summary>
    private static bool IsNormalBandBlocker(IntPtr windowHandle)
    {
        return Win32Helper.IsWindowVisible(windowHandle) &&
            !Win32Helper.IsIconic(windowHandle) &&
            !Win32Helper.IsWindowTopMost(windowHandle) &&
            !Win32Helper.IsWindowCloaked(windowHandle) &&
            !BelongsToCurrentProcess(windowHandle);
    }

    /// <summary>
    /// Reports whether the desktop layer is currently on TOP of the normal band
    /// — the state Show Desktop / Win+D produces. True when no normal-band
    /// window sits above the desktop root in Z order; see
    /// <see cref="IsNormalBandBlocker"/> for what does and does not count.
    ///
    /// This is deliberately independent of the widgets: the caller uses it to
    /// decide when to stop treating the desktop as raised, and a widget-based
    /// test would flip as soon as the heal raised the widget itself.
    /// </summary>
    internal static bool IsDesktopLayerRaised()
    {
        IntPtr iconView = GetDesktopIconViewHandle();
        if (iconView == IntPtr.Zero)
        {
            return false;
        }

        IntPtr desktopRoot = Win32Helper.GetAncestor(iconView, Win32Helper.GA_ROOT);
        if (desktopRoot == IntPtr.Zero)
        {
            desktopRoot = iconView;
        }

        IntPtr current = Win32Helper.GetWindow(desktopRoot, Win32Helper.GW_HWNDPREV);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            if (IsNormalBandBlocker(current))
            {
                return false;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDPREV);
        }

        return true;
    }

    /// <summary>
    /// Reports whether the shell desktop layer is what hides this window right
    /// now — that is, whether the desktop root sits above it in Z order.
    ///
    /// This is the Show Desktop detector that does not rely on the foreground
    /// window. Show Desktop (and Win+D) raises Progman/WorkerW above the whole
    /// normal band WITHOUT taking the foreground, so a foreground comparison
    /// sees the previously active application and concludes nothing happened.
    ///
    /// Comparing Z-order positions is the only test that survives a real
    /// desktop. Asking instead for "the first visible window above the widget,
    /// is it the desktop root?" cannot work: the taskbar, a security suite's
    /// always-on-top helper, and any other normal-band overlay sit between the
    /// widget and the desktop root, so that walk reports "not covered" while the
    /// desktop is in fact above the widget. Measured on the reporting machine:
    /// at rest Progman is Z index 589 with the widgets at 572-586 (desktop below
    /// them, nothing to heal), and under Show Desktop Progman is index 44 with
    /// the same widgets still at 572-586 (desktop above them, every widget
    /// hidden). Only the comparison tells those two states apart.
    /// </summary>
    internal static bool IsDesktopLayerAboveWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        IntPtr iconView = GetDesktopIconViewHandle();
        if (iconView == IntPtr.Zero)
        {
            return false;
        }

        IntPtr desktopRoot = Win32Helper.GetAncestor(iconView, Win32Helper.GA_ROOT);
        if (desktopRoot == IntPtr.Zero)
        {
            desktopRoot = iconView;
        }

        // Whichever of the two the walk from the top reaches first is the higher
        // window. It stops at the first hit, so the cost is the smaller of the
        // two Z indices: a few dozen windows while the desktop is raised, and
        // bounded by the widget's own index otherwise.
        IntPtr current = Win32Helper.GetTopWindow(IntPtr.Zero);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxZOrderWalkWindows)
        {
            if (current == windowHandle)
            {
                return false;
            }

            if (current == desktopRoot)
            {
                return true;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return false;
    }

    /// <summary>
    /// Reports whether a visible foreign application window both sits above
    /// the widget in Z order and geometrically overlaps it. Activating a
    /// DefView-owned HWND promotes the whole owner band above every such
    /// window (#454/#574), so pointer clicks on an overlapped pinned widget
    /// must not activate even when the desktop shell owns the foreground; a
    /// fully exposed widget may still activate so keyboard flows (rename,
    /// text entry, file shortcuts) keep working. Promotion over a
    /// non-overlapping window is visually invisible, so only intersecting
    /// windows count. The taskbar is neutral: an auto-hide taskbar overlaps
    /// widgets without an activation being able to disturb it.
    /// </summary>
    public static bool IsWindowCoveredByForeignWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !Win32Helper.IsWindow(windowHandle))
        {
            return false;
        }

        if (!Win32Helper.GetWindowRect(windowHandle, out Win32Helper.RECT widgetRect))
        {
            return false;
        }

        const int wsMinimizeStyle = 0x20000000;
        IntPtr current = Win32Helper.GetWindow(windowHandle, Win32Helper.GW_HWNDPREV);
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            if (ClassifyWindowForBedding(current, wsMinimizeStyle) ==
                    DesktopLayerBeddingWindowKind.ForeignAppWindow &&
                !WidgetManager.IsTaskbarWindow(current) &&
                Win32Helper.GetWindowRect(current, out Win32Helper.RECT coverRect) &&
                RectsIntersect(widgetRect, coverRect))
            {
                return true;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDPREV);
        }

        return false;
    }

    private static bool RectsIntersect(Win32Helper.RECT first, Win32Helper.RECT second)
    {
        return first.Left < second.Right &&
            second.Left < first.Right &&
            first.Top < second.Bottom &&
            second.Top < first.Bottom;
    }

    // The walk terminates at Progman after a handful of windows in a healthy
    // session; the cap only guards against a pathological cycle.
    private const int MaxBeddingWalkWindows = 256;

    // A top-down Z-order walk has to pass every window above the target, and a
    // busy desktop keeps 600+ top-level windows around, so this cap is far
    // larger than the bedding walk's. It exists only to bound the loop if the
    // Z-order chain ever cycles.
    private const int MaxZOrderWalkWindows = 8192;

    /// <summary>
    /// DeskBox surfaces are classified by process, not by the registered
    /// window set: every widget, owned flyout, and auxiliary surface of this
    /// application lives in the current process, and none of them may ever
    /// witness a desktop-band leak. This also keeps the module-boundary
    /// budget of this file free of new App-level global accesses.
    /// </summary>
    private static DesktopLayerBeddingWindowKind ClassifyWindowForBedding(
        IntPtr windowHandle,
        int wsMinimizeStyle)
    {
        if (!Win32Helper.IsWindowVisible(windowHandle) ||
            Win32Helper.IsWindowCloaked(windowHandle) ||
            (Win32Helper.GetWindowLong(windowHandle, Win32Helper.GWL_STYLE) & wsMinimizeStyle) != 0)
        {
            return DesktopLayerBeddingWindowKind.IgnoredWindow;
        }

        if (BelongsToCurrentProcess(windowHandle))
        {
            return DesktopLayerBeddingWindowKind.DeskBoxWindow;
        }

        return IsDesktopShellWindow(windowHandle)
            ? DesktopLayerBeddingWindowKind.ShellDesktopWindow
            : DesktopLayerBeddingWindowKind.ForeignAppWindow;
    }

    private static bool BelongsToCurrentProcess(IntPtr windowHandle)
    {
        _ = Win32Helper.GetWindowThreadProcessId(windowHandle, out uint processId);
        return processId == (uint)Environment.ProcessId;
    }

    private static void DetachFromDesktopIconLayerIfNeeded(IntPtr windowHandle)
    {
        lock (s_desktopLayerLock)
        {
            if (!s_desktopLayerAttachments.ContainsKey(windowHandle))
            {
                return;
            }

            RestoreOriginalOwner(windowHandle);
        }
    }

    private static void MoveToDynamicDesktopBottom(
        IntPtr windowHandle,
        bool showWindow = true)
    {
        // Try to attach to desktop icon layer to prevent Win+D from hiding the window
        // while maintaining dynamic layer behavior (can be raised on interaction)
        if (TryAttachToDesktopIconLayer(
                windowHandle,
                showWindow: showWindow))
        {
            return;
        }

        // Fallback: detach and use NOTOPMOST
        DetachFromDesktopIconLayerIfNeeded(windowHandle);
        Win32Helper.ClearWindowTopMost(windowHandle);
        Win32Helper.SetWindowToBottom(windowHandle);
    }

    private static void RestoreOriginalOwner(IntPtr windowHandle)
    {
        if (!s_desktopLayerAttachments.TryGetValue(windowHandle, out var attachment))
        {
            return;
        }

        // R8 B15 (round-2 P3-08): validate before writing GWLP_HWNDPARENT.
        // A dead or reused recorded owner would rebind the window to a
        // random handle, and a current owner that is neither the recorded
        // original nor the desktop layer means someone else re-owned the
        // window since — restoring then would clobber that binding.
        IntPtr currentOwner = Win32Helper.GetWindowLongPtr(
            windowHandle,
            Win32Helper.GWLP_HWNDPARENT);
        bool originalIsLive = attachment.OriginalOwner == IntPtr.Zero ||
            Win32Helper.IsWindow(attachment.OriginalOwner);
        bool ownerStillControlled = currentOwner == attachment.OriginalOwner ||
            (currentOwner != IntPtr.Zero && currentOwner == FindDesktopLayerOwner());
        if (originalIsLive && ownerStillControlled)
        {
            Win32Helper.SetLastError(0);
            _ = Win32Helper.SetWindowLongPtr(
                windowHandle,
                Win32Helper.GWLP_HWNDPARENT,
                attachment.OriginalOwner);
            Win32Helper.SetWindowPos(
                windowHandle,
                Win32Helper.HWND_NOTOPMOST,
                0,
                0,
                0,
                0,
                Win32Helper.SWP_NOMOVE |
                    Win32Helper.SWP_NOSIZE |
                    Win32Helper.SWP_NOACTIVATE |
                    Win32Helper.SWP_NOOWNERZORDER);
            App.LogVerbose($"[WidgetLayer] DesktopPinned owner detached hwnd=0x{windowHandle.ToInt64():X}");
        }
        else
        {
            App.Log(
                $"[WidgetLayer] DesktopPinned owner restore skipped hwnd=0x{windowHandle.ToInt64():X} " +
                $"originalLive={originalIsLive} currentOwner=0x{currentOwner.ToInt64():X}");
        }

        s_desktopLayerAttachments.Remove(windowHandle);
    }

    private static IntPtr FindDesktopIconView()
    {
        if (s_cachedDesktopIconView != IntPtr.Zero &&
            Win32Helper.IsWindow(s_cachedDesktopIconView) &&
            IsVerifiedDesktopIconView(s_cachedDesktopIconView))
        {
            return s_cachedDesktopIconView;
        }

        s_cachedDesktopIconView = IntPtr.Zero;

        // Only use a SHELLDLL_DefView that Explorer has already created.
        // Verify the parent is a real Progman/WorkerW desktop host (not a #32770
        // file dialog or Explorer folder window) and never force WorkerW creation
        // here: doing so during login can race Explorer's icon-layout restoration.
        IntPtr existingDefView = IntPtr.Zero;
        Win32Helper.EnumWindows((hWnd, _) =>
        {
            if (!DesktopBlankHitTest.IsVerifiedDesktopShellWindow(hWnd, allowDefView: false))
            {
                return true;
            }

            IntPtr defView = FindDesktopIconViewChild(hWnd);
            if (defView != IntPtr.Zero)
            {
                existingDefView = defView;
                return false; // stop enumeration
            }

            return true;
        }, IntPtr.Zero);

        if (existingDefView != IntPtr.Zero)
        {
            s_cachedDesktopIconView = existingDefView;
            return s_cachedDesktopIconView;
        }

        // The caller already has a bottom-of-desktop fallback and can retry on a
        // later layer operation after Explorer finishes initializing.
        return IntPtr.Zero;
    }

    internal static bool IsShellDesktopForeground()
    {
        IntPtr foreground = Win32Helper.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        IntPtr iconView = GetDesktopIconViewHandle();
        if (iconView == IntPtr.Zero)
        {
            return false;
        }

        if (foreground == iconView)
        {
            return true;
        }

        IntPtr desktopRoot = Win32Helper.GetAncestor(iconView, Win32Helper.GA_ROOT);
        if (desktopRoot == IntPtr.Zero)
        {
            desktopRoot = iconView;
        }

        if (foreground == desktopRoot)
        {
            return true;
        }

        IntPtr foregroundRoot = Win32Helper.GetAncestor(foreground, Win32Helper.GA_ROOT);
        return foregroundRoot != IntPtr.Zero && foregroundRoot == desktopRoot;
    }

    internal static IntPtr GetDesktopIconViewHandle()
    {
        return FindDesktopIconView();
    }

    /// <summary>
    /// The window a resting widget takes as its owner so it rides the desktop
    /// layer. SetWindowLongPtr(GWLP_HWNDPARENT) only honours a <em>top-level</em>
    /// window, and the icon view itself is a child of Progman or WorkerW: owning
    /// a widget to it is accepted without an error and then silently dropped, so
    /// the read-back stays zero and every attach "failed" (#ShowDesktop). The
    /// root ancestor is the real desktop-layer window, so it is what the owner
    /// has to be. Icon geometry still reads the child through
    /// <see cref="GetDesktopIconViewHandle"/>.
    /// </summary>
    private static IntPtr FindDesktopLayerOwner()
    {
        IntPtr iconView = FindDesktopIconView();
        if (iconView == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        IntPtr root = Win32Helper.GetAncestor(iconView, Win32Helper.GA_ROOT);
        return root != IntPtr.Zero ? root : iconView;
    }

    internal static bool IsVerifiedDesktopIconView(IntPtr defViewHandle)
    {
        if (defViewHandle == IntPtr.Zero || !Win32Helper.IsShellDefViewWindow(defViewHandle))
        {
            return false;
        }

        IntPtr parent = Win32Helper.GetChildParent(defViewHandle);
        return parent != IntPtr.Zero &&
               DesktopBlankHitTest.IsVerifiedDesktopShellWindow(parent, allowDefView: false);
    }

    private static bool IsDeskBoxWidgetBandSessionWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero ||
            App.Current is not { } app ||
            !app.IsDeskBoxWindow(windowHandle))
        {
            return false;
        }

        Win32Helper.GetWindowThreadProcessId(windowHandle, out uint processId);
        if (app.BelongsToSettingsHostProcess(processId) ||
            app.BelongsToStudioHostProcess(processId))
        {
            return false;
        }

        IntPtr visibleSettings = app.GetVisibleSettingsWindowHandle();
        if (visibleSettings != IntPtr.Zero && windowHandle == visibleSettings)
        {
            return false;
        }

        IntPtr studioHost = app.GetStudioHostWindowHandle();
        if (studioHost != IntPtr.Zero && windowHandle == studioHost)
        {
            return false;
        }

        return true;
    }

    private static IntPtr FindHighestPeer(IReadOnlyCollection<IntPtr> handles)
    {
        var peers = handles.ToHashSet();
        IntPtr current = Win32Helper.GetWindow(handles.First(), Win32Helper.GW_HWNDFIRST);
        while (current != IntPtr.Zero)
        {
            if (peers.Contains(current))
            {
                return current;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return handles.FirstOrDefault();
    }

    private static IntPtr FindDesktopIconViewChild(IntPtr windowHandle)
    {
        IntPtr direct = Win32Helper.FindWindowEx(windowHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (direct != IntPtr.Zero)
        {
            return direct;
        }

        // Win11 24H2+ / wallpaper-engine tolerance: probe 1-level child WorkerW under Progman.
        IntPtr childWorker = Win32Helper.FindWindowEx(windowHandle, IntPtr.Zero, "WorkerW", null);
        while (childWorker != IntPtr.Zero)
        {
            IntPtr nested = Win32Helper.FindWindowEx(childWorker, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (nested != IntPtr.Zero)
            {
                return nested;
            }

            childWorker = Win32Helper.FindWindowEx(windowHandle, childWorker, "WorkerW", null);
        }

        return IntPtr.Zero;
    }

    private static bool IsDesktopShellWindow(IntPtr windowHandle)
    {
        return DesktopBlankHitTest.IsVerifiedDesktopShellWindow(
            windowHandle,
            allowDefView: true);
    }

    private static Models.AppSettings? TryGetCurrentSettings() =>
        App.Current?.SettingsService?.Settings;

    public static bool UsesDynamicGroupClickRaiseMode()
    {
        if (UsesDesktopPinnedMode() || UsesQuickRevealMode())
        {
            return false;
        }

        string scope = SettingsService.NormalizeDynamicClickRaiseScopeSetting(
            TryGetCurrentSettings()?.DynamicClickRaiseScope);
        return string.Equals(
            scope,
            SettingsService.DynamicClickRaiseScopeGroup,
            StringComparison.Ordinal);
    }

    internal static void RecordWidgetMouseActivate()
    {
        Volatile.Write(ref s_lastAnyWidgetMouseActivateTick, Environment.TickCount64);
    }

    public static void DetachSingleDynamicWidgetForInteraction(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || UsesDesktopPinnedMode())
        {
            return;
        }

        DetachFromDesktopIconLayerIfNeeded(windowHandle);
    }

    public static bool BringGroupToNormalBandWithoutActivation(
        IReadOnlyList<IntPtr> windowHandles,
        string reason)
    {
        if (UsesDesktopPinnedMode())
        {
            return false;
        }

        List<IntPtr> handles = windowHandles
            .Where(static handle => handle != IntPtr.Zero && Win32Helper.IsWindow(handle))
            .Distinct()
            .ToList();
        if (handles.Count == 0)
        {
            return false;
        }

        foreach (IntPtr handle in handles)
        {
            DetachFromDesktopIconLayerIfNeeded(handle);
        }

        return ApplyWindowOrderHighestToLowest(
            handles,
            Win32Helper.HWND_TOP,
            reason);
    }

    private static bool RestoreGroupToDesktopBottomAtomically(
        IReadOnlyList<IntPtr> handles,
        string reason)
    {
        bool attachToDesktop = ShouldAttachRestingWindowToDesktop();
        foreach (IntPtr handle in handles)
        {
            ApplyDesktopPinnedActivationStyle(handle);
            if (attachToDesktop)
            {
                if (!TryAttachToDesktopIconLayer(handle, placeAtBottom: false))
                {
                    DetachFromDesktopIconLayerIfNeeded(handle);
                }
            }
            else
            {
                DetachFromDesktopIconLayerIfNeeded(handle);
            }
        }

        bool alreadyBedded = handles.All(static handle =>
            !Win32Helper.IsWindowTopMost(handle) &&
            IsWindowBeddedAtDesktopLayer(handle));
        if (alreadyBedded &&
            (handles.Count < 2 || IsPeerOrderAlreadyApplied(handles)))
        {
            return true;
        }

        foreach (IntPtr handle in handles)
        {
            if (Win32Helper.IsWindowTopMost(handle))
            {
                Win32Helper.ClearWindowTopMost(handle);
            }
        }

        IntPtr lowestForeign = FindLowestForeignWindowAnchor(handles[0]);
        if (lowestForeign != IntPtr.Zero)
        {
            return ApplyWindowOrderHighestToLowest(
                handles,
                lowestForeign,
                $"group-bottom-{reason}");
        }

        if (handles.Count == 1)
        {
            if (!IsWindowBeddedAtDesktopLayer(handles[0]))
            {
                _ = Win32Helper.SetWindowPos(
                    handles[0],
                    Win32Helper.HWND_BOTTOM,
                    0,
                    0,
                    0,
                    0,
                    Win32Helper.SWP_NOMOVE |
                        Win32Helper.SWP_NOSIZE |
                        Win32Helper.SWP_NOACTIVATE |
                        Win32Helper.SWP_NOOWNERZORDER);
            }

            return true;
        }

        return ApplyPeerOrderHighestToLowest(handles);
    }

    private static IntPtr FindLowestForeignWindowAnchor(IntPtr seedWindow)
    {
        if (seedWindow == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        const int wsMinimizeStyle = 0x20000000;
        IntPtr current = Win32Helper.GetWindow(seedWindow, Win32Helper.GW_HWNDFIRST);
        IntPtr lowestForeign = IntPtr.Zero;
        int visited = 0;
        while (current != IntPtr.Zero && visited++ < MaxBeddingWalkWindows)
        {
            DesktopLayerBeddingWindowKind kind = ClassifyWindowForBedding(current, wsMinimizeStyle);
            if (kind == DesktopLayerBeddingWindowKind.ShellDesktopWindow &&
                !Win32Helper.IsWindowTopMost(current))
            {
                break;
            }

            if (!Win32Helper.IsWindowTopMost(current) &&
                kind == DesktopLayerBeddingWindowKind.ForeignAppWindow &&
                !WidgetManager.IsTaskbarWindow(current))
            {
                lowestForeign = current;
            }

            current = Win32Helper.GetWindow(current, Win32Helper.GW_HWNDNEXT);
        }

        return lowestForeign;
    }

    internal readonly record struct UnsolicitedZOrderSuppressionDecision(
        bool Suppress,
        bool MayBeDynamicDesktopClick);

    private static readonly HashSet<IntPtr> s_pendingShowDesktopDemoteRebeds = [];

    internal static bool TryArmShowDesktopDemoteRebed(IntPtr windowHandle)
    {
        lock (s_desktopLayerLock)
        {
            return s_pendingShowDesktopDemoteRebeds.Add(windowHandle);
        }
    }

    internal static void ClearShowDesktopDemoteRebed(IntPtr windowHandle)
    {
        lock (s_desktopLayerLock)
        {
            _ = s_pendingShowDesktopDemoteRebeds.Remove(windowHandle);
        }
    }

    internal static bool IsDesktopHostTopMost(IntPtr windowHandle = default)
    {
        IntPtr defView;
        lock (s_desktopLayerLock)
        {
            defView = s_cachedDesktopIconView;
        }

        if (defView != IntPtr.Zero &&
            (!Win32Helper.IsWindow(defView) || !IsVerifiedDesktopIconView(defView)))
        {
            defView = IntPtr.Zero;
        }

        if (defView == IntPtr.Zero && windowHandle != IntPtr.Zero)
        {
            IntPtr liveOwner = Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT);
            if (liveOwner != IntPtr.Zero &&
                Win32Helper.IsWindow(liveOwner) &&
                IsVerifiedDesktopIconView(liveOwner))
            {
                defView = liveOwner;
            }
        }

        if (defView == IntPtr.Zero)
        {
            lock (s_desktopLayerLock)
            {
                defView = FindDesktopIconView();
            }
        }

        if (defView == IntPtr.Zero || !Win32Helper.IsWindow(defView))
        {
            return false;
        }

        if (Win32Helper.IsWindowTopMost(defView))
        {
            return true;
        }

        IntPtr host = Win32Helper.GetChildParent(defView);
        if (host != IntPtr.Zero && Win32Helper.IsWindowTopMost(host))
        {
            return true;
        }

        IntPtr root = Win32Helper.GetAncestor(defView, Win32Helper.GA_ROOT);
        return root != IntPtr.Zero && Win32Helper.IsWindowTopMost(root);
    }

    internal static UnsolicitedZOrderSuppressionDecision EvaluateUnsolicitedZOrderSuppression(
        uint flags,
        bool isAuthorizedZOrderChangeInProgress,
        bool isAtDesktopLayer,
        bool hasExpandedLease,
        bool isDesktopPinnedMode,
        bool isQuickRevealMode,
        bool isBoundsInteracting,
        bool isRaisedFromTray,
        bool isWindowValidAndVisible,
        bool isOwnedByDesktopShell,
        bool isTopMostTransitionOrState,
        bool isWindowsKeyDown,
        bool isSelfRecentlyClicked,
        bool isAnyWidgetRecentlyActivated,
        bool isAnyMouseButtonDown,
        bool isLeftMouseButtonDown,
        bool isPointerOverVerifiedDesktop)
    {
        if ((flags & Win32Helper.SWP_NOZORDER) != 0 ||
            isAuthorizedZOrderChangeInProgress ||
            !isAtDesktopLayer ||
            (hasExpandedLease && !isDesktopPinnedMode) ||
            isBoundsInteracting ||
            isRaisedFromTray ||
            isQuickRevealMode ||
            !isWindowValidAndVisible ||
            !isOwnedByDesktopShell ||
            isTopMostTransitionOrState ||
            isWindowsKeyDown)
        {
            return new UnsolicitedZOrderSuppressionDecision(false, false);
        }

        if (!isDesktopPinnedMode && isSelfRecentlyClicked)
        {
            return new UnsolicitedZOrderSuppressionDecision(false, false);
        }

        if (isAnyWidgetRecentlyActivated)
        {
            return new UnsolicitedZOrderSuppressionDecision(true, false);
        }

        if (isAnyMouseButtonDown && isPointerOverVerifiedDesktop)
        {
            bool mayBeDynamicDesktopClick = !isDesktopPinnedMode && isLeftMouseButtonDown;
            return new UnsolicitedZOrderSuppressionDecision(true, mayBeDynamicDesktopClick);
        }

        return new UnsolicitedZOrderSuppressionDecision(false, false);
    }

    internal static bool ShouldSuppressUnsolicitedZOrderChange(
        IntPtr windowHandle,
        IntPtr insertAfter,
        uint flags,
        bool isAtDesktopLayer,
        bool hasExpandedLease,
        bool isBoundsInteracting,
        bool isRaisedFromTray,
        long lastDirectMouseActivateTick,
        out bool mayBeDynamicDesktopClick)
    {
        mayBeDynamicDesktopClick = false;
        bool isDesktopPinnedMode = UsesDesktopPinnedMode();
        bool isQuickRevealMode = UsesQuickRevealMode();
        if ((flags & Win32Helper.SWP_NOZORDER) != 0 ||
            Win32Helper.IsAuthorizedZOrderChangeInProgress ||
            !isAtDesktopLayer ||
            (hasExpandedLease && !isDesktopPinnedMode) ||
            isBoundsInteracting ||
            isRaisedFromTray ||
            isQuickRevealMode ||
            windowHandle == IntPtr.Zero ||
            !Win32Helper.IsWindowVisible(windowHandle))
        {
            return false;
        }

        IntPtr owner = Win32Helper.GetWindowLongPtr(windowHandle, Win32Helper.GWLP_HWNDPARENT);
        bool isOwnedByDesktopShell = owner != IntPtr.Zero && IsVerifiedDesktopIconView(owner);
        if (!isOwnedByDesktopShell)
        {
            return false;
        }

        bool isTopMostInsertAfter =
            insertAfter == Win32Helper.HWND_TOPMOST ||
            insertAfter == Win32Helper.HWND_NOTOPMOST ||
            (insertAfter != IntPtr.Zero &&
             insertAfter != Win32Helper.HWND_BOTTOM &&
             Win32Helper.IsWindow(insertAfter) &&
             Win32Helper.IsWindowTopMost(insertAfter));
        bool isTopMostTransitionOrState =
            isTopMostInsertAfter ||
            IsDesktopHostTopMost(windowHandle) ||
            Win32Helper.IsWindowTopMost(windowHandle);
        bool isWindowsKeyDown =
            Win32Helper.IsKeyPressed(Windows.System.VirtualKey.LeftWindows) ||
            Win32Helper.IsKeyPressed(Windows.System.VirtualKey.RightWindows);

        long nowTick = Environment.TickCount64;
        bool isSelfRecentlyClicked =
            lastDirectMouseActivateTick > 0 &&
            nowTick - lastDirectMouseActivateTick <= 350;
        long lastAnyWidgetActivate = Volatile.Read(ref s_lastAnyWidgetMouseActivateTick);
        bool isAnyWidgetRecentlyActivated =
            lastAnyWidgetActivate > 0 &&
            nowTick - lastAnyWidgetActivate <= 350;

        bool isAnyMouseButtonDown = Win32Helper.IsAnyMouseButtonDown();
        bool isLeftMouseButtonDown = isAnyMouseButtonDown && Win32Helper.IsLeftMouseButtonDown();
        bool isPointerOverVerifiedDesktop =
            isAnyMouseButtonDown &&
            Win32Helper.GetCursorPos(out Win32Helper.POINT cursorPt) &&
            DesktopBlankHitTest.IsVerifiedDesktopShellWindow(
                Win32Helper.WindowFromPoint(cursorPt),
                allowDefView: true);

        UnsolicitedZOrderSuppressionDecision decision = EvaluateUnsolicitedZOrderSuppression(
            flags,
            isAuthorizedZOrderChangeInProgress: false,
            isAtDesktopLayer,
            hasExpandedLease,
            isDesktopPinnedMode,
            isQuickRevealMode,
            isBoundsInteracting,
            isRaisedFromTray,
            isWindowValidAndVisible: true,
            isOwnedByDesktopShell,
            isTopMostTransitionOrState,
            isWindowsKeyDown,
            isSelfRecentlyClicked,
            isAnyWidgetRecentlyActivated,
            isAnyMouseButtonDown,
            isLeftMouseButtonDown,
            isPointerOverVerifiedDesktop);
        mayBeDynamicDesktopClick = decision.MayBeDynamicDesktopClick;
        return decision.Suppress;
    }

    internal static bool IsWindowOrOwnedByWidget(
        IntPtr candidateWindow,
        IntPtr widgetWindowHandle)
    {
        if (candidateWindow == IntPtr.Zero || widgetWindowHandle == IntPtr.Zero)
        {
            return false;
        }

        IntPtr current = candidateWindow;
        for (int depth = 0; depth < 32 && current != IntPtr.Zero; depth++)
        {
            if (current == widgetWindowHandle)
            {
                return true;
            }

            if (IsDesktopShellWindow(current))
            {
                return false;
            }

            IntPtr owner = Win32Helper.GetWindow(current, Win32Helper.GW_OWNER);
            IntPtr next = owner != IntPtr.Zero
                ? owner
                : Win32Helper.GetParent(current);
            if (next == current)
            {
                break;
            }

            current = next;
        }

        return false;
    }

    private sealed record DesktopLayerAttachment(IntPtr OriginalOwner);
}

internal sealed class DesktopIconViewStabilityTracker
{
    private readonly int _requiredStableSamples;
    private IntPtr _candidate;
    private int _stableSampleCount;

    public DesktopIconViewStabilityTracker(int requiredStableSamples)
    {
        _requiredStableSamples = Math.Max(1, requiredStableSamples);
    }

    public bool Observe(IntPtr desktopIconView)
    {
        if (desktopIconView == IntPtr.Zero)
        {
            _candidate = IntPtr.Zero;
            _stableSampleCount = 0;
            return false;
        }

        if (desktopIconView != _candidate)
        {
            _candidate = desktopIconView;
            _stableSampleCount = 1;
        }
        else
        {
            _stableSampleCount++;
        }

        return _stableSampleCount >= _requiredStableSamples;
    }
}

internal static class WidgetLayerPointerActivationPolicy
{
    public static bool ShouldSuppress(
        bool usesDesktopPinnedMode,
        bool hasForegroundWindow,
        bool foregroundIsDesktopShell,
        bool foregroundIsWidget,
        bool coveredByForeignWindow)
    {
        return usesDesktopPinnedMode &&
            (coveredByForeignWindow ||
                (hasForegroundWindow &&
                    !foregroundIsDesktopShell &&
                    !foregroundIsWidget));
    }

    public static bool ShouldPreserveActivatingClick(
        bool usesQuickRevealMode,
        bool widgetsRaisedFromTray)
    {
        return usesQuickRevealMode && widgetsRaisedFromTray;
    }
}
