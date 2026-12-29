using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private BehaviorMonitor? behavior;
    private long notifiedBehavior, nextResponse, nextBehaviorCheck, nextBalloon;
    private Task? responseTask;
    private Guid lastResponse;
    private BehaviorWindow? behaviorWindow;

    private void InitializeBehavior(ICollector collector)
    {
        // Listens only after the user has chosen a mode.
        if (modern) StartNewPrograms();
        if (modern && settingsFile != null) StartUpdates();
        // Offscreen checks and synthetic collectors must not create personal telemetry logs.
        if (settingsFile == null || collector is not WindowsCollector windows) return;
        behavior = new BehaviorMonitor(preferences.Behavior ?? new BehaviorOptions());
        LoadAlertRules();
        windows.Behavior = behavior;
        behavior.Start();
    }

    private void OpenBehavior(ProcessKey? process = null)
    {
        if (modern)
        {
            ShowScreen("Activity & evidence");
            activityScreen!.FocusProcess(process);
            return;
        }
        if (behavior == null)
        {
            MessageBox.Show(this, "Behavior telemetry is available in the normal Windows dashboard.");
            return;
        }
        if (behaviorWindow == null || behaviorWindow.IsDisposed)
        {
            behaviorWindow = new BehaviorWindow(behavior, () => lastSample, SaveMonitoring);
            behaviorWindow.Show(this);
        }
        behaviorWindow.FocusProcess(process);
        behaviorWindow.Activate();
    }

    private void UpdateBehavior()
    {
        if (behavior is not { } monitor || Environment.TickCount64 < nextBehaviorCheck) return;
        nextBehaviorCheck = Environment.TickCount64 + 2000;
        long alerts = monitor.AlertCount;
        if (modern) AnnounceAlerts(monitor);
        else if (alerts != notifiedBehavior)
        {
            if (tray.Visible && Environment.TickCount64 >= nextBalloon)
            {
                notifiedBehavior = alerts;
                nextBalloon = Environment.TickCount64 + 10000;
                tray.ShowBalloonTip(5000, "Process behavior alert",
                    "Review new process activity alerts in AV-Scan → Activity & evidence.", ToolTipIcon.Warning);
            }
        }
        if (alerts == 0 || !monitor.Options.AutomaticProtection || responseTask is { IsCompleted: false } ||
            Environment.TickCount64 < nextResponse || lastSample == null) return;
        // A restricted destination or unusual permission is not proof of malware.
        // Automatic response is a Defender file scan only, never killing/suspending a process,
        // changing a firewall rule, disabling security or reading credential contents.
        var alert = monitor.SnapshotEvents().FirstOrDefault(e => e.Severity == "High" &&
            e.Source != "Local protection" && e.Key.Verified && e.Id != lastResponse &&
            DateTimeOffset.UtcNow - e.Time < TimeSpan.FromMinutes(1));
        if (alert == null) return;
        lastResponse = alert.Id;
        var process = lastSample.Ram?.Processes.FirstOrDefault(p => p.Key == alert.Key);
        string? path = process?.Path;
        if (path == null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || !File.Exists(path) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) || !ProcessActions.Allowed(alert.Key))
        {
            monitor.RecordResponse(alert, "Skipped: verified non-system executable unavailable.");
            nextResponse = Environment.TickCount64 + 60000;
            return;
        }
        nextResponse = Environment.TickCount64 + 10 * 60 * 1000;
        responseTask = Task.Run(async () =>
        {
            try
            {
                ProcessActions.Check(alert.Key);
                var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Windows Defender", "MpCmdRun.exe");
                if (!File.Exists(executable))
                {
                    monitor.RecordResponse(alert, "Defender command-line tool unavailable. Review alert manually.");
                    return;
                }
                var request = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "-Scan", "-ScanType", "3", "-File", path }) request.ArgumentList.Add(arg);
                using var child = Process.Start(request);
                if (child == null) { monitor.RecordResponse(alert, "Defender did not start."); return; }
                monitor.RecordResponse(alert, "Requested Defender custom scan; remediation follows Windows Defender policy.");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5));
                monitor.RecordResponse(alert, $"Defender scan exited with code 0x{child.ExitCode:X8}; consult Protection History.");
            }
            catch (Exception ex) { monitor.RecordResponse(alert, "Scan unavailable or incomplete: " + ex.GetType().Name); }
        });
    }
}
