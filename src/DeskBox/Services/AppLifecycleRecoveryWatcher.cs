using DeskBox.Helpers;
using DeskBox.Platform;
using Microsoft.UI.Dispatching;

namespace DeskBox.Services;

/// <summary>
/// Listens for application-wide lifecycle signals that are otherwise easy to
/// miss when individual widgets are hidden or Explorer is restarted.
/// </summary>
internal sealed class AppLifecycleRecoveryWatcher : IDisposable
{
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmNcDestroy = 0x0082;
    private const uint NotifyForThisSession = 0;
    private static readonly uint s_taskbarCreatedMessage = Win32Helper.RegisterWindowMessage("TaskbarCreated");
    private static readonly UIntPtr SubclassId = new(0xDBA7);
    private static readonly TimeSpan RecoveryDelay = TimeSpan.FromMilliseconds(420);

    private readonly IntPtr _hWnd;
    private readonly DispatcherQueueTimer _timer;
    private readonly Action<string> _recoveryAction;
    private readonly Func<string, bool>? _endSessionAction;
    private readonly Win32Helper.SubclassProc _subclassProc;
    private bool _isDisposed;
    private bool _isSubclassInstalled;
    private bool _sessionNotificationRegistered;
    private bool _shutdownBlockReasonSet;
    private IntPtr _powerNotifyHandle;
    private string _pendingReasons = string.Empty;

    /// <summary>
    /// Optional gate-event sink (spec 5.6): receives "session-locked" /
    /// "session-unlocked" / "display-power-off" / "display-power-on" so the
    /// topology gate can park restores while the session is locked or the
    /// screen is off. Separate from the recovery action on purpose — gate
    /// events must never schedule a restore by themselves.
    /// </summary>
    private readonly Action<string>? _gateEventAction;

    public AppLifecycleRecoveryWatcher(
        IntPtr hWnd,
        DispatcherQueue dispatcherQueue,
        Action<string> recoveryAction,
        Func<string, bool>? endSessionAction = null,
        Action<string>? gateEventAction = null)
    {
        _hWnd = hWnd;
        _recoveryAction = recoveryAction;
        _endSessionAction = endSessionAction;
        _gateEventAction = gateEventAction;
        _subclassProc = CallbackDepth.WrapSubclassProc(WindowSubclassProc);
        _timer = dispatcherQueue.CreateTimer();
        _timer.Interval = RecoveryDelay;
        _timer.IsRepeating = false;
        _timer.Tick += RecoveryTimer_Tick;

        if (_hWnd == IntPtr.Zero)
        {
            return;
        }

        _isSubclassInstalled = Win32Helper.SetWindowSubclass(
            _hWnd,
            _subclassProc,
            SubclassId,
            UIntPtr.Zero);

        try
        {
            _sessionNotificationRegistered = Win32Helper.WTSRegisterSessionNotification(
                _hWnd,
                NotifyForThisSession);
        }
        catch (DllNotFoundException)
        {
            App.Log("[Lifecycle] Session notifications are unavailable on this system.");
        }
        catch (EntryPointNotFoundException)
        {
            App.Log("[Lifecycle] Session notification API is unavailable on this system.");
        }
        catch (Exception ex)
        {
            App.Log($"[Lifecycle] Session notification registration failed: {ex.Message}");
        }

        try
        {
            Guid displayStateGuid = Win32Helper.ConsoleDisplayStatePowerSetting;
            _powerNotifyHandle = Win32Helper.RegisterPowerSettingNotification(
                _hWnd,
                ref displayStateGuid,
                Win32Helper.DeviceNotifyWindowHandle);
        }
        catch (Exception ex)
        {
            App.Log($"[Lifecycle] Power setting notification registration failed: {ex.Message}");
        }

        App.Log(
            $"[Lifecycle] Recovery watcher attached hwnd=0x{_hWnd.ToInt64():X} " +
            $"subclass={_isSubclassInstalled} session={_sessionNotificationRegistered}");
    }

