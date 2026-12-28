using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// The new window: one left menu, one screen at a time. It shares sampling, history, alerts and
// process actions with the classic window, which stays available with --classic for now.
public sealed partial class Dashboard
{
    internal static readonly string[] ScreenNames = ["Monitor", "Activity & evidence", "Connections", "Compare", "Scan & update", "Rules", "Settings"];
    private readonly Dictionary<string, (Control Page, RoundButton Button)> screens = [];
    private readonly System.Windows.Forms.Panel host = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly RoundButton pauseLive = new("Live · Pause"), access = new("");
    private readonly MetricCard traffic = new("Network", Blue) { Compact = true };
    internal string CurrentScreen { get; private set; } = "";

    private void BuildModern()
    {
        MinimumSize = new(1100, 700);
        ClientSize = new(1340, 930);
        var root = Theme.Layout([200, -1], -1);
        var menu = Theme.Layout([-1], [52, .. ScreenNames.Select(_ => 41f), -1]);
        menu.BackColor = Theme.Panel;
        menu.Padding = new(12, 4, 12, 8);
        menu.Controls.Add(Label("GPU Monitor", 12, true));
        root.Controls.Add(menu);
        var main = Theme.Layout([-1], 50, -1, 44, 26);
        main.Padding = new(18, 8, 18, 4);
        root.Controls.Add(main);

        var bar = Theme.Layout([-1, 122, 92, 134, 292], -1);
        bar.Controls.Add(devices);
        devices.Anchor = AnchorStyles.Left;
        bar.SizeChanged += (_, _) => devices.Width = Math.Max(80, Math.Min(bar.Width - bar.GetColumnWidths().Skip(1).Sum() - LogicalToDeviceUnits(12), LogicalToDeviceUnits(360)));
        void Top(RoundButton button, Action click)
        {
            button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            button.Height = 32;
            button.Margin = new(4, 0, 4, 0);
            button.Click += (_, _) => click();
            bar.Controls.Add(button);
        }
        Top(pauseLive, Toggle);
        bar.Controls.Add(interval);
        Top(new RoundButton("Export snapshot"), ExportSnapshot);
        bool elevated = Environment.IsPrivilegedProcess;
        access.Text = elevated ? "Administrator access" : "Standard access · Restart as administrator";
        access.Enabled = !elevated;
        Top(access, EnableRates);
        main.Controls.Add(bar);
        main.Controls.Add(host);
        var world = new RoundButton("World map (opens in its own window for now)", () => ShowMap(table.Selected?.Info.Key is { Verified: true } key ? key : null),
            ButtonLook.Navigation) { Dock = DockStyle.Fill, Margin = new(0, 4, 0, 4) };
        main.Controls.Add(world);
        main.Controls.Add(status);

        Control[] pages = [MonitorScreen(),
            LaterScreen("Activity & evidence", "This screen joins the window in the next stage. Until then it opens in its own window.",
                ("Open Activity & evidence", () => OpenBehavior(null))),
            LaterScreen("Connections", "This screen joins the window in the next stage. Until then it opens in its own window.",
                ("Open Connections", () => ShowPeers(""))),
            LaterScreen("Compare", "This screen joins the window in the next stage. Until then it opens in its own window.",
                ("Open Compare", ShowCompare)),
            LaterScreen("Scan & update", "The new layout comes in a later stage. The current scan and update tools open in their own window.",
                ("Open scan and update tools", ShowSecurity)),
            LaterScreen("Rules", "Firewall and alert rules come in later stages. These settings already work. Monitoring settings are inside the activity window.",
                ("Usage alert limits…", UsageLimits), ("Open activity window", () => OpenBehavior(null))),
            SettingsScreen()];
        for (int i = 0; i < pages.Length; i++)
        {
            string name = ScreenNames[i];
            var button = new RoundButton(name, () => ShowScreen(name), ButtonLook.Navigation) { Dock = DockStyle.Fill, Margin = new(0, 0, 0, 7) };
            menu.Controls.Add(button);
            pages[i].Visible = false;
            pages[i].AccessibleName = name;
            host.Controls.Add(pages[i]);
            screens[name] = (pages[i], button);
        }
        Controls.Add(root);
        ShowScreen("Monitor");
        Load += (_, _) =>
        {
            var area = System.Windows.Forms.Screen.FromControl(this).WorkingArea;
            if (!ShowInTaskbar || Width <= area.Width && Height <= area.Height) return;
            Size = new(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            Location = new(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        };
        SizeChanged += (_, _) => PlotHistory();
    }

    // Saved choices are read after the controls exist.
    private void ReadyModern()
    {
        ShowColumnChoice();
        ApplyIcons();
        SyncSettings();
        ShowTheme();
    }

    internal void ShowScreen(string name)
    {
        if (CurrentScreen == name) return;
        CurrentScreen = name;
        host.SuspendLayout();
        foreach (var (key, (page, button)) in screens)
        {
            page.Visible = key == name;
            button.Active = key == name;
        }
        host.ResumeLayout(true);
        if (name == "Monitor") PlotHistory();
    }

    private void ShowPaused()
    {
        pauseLive.Text = sampler.Paused ? "Paused · Resume" : "Live · Pause";
        if (modern) hints.SetToolTip(pauseLive, sampler.Paused ? "Readings are paused. Activity events are still recorded." : "Pause the readings");
    }

    private void ShowTraffic()
    {
        if (!modern || snapshot == null) return;
        var measured = snapshot.Network.Where(p => p.DownloadBps.HasValue && p.UploadBps.HasValue).ToArray();
        if (measured.Length == 0) traffic.ShowValue("—", Environment.IsPrivilegedProcess ? "Not available" : "Needs administrator access", null);
        else
        {
            double down = measured.Sum(p => p.DownloadBps!.Value), up = measured.Sum(p => p.UploadBps!.Value);
            traffic.ShowValue(ProcessTable.Speed(down + up), $"↓ {ProcessTable.Speed(down)}   ↑ {ProcessTable.Speed(up)}", null);
            hints.SetToolTip(traffic, $"Down {ProcessTable.Speed(down)}\nUp {ProcessTable.Speed(up)}");
        }
    }

    private static Control LaterScreen(string title, string text, params (string Name, Action Open)[] actions)
    {
        var page = Theme.Layout([-1], 44, 110, -1);
        page.Controls.Add(Label(title, 17, true));
        var card = new Card([-1], -1, 40);
        var note = Label(text, 10);
        note.ForeColor = Soft;
        card.Controls.Add(note);
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        foreach (var (name, open) in actions) flow.Controls.Add(new RoundButton(name, open) { AutoSize = true });
        card.Controls.Add(flow);
        page.Controls.Add(card);
        return page;
    }

    private void UsageLimits()
    {
        using var form = Dialog("Usage alert limits", 440, 210);
        var layout = Theme.Layout([-1, 100], 40, 42, 42, -1, 40);
        var head = Label("Alert when usage passes a limit (0 is off)", 11, true);
        layout.Controls.Add(head);
        layout.SetColumnSpan(head, 2);
        NumericUpDown Field(string caption, int value)
        {
            layout.Controls.Add(Label(caption));
            var field = new NumericUpDown { Value = value, Maximum = 100, ForeColor = Ink, BackColor = Raised,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = caption };
            layout.Controls.Add(field);
            return field;
        }
        var load = Field("GPU use (%)", preferences.GpuThreshold);
        var memory = Field("Dedicated memory used (%)", preferences.MemoryThreshold);
        var save = new RoundButton("Save", look: ButtonLook.Primary) { Dock = DockStyle.Fill, DialogResult = DialogResult.OK };
        layout.Controls.Add(save, 1, 4);
        form.Controls.Add(layout);
        form.AcceptButton = save;
        if (form.ShowDialog(this) == DialogResult.OK)
            ApplyPreferences(CurrentPreferences() with { GpuThreshold = (int)load.Value, MemoryThreshold = (int)memory.Value });
    }
}
