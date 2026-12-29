using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Settings that already work. Changes apply and save at once.
public sealed partial class Dashboard
{
    private readonly List<RoundButton> themeButtons = [];
    private readonly CheckBox iconSwitch = Switch("Show program icons"), traySwitch = Switch("Minimize to system tray"),
        logSwitch = Switch("Save local network logs (up to 64 MiB)"), mapSwitch = Switch("Record map history (7 days)");
    private bool syncing;

    private static CheckBox Switch(string text) => new() { Text = text, AutoSize = true, ForeColor = Ink, Font = Face(10), Margin = new(2, 4, 22, 4) };

    private Control SettingsScreen()
    {
        var scroll = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        ThemedGrid.DarkScroll(scroll);
        var page = Theme.Layout([-1], 44, 162, 326, 122, 124, 124);
        page.Dock = DockStyle.Top;
        page.Height = LogicalToDeviceUnits(902);
        page.Controls.Add(Label("Settings", 17, true));
        FlowLayoutPanel Section(string title, params float[] rest)
        {
            var card = new Card([-1], [26, -1, .. rest]);
            card.Controls.Add(Label(title, 11, true));
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            card.Controls.Add(flow);
            page.Controls.Add(card);
            return flow;
        }
        var look = Section("Appearance", 40);
        for (int i = 0; i < Theme.Names.Length; i++)
        {
            int style = i;
            var button = new RoundButton(Theme.Names[i], () => palette.SelectedIndex = style) { AutoSize = true };
            themeButtons.Add(button);
            look.Controls.Add(button);
        }
        look.SetFlowBreak(themeButtons[^1], true);
        look.Controls.Add(iconSwitch);
        var note = Label("Icons come from the program files on this PC. Programs without an icon of their own get a plain one. An icon does not prove what a program is.", 9);
        note.ForeColor = Soft;
        look.Parent!.Controls.Add(note);
        page.Controls.Add(UpdatesCard());
        var start = Section("Startup and tray");
        start.Controls.Add(traySwitch);
        start.SetFlowBreak(traySwitch, true);
        start.Controls.Add(new System.Windows.Forms.Label { Text = "Start on", AutoSize = true, ForeColor = Ink, Font = Face(10), Margin = new(2, 7, 8, 0) });
        startList.Anchor = AnchorStyles.Left;
        startList.Width = LogicalToDeviceUnits(150);
        start.Controls.Add(startList);
        var record = Section("Recording");
        record.Controls.Add(logSwitch);
        record.Controls.Add(mapSwitch);
        record.SetFlowBreak(mapSwitch, true);
        record.Controls.Add(new RoundButton("Open network logs", OpenLogs) { AutoSize = true });
        var app = Section("Layouts and app");
        AddLayoutChoices(app);
        app.SetFlowBreak(app.Controls[^1], true);
        if (!Installation.RunsFromTarget) app.Controls.Add(new RoundButton(Installation.Installed ? "Replace the installed copy…" : "Install in Program Files…", InstallApp) { AutoSize = true });
        else app.Controls.Add(new RoundButton("Uninstall…", () => { if (AskUninstall() == 0) Close(); }) { AutoSize = true });
        app.Controls.Add(new RoundButton("Counter diagnostics", ShowDiagnostics) { AutoSize = true });
        iconSwitch.CheckedChanged += (_, _) => { if (Save(preferences with { ShowIcons = iconSwitch.Checked })) ApplyIcons(); };
        traySwitch.CheckedChanged += (_, _) => Save(preferences with { TrayOnMinimize = traySwitch.Checked });
        logSwitch.CheckedChanged += (_, _) => Save(preferences with { LogNetwork = logSwitch.Checked });
        startList.SelectedIndexChanged += (_, _) => Save(preferences with { StartOnCompare = startList.SelectedIndex == 1 });
        mapSwitch.CheckedChanged += (_, _) => Save(preferences with { MapHistory = mapSwitch.Checked });
        scroll.Controls.Add(page);
        return scroll;
    }

    private bool Save(Preferences next)
    {
        if (syncing) return false;
        preferences = next;
        ApplyPreferences(CurrentPreferences());
        return true;
    }

    private void SyncSettings()
    {
        syncing = true;
        iconSwitch.Checked = preferences.ShowIcons;
        traySwitch.Checked = preferences.TrayOnMinimize;
        logSwitch.Checked = preferences.LogNetwork;
        mapSwitch.Checked = preferences.MapHistory;
        startList.SelectedIndex = preferences.StartOnCompare ? 1 : 0;
        syncing = false;
        showUpdate();
    }

    private void ShowTheme()
    {
        for (int i = 0; i < themeButtons.Count; i++) themeButtons[i].Active = i == Theme.Style;
    }

    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(TrafficLog.Folder);
            Process.Start(new ProcessStartInfo(TrafficLog.Folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ApplyIcons()
    {
        Theme.ShowIcons = preferences.ShowIcons;
        static void Update(Control control)
        {
            if (control is ProcessTable processes) processes.ApplyIcons();
            else if (control is Ranking ranking) ranking.ApplyIcons();
            foreach (Control child in control.Controls) Update(child);
        }
        Update(this);
        foreach (var other in OwnedForms) Update(other);
        selectedHead!.ColumnStyles[0].Width = Theme.ShowIcons ? LogicalToDeviceUnits(28) : 0;
        if (suggestions != null) ShowSuggestions();
    }
}
