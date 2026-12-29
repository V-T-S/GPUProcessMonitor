using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly ContextMenuStrip processMenu = new(), trayMenu = new();
    private readonly NotifyIcon tray = new();
    private readonly Alerts alerts = new();
    private readonly SettingsFile? settingsFile;
    private Preferences preferences = new();
    private GpuProcess? target;
    private bool dialogOpen;
    private TrafficLog? trafficLog;

    private void EnableRates()
    {
        if (MessageBox.Show(this, "Administrator access adds traffic rates per program and more activity detail. Restart the monitor as administrator? In-memory history will restart. Saved logs are kept.",
            "Restart as administrator", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        try
        {
            settingsFile?.Save(CurrentPreferences());
            using var app = Process.Start(new ProcessStartInfo(Application.ExecutablePath)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory
            });
            if (app != null) Close();
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Exception e) { ShowError(e); }
    }

    private void ConfigureActions()
    {
        preferences = settingsFile?.Load() ?? new();
        interval.SelectedIndex = Array.IndexOf(Intervals, preferences.Interval);
        window.SelectedIndex = Array.IndexOf(Windows, preferences.History);
        sensorSwitch.Checked = preferences.Sensors;
        tray.Icon = logo;
        tray.Text = Text;
        tray.ContextMenuStrip = trayMenu;
        trayMenu.Items.Add("Show monitor", null, (_, _) => RestoreWindow());
        var pauseItem = trayMenu.Items.Add("Pause", null, (_, _) => Toggle());
        trayMenu.Opening += (_, _) => pauseItem.Text = sampler.Paused ? "Resume" : "Pause";
        trayMenu.Items.Add("Exit", null, (_, _) => Close());
        tray.DoubleClick += (_, _) => RestoreWindow();
        Shown += (_, _) => tray.Visible = settingsFile != null;
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && preferences.TrayOnMinimize && tray.Visible) Hide();
        };
        tray.BalloonTipClicked += (_, _) => OpenAnnounced();
        FormClosing += (_, _) =>
        {
            try { settingsFile?.Save(CurrentPreferences()); }
            catch (Exception e) { ShowError(e); }
        };
        table.ContextMenuStrip = processMenu;
        table.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || table.Selected is not { } p) return;
            if (e.ColumnIndex is 7 or 8) ShowPeers($"pid:{p.Info.Key.Pid}");
            else OpenBehavior(p.Info.Key);
        };
        ToolStripItem AddItem(string label, Action<GpuProcess> callback) =>
            processMenu.Items.Add(label, null, (_, _) =>
            {
                try { if (target != null) callback(target); }
                catch (Exception e) { ShowError(e); }
            });
        AddItem("Process details…", Inspect);
        AddItem("Activity & evidence…", p => OpenBehavior(p.Info.Key));
        AddItem("Connections…", p => ShowPeers($"pid:{p.Info.Key.Pid}"));
        AddItem("Copy PID", p => Clipboard.SetText(p.Info.Key.Pid.ToString()));
        var copy = AddItem("Copy executable path", p => Clipboard.SetText(p.Info.Path!));
        var folder = AddItem("Open file location", OpenLocation);
        processMenu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem priority = new("Set priority");
        foreach (var level in new[] { ProcessPriorityClass.Idle, ProcessPriorityClass.BelowNormal,
            ProcessPriorityClass.Normal, ProcessPriorityClass.AboveNormal, ProcessPriorityClass.High })
            priority.DropDownItems.Add(level.ToString(), null, (_, _) =>
            {
                if (target is { } p) Change(p, level, false);
            });
        processMenu.Items.Add(priority);
        var end = AddItem("End process…", p => Change(p, null, false));
        var tree = AddItem("End process tree…", p => Change(p, null, true));
        processMenu.Opening += (_, e) =>
        {
            target = table.Selected;
            if (target == null) { e.Cancel = true; return; }
            copy.Enabled = folder.Enabled = target.Info.Path != null;
            end.Enabled = tree.Enabled = priority.Enabled = ProcessActions.Allowed(target.Info.Key);
        };
    }

    private static void OpenLocation(GpuProcess p)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        info.ArgumentList.Add("/select,");
        info.ArgumentList.Add(p.Info.Path!);
        Process.Start(info)?.Dispose();
    }

    private Preferences CurrentPreferences() => preferences with
    {
        Sensors = sensorSwitch.Checked, History = Windows[window.SelectedIndex], Interval = sampler.Interval
    };

    private void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ShowError(Exception ex)
    {
        if (!IsDisposed) MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async void Change(GpuProcess p, ProcessPriorityClass? priority, bool tree)
    {
        var key = p.Info.Key;
        if (!priority.HasValue && RuleGuard.Critical(p.Info.Path))
        {
            ShowError(new InvalidOperationException($"Windows or its protection needs {p.Info.Name}, so it cannot be ended here."));
            return;
        }
        bool watch = false;
        bool EndIt(string title, string risk, string action)
        {
            var choice = ConfirmDialog.Decide(this, title, risk, "This cannot be undone.", action, new(Option: "Alert me if this program starts again"));
            watch = choice?.Option == true;
            return choice != null;
        }
        bool agreed = priority.HasValue
            ? ConfirmDialog.Ask(this, $"Set {p.Info.Name} to {priority} priority?", "A high priority can make other programs slow or unresponsive. A low one can make this program slow.",
                "Undo by setting the priority back to Normal.", "Set priority")
            : tree ? EndIt($"End {p.Info.Name} and its child processes?", "Unsaved work in all of them is lost, which may include programs you did not expect. New children may survive.", "End tree")
            : EndIt($"End {p.Info.Name} now?", "Unsaved work in it is lost. Ending a Windows or driver helper can freeze the display or other apps. It may simply start again.", "End process");
        if (!agreed) return;
        if (watch) AlertOnStart(p.Info.Name, p.Info.Path);
        try
        {
            await Task.Run(() =>
            {
                if (priority.HasValue) ProcessActions.Priority(key, priority.Value);
                else ProcessActions.End(key, tree);
            });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Inspect(GpuProcess p) => ShowEntry(EntryFor(p.Info.Key) ?? new(p.Info.Key, p.Info.Name) { Gpu = p });

    private async void ExportSnapshot()
    {
        if (snapshot is not { } data || dialogOpen) return;
        using var save = new SaveFileDialog { Title = "Export all adapters and processes, including paths",
            Filter = "CSV (*.csv)|*.csv|JSON (*.json)|*.json", AddExtension = true,
            FileName = $"GPU-{data.Timestamp.LocalDateTime:yyyyMMdd-HHmmss}" };
        dialogOpen = true;
        try
        {
            if (save.ShowDialog(this) == DialogResult.OK)
                await Export.SaveAsync(save.FileName, data, save.FilterIndex == 2);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { dialogOpen = false; }
    }

    private void ApplyPreferences(Preferences next)
    {
        preferences = next;
        if (archive != null) archive.Enabled = next.MapHistory;
        if (!next.LogNetwork && trafficLog != null)
        {
            _ = trafficLog.DisposeAsync();
            trafficLog = null;
        }
        try { settingsFile?.Save(preferences); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Notify(Snapshot data)
    {
        if (!tray.Visible) return;
        string text = string.Join(Environment.NewLine, alerts.Check(data, preferences));
        if (text.Length > 0) openAlerts = false;
        if (text.Length > 0) tray.ShowBalloonTip(5000, "GPU alert", text, ToolTipIcon.Warning);
    }
}