    private IntPtr WindowSubclassProc(
        IntPtr hWnd,
        uint message,
        UIntPtr wParam,
        IntPtr lParam,
        UIntPtr subclassId,
        UIntPtr refData)
    {
        string? gateEvent =
            AppLifecycleRecoverySignalClassifier.ResolveGateEvent(
                message,
                wParam,
                lParam);
        string? recoveryReason =
            AppLifecycleRecoverySignalClassifier.ResolveRecoveryReason(
                message,
                wParam,
                lParam,
                s_taskbarCreatedMessage);
        if (gateEvent is not null)
        {
            RaiseGateEvent(gateEvent);
            if (gateEvent == "session-locked")
            {
                App.Log("[Lifecycle] Session ended or locked; deferring external-state recovery.");
            }
        }

        if (recoveryReason == "display-power-off")
        {
            // Screen-off is a gate signal only: topology churn while the
            // display is off must not schedule a restore (spec 5.6).
        }
        else if (recoveryReason is not null)
        {
            QueueRecovery(recoveryReason);
        }
        else if (message == WmQueryEndSession)
        {
            bool allowEndSession = InvokeEndSessionAction("query-end-session");
            if (allowEndSession)
            {
                ClearShutdownBlockReason();
                return new IntPtr(1);
            }

            if (!_shutdownBlockReasonSet)
            {
                try
                {
                    string reason = App.Current?.LocalizationService?.T(
                        "Lifecycle.PendingTodoSaveShutdownReason") ??
                        "DeskBox is saving pending Todo edits. Retry sign-out after saving finishes.";
                    _shutdownBlockReasonSet = Win32Helper.ShutdownBlockReasonCreate(
                        _hWnd,
                        reason);
                    if (!_shutdownBlockReasonSet)
                    {
                        App.Log("[Lifecycle] Could not set the Todo save shutdown-block reason.");
                    }
                }
                catch (EntryPointNotFoundException ex)
                {
                    App.Log($"[Lifecycle] Shutdown-block reason API is unavailable; session-end remains blocked: {ex.Message}");
                }
                catch (Exception ex)
                {
                    App.Log($"[Lifecycle] Could not set the Todo save shutdown-block reason; session-end remains blocked: {ex.Message}");
                }
            }

            return IntPtr.Zero;
        }
        else if (message == WmEndSession)
        {
            if (wParam != UIntPtr.Zero)
            {
                InvokeEndSessionAction("end-session");
            }

            ClearShutdownBlockReason();
        }
        else if (message == WmNcDestroy)
        {
            Dispose();
        }

        return Win32Helper.DefSubclassProc(hWnd, message, wParam, lParam);
    }

    private bool InvokeEndSessionAction(string reason)
    {
        try
        {
            return _endSessionAction?.Invoke(reason) ?? true;
        }
        catch (Exception ex)
        {
            App.Log($"[Lifecycle] End-session callback failed: {ex.Message}");
            return false;
        }
    }

    internal void ClearEndSessionBlockReason() => ClearShutdownBlockReason();

    private void ClearShutdownBlockReason()
    {
        if (!_shutdownBlockReasonSet)
        {
            return;
        }

        _shutdownBlockReasonSet = false;
        if (!Win32Helper.ShutdownBlockReasonDestroy(_hWnd))
        {
            App.Log("[Lifecycle] Could not clear the Todo save shutdown-block reason.");
        }
    }

    private void RaiseGateEvent(string? eventName)
    {
        if (eventName is null)
        {
            return;
        }

        try
        {
            _gateEventAction?.Invoke(eventName);
        }
        catch (Exception ex)
        {
            App.Log($"[Lifecycle] Gate event '{eventName}' failed: {ex.Message}");
        }
    }

    private void QueueRecovery(string reason)
    {
        if (_isDisposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_pendingReasons))
        {
            _pendingReasons = reason;
        }
        else if (!_pendingReasons.Contains(reason, StringComparison.Ordinal))
        {
            _pendingReasons += "," + reason;
        }

        _timer.Stop();
        _timer.Interval = RecoveryDelay;
        _timer.Start();
    }

    private void RecoveryTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _timer.Stop();
        if (_isDisposed || string.IsNullOrWhiteSpace(_pendingReasons))
        {
            return;
        }

        string reasons = _pendingReasons;
        _pendingReasons = string.Empty;
        try
        {
            _recoveryAction(reasons);
        }
        catch (Exception ex)
        {
            App.Log($"[Lifecycle] Recovery callback failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _timer.Stop();
        _timer.Tick -= RecoveryTimer_Tick;

        if (_powerNotifyHandle != IntPtr.Zero)
        {
            try
            {
                Win32Helper.UnregisterPowerSettingNotification(_powerNotifyHandle);
            }
            catch
            {
                // Best effort during teardown; the window is going away.
            }

            _powerNotifyHandle = IntPtr.Zero;
        }

        if (_sessionNotificationRegistered)
        {
            try
            {
                Win32Helper.WTSUnRegisterSessionNotification(_hWnd);
            }
            catch
            {
                // Best effort during teardown; the window is going away.
            }

            _sessionNotificationRegistered = false;
        }

        if (_isSubclassInstalled)
        {
            Win32Helper.RemoveWindowSubclass(_hWnd, _subclassProc, SubclassId);
            _isSubclassInstalled = false;
        }

        ClearShutdownBlockReason();
    }
}
