using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace DeskBox.Services;

public static class AppRelaunchService
{
    private static readonly object s_gate = new();
    private static Process? s_pendingRestartProcess;

    // Store builds do not ship DeskBox.Updater (excluded from Store packaging),
    // so the relaunch is delegated to the WinAppSDK restart agent from the
    // graceful-shutdown tail instead of a detached helper process.
    public static bool PendingOsRestartOnShutdown { get; set; }

    public static AppRelaunchScheduleResult ScheduleAfterCurrentProcessExit()
    {
        lock (s_gate)
        {
            if (s_pendingRestartProcess is { } existing)
            {
                try
                {
                    if (!existing.HasExited)
                    {
                        return AppRelaunchScheduleResult.StartedSuccessfully;
                    }
                }
                catch (InvalidOperationException)
                {
                }

                existing.Dispose();
                s_pendingRestartProcess = null;
            }

            if (AppDistributionService.Current.IsMicrosoftStore ||
                AppDistributionService.Current.IsPackaged)
            {
                PendingOsRestartOnShutdown = true;
                return AppRelaunchScheduleResult.StartedSuccessfully;
            }

            string appPath = AppExecutablePath.ResolveMainExecutablePath() ?? Path.Combine(AppContext.BaseDirectory, "DeskBox.exe");
            if (!File.Exists(appPath))
            {
                return AppRelaunchScheduleResult.Failed("DeskBox.exe was not found.");
            }

            try
            {
                string helperPath = AppUpdateService.PrepareDetachedUpdaterHelper(
                    AppContext.BaseDirectory,
                    DeskBoxDataPathService.Current.UpdatesDirectory);
                if (!File.Exists(helperPath))
                {
                    return AppRelaunchScheduleResult.Failed("DeskBox.Updater.exe was not found.");
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = helperPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(helperPath) ?? AppContext.BaseDirectory
                };
                startInfo.ArgumentList.Add("--restart-only");
                startInfo.ArgumentList.Add("--pid");
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("--app");
                startInfo.ArgumentList.Add(appPath);
                s_pendingRestartProcess = Process.Start(startInfo);
                return s_pendingRestartProcess is null
                    ? AppRelaunchScheduleResult.Failed("DeskBox.Updater.exe did not start.")
                    : AppRelaunchScheduleResult.StartedSuccessfully;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                           InvalidOperationException or Win32Exception)
            {
                App.Log($"[Relaunch] Failed to schedule app restart: {ex}");
                return AppRelaunchScheduleResult.Failed(ex.Message);
            }
        }
    }

    public static void CancelScheduledRestart()
    {
        Process? process;
        lock (s_gate)
        {
            PendingOsRestartOnShutdown = false;
            process = s_pendingRestartProcess;
            s_pendingRestartProcess = null;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                App.Log("[Relaunch] Canceled pending restart helper after shutdown preflight failure.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            App.Log($"[Relaunch] Could not cancel pending restart helper: {ex.Message}");
        }
        finally
        {
            process.Dispose();
        }
    }
}

public sealed record AppRelaunchScheduleResult(bool Started, string? ErrorMessage)
{
    public static AppRelaunchScheduleResult StartedSuccessfully { get; } = new(true, null);

    public static AppRelaunchScheduleResult Failed(string errorMessage) => new(false, errorMessage);
}
