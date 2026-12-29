using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Monitor: totals, suggested actions, the live process list and the selected process.
public sealed partial class Dashboard
{
    private sealed record Suggestion(string Tag, int Pid, string Name, string? Path, ProcessKey Key, string Reason, string? Address = null);
    private readonly Label suggestionTitle = Label("Suggested actions", 11, true);
    private readonly System.Windows.Forms.Panel suggestionRows = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    private TableLayoutPanel? monitorPage;
    private Suggestion[]? suggestions;
    private Suggestion[] activityLeads = [];
    private (long Alerts, int Reviews) countedLeads;
    private IconBox? selectedIcon;
    private TableLayoutPanel? selectedHead;
    private readonly List<(Control Control, Func<GpuProcess, bool> Allowed)> selectedActions = [];
    private readonly ComboBox priorityChoice = Combo("Set priority", "Set priority…", "Idle", "BelowNormal", "Normal", "AboveNormal", "High");
    private readonly RoundButton columnsButton = new("Columns…");
    private const int SideWidth = 296;

    private Control MonitorScreen()
    {
        var page = monitorPage = Theme.Layout([-1], 44, 66, 76, -1);
        page.Controls.Add(Label("Monitor", 17, true));
        page.SizeChanged += (_, _) => SizeSuggestions();
        var cards = Theme.Layout([-1, -1, -1, -1], -1);
        foreach (var card in new[] { gpu, dedicated, shared, traffic })
        {
            card.Margin = new(card == gpu ? 0 : 5, 0, card == traffic ? 0 : 5, 10);
            cards.Controls.Add(card);
        }
        page.Controls.Add(cards);
        var lead = new Card([-1], 24, -1);
        lead.Controls.Add(suggestionTitle);
        ThemedGrid.DarkScroll(suggestionRows);
        lead.Controls.Add(suggestionRows);
        page.Controls.Add(lead);

        var section = new Card([-1], 26, 40, 118, -1, 22) { Margin = Padding.Empty };
        section.Controls.Add(count, 0, 0);
        var tools = Theme.Layout([-1, 172, 124, 96, 92, 98], -1);
        search.AccessibleName = "Search processes";
        search.PlaceholderText = "Name, PID, IP, DNS or engine";
        search.Margin = new(0, 4, 6, 4);
        tools.Controls.Add(search);
        tools.Controls.Add(filter);
        tools.Controls.Add(mode);
        tools.Controls.Add(window);
        sensorSwitch.Margin = new(8, 0, 0, 0);
        tools.Controls.Add(sensorSwitch);
        columnsButton.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        columnsButton.Height = 30;
        columnsButton.Margin = Padding.Empty;
        columnsButton.Click += (_, _) => ChooseColumns();
        tools.Controls.Add(columnsButton);
        section.Controls.Add(tools, 0, 1);

        var charts = Theme.Layout([-1, SideWidth], -1);
        var plot = Theme.Layout([-1], 20, -1);
        var legend = Theme.Layout([150, -1], -1);
        legend.Controls.Add(seriesA);
        legend.Controls.Add(seriesB);
        plot.Controls.Add(legend);
        plot.Controls.Add(chart);
        charts.Controls.Add(plot);
        var readings = Theme.Layout([-1], 20, -1);
        readings.Margin = new(12, 0, 0, 0);
        engineTitle.ForeColor = Soft;
        ThemedGrid.DarkScroll(engines);
        engines.Margin = new(0, 2, 0, 4);
        readings.Controls.Add(engineTitle);
        readings.Controls.Add(engines);
        charts.Controls.Add(readings);
        section.Controls.Add(charts, 0, 2);

        var body = Theme.Layout([-1, SideWidth], -1);
        // Short windows give the chart's room to the list and the process actions.
        section.SizeChanged += (_, _) =>
        {
            int room = section.Height * 96 / DeviceDpi, height = room < 430 ? 0 : room < 620 ? 118 : 160;
            charts.Visible = height > 0;
            section.RowStyles[2].Height = LogicalToDeviceUnits(height);
        };
        table.Narrow = true;
        table.Columns[0].FillWeight = 40;
        table.Columns[0].HeaderText = "Name";
        table.Columns[4].HeaderText = "Memory";
        table.Columns[4].ToolTipText = "Dedicated GPU memory";
        table.IconLoaded += () => { selectedIcon?.Invalidate(); suggestionRows.Invalidate(true); };
        body.Controls.Add(table);
        body.Controls.Add(SelectedPanel());
        section.Controls.Add(body, 0, 3);
        var hint = Label("Double-click a process to open its activity. Double-click its Down or Up value to open its connections.", 9);
        hint.ForeColor = Soft;
        section.Controls.Add(hint, 0, 4);
        page.Controls.Add(section);
        return page;
    }

    private Control SelectedPanel()
    {
        var side = new Card([-1], 28, 20, 20, 56, -1) { BackColor = Raised, Margin = new(12, 0, 0, 0), Padding = new(12, 8, 8, 6), AccessibleName = "Selected process" };
        selectedHead = Theme.Layout([28, -1], -1);
        selectedHead.Controls.Add(selectedIcon = new IconBox(table.IconFor));
        selectedHead.Controls.Add(name);
        side.Controls.Add(selectedHead);
        identity.ForeColor = path.ForeColor = status.ForeColor = Soft;
        path.TextAlign = ContentAlignment.MiddleLeft;
        details.TextAlign = ContentAlignment.TopLeft;
        side.Controls.Add(identity);
        side.Controls.Add(path);
        side.Controls.Add(details);
        // Room for the vertical scrollbar is always kept, so a horizontal one is never needed.
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty,
            Padding = new(0, 0, SystemInformation.VerticalScrollBarWidth, 0) };
        ThemedGrid.DarkScroll(flow);
        void Add(string text, Action<GpuProcess> run, Func<GpuProcess, bool>? allowed = null, ButtonLook look = ButtonLook.Normal)
        {
            var button = new RoundButton(text, () =>
            {
                try { if (table.Selected is { } p) run(p); }
                catch (Exception ex) { ShowError(ex); }
            }, look) { AutoSize = true, Enabled = false };
            flow.Controls.Add(button);
            selectedActions.Add((button, allowed ?? (_ => true)));
        }
        static bool Known(GpuProcess p) => p.Info.Path != null;
        static bool Safe(GpuProcess p) => ProcessActions.Allowed(p.Info.Key);
        Add("All details", Inspect);
        Add("Activity", p => OpenBehavior(p.Info.Key));
        Add("Connections", p => ShowPeers($"pid:{p.Info.Key.Pid}"));
        Add("Show on map", p => ShowMap(p.Info.Key));
        Add("Alert me…", p => NewAlert(AlertKind.Connects, p.Info.Path ?? p.Info.Name));
        Add("Copy PID", p => Clipboard.SetText(p.Info.Key.Pid.ToString()));
        Add("Copy path", p => Clipboard.SetText(p.Info.Path!), Known);
        Add("Open location", OpenLocation, Known);
        priorityChoice.Anchor = AnchorStyles.None;
        priorityChoice.Width = 132;
        priorityChoice.Margin = new(0, 1, 6, 5);
        priorityChoice.Font = Face(9.5f);
        priorityChoice.SelectionChangeCommitted += (_, _) =>
        {
            int pick = priorityChoice.SelectedIndex;
            var p = table.Selected;
            priorityChoice.SelectedIndex = 0;
            if (pick > 0 && p != null) Change(p, Enum.Parse<ProcessPriorityClass>(priorityChoice.Items[pick]!.ToString()!), false);
        };
        flow.Controls.Add(priorityChoice);
        selectedActions.Add((priorityChoice, Safe));
        Add("End process…", p => Change(p, null, false), Safe, ButtonLook.Danger);
        Add("End tree…", p => Change(p, null, true), Safe, ButtonLook.Danger);
        Add("Block network…", p => BlockNetwork(p.Info.Name, p.Info.Path), p => Blockable(p.Info.Path), ButtonLook.Danger);
        side.Controls.Add(flow);
        return side;
    }

    private void ShowSelected(GpuProcess? p)
    {
        selectedIcon!.File = p?.Info.Path;
        details.Text = p == null ? "" : $"GPU {Rate(p.Utilization)}\nMemory {Memory(p.Dedicated)}, shared {Memory(p.Shared)}\n" +
            $"Down {ProcessTable.Speed(p.DownloadBps)}, up {ProcessTable.Speed(p.UploadBps)}";
        foreach (var (control, allowed) in selectedActions)
        {
            bool on = p != null && allowed(p);
            if (control.Enabled != on) control.Enabled = on;
        }
    }

    private void UpdateSuggestions(Snapshot data)
    {
        // Only high-severity activity belongs here. Everything else stays on the activity screen.
        if (behavior is { } monitor && (monitor.AlertCount, reviews.Version) is var counted && counted != countedLeads)
        {
            countedLeads = counted;
            activityLeads = monitor.SnapshotEvents().Where(e => e.Severity == "High" && e.Key.Verified && reviews.State(e) == AlertState.ToReview)
                .DistinctBy(e => (e.Key, e.Reason))
                .Select(e => new Suggestion("Activity", e.Pid, e.Process, null, e.Key, e.Reason ?? e.Operation, EventGroup.Address(e))).ToArray();
        }
        var known = data.Adapters.SelectMany(a => a.Processes).Select(p => p.Info).Concat(data.Network.Select(p => p.Info))
            .Concat(data.Ram?.Processes.Select(p => new ProcessInfo(p.Key, p.Name, p.Path)) ?? [])
            .GroupBy(p => p.Key.Pid).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Path != null).First());
        var next = findings.GroupBy(f => f.Pid).Select(g =>
        {
            var f = g.First();
            var info = known.GetValueOrDefault(f.Pid);
            return new Suggestion("Program", f.Pid, f.Name, info?.Path, info?.Key ?? new(f.Pid, null), string.Join(" • ", g.Select(x => x.Reason).Distinct()));
        }).Concat(activityLeads.Where(a => known.GetValueOrDefault(a.Pid)?.Key == a.Key).Select(a => a with { Path = known[a.Pid].Path })).ToArray();
        if (suggestions != null && next.SequenceEqual(suggestions)) return;
        suggestions = next;
        ShowSuggestions();
    }

    private void ShowSuggestions()
    {
        var items = suggestions ?? [];
        int Px(int n) => LogicalToDeviceUnits(n);
        suggestionTitle.Text = items.Length == 0 ? "Suggested actions" : $"Suggested actions ({items.Length})";
        suggestionRows.SuspendLayout();
        foreach (var old in suggestionRows.Controls.Cast<Control>().ToArray()) old.Dispose();
        if (items.Length == 0)
        {
            var none = Label("Nothing stands out right now. This does not prove that the PC is clean.", 9.5f);
            none.ForeColor = Soft;
            none.Dock = DockStyle.Top;
            none.Height = Px(24);
            suggestionRows.Controls.Add(none);
        }
        // Docked rows stack from the last one added.
        foreach (var item in items.Reverse()) suggestionRows.Controls.Add(SuggestionRow(item));
        suggestionRows.ResumeLayout(true);
        SizeSuggestions();
    }

    // Low windows show one suggestion at a time and scroll to the others.
    private void SizeSuggestions()
    {
        int items = suggestions?.Length ?? 0, room = monitorPage!.Height * 96 / DeviceDpi;
        float height = LogicalToDeviceUnits(items == 0 ? 76 : 52 + 38 * Math.Min(room < 600 ? 1 : room < 700 ? 2 : 3, items));
        if (monitorPage.RowStyles[2].Height != height) monitorPage.RowStyles[2].Height = height;
    }

    private Control SuggestionRow(Suggestion item)
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        var row = new TableLayoutPanel { Dock = DockStyle.Top, Height = Px(38), ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        row.ColumnStyles.Add(new(SizeType.Absolute, Px(74)));
        row.ColumnStyles.Add(new(SizeType.Absolute, ShowIcons ? Px(26) : 0));
        row.ColumnStyles.Add(new(SizeType.Percent, 32));
        row.ColumnStyles.Add(new(SizeType.Percent, 68));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        row.RowStyles.Add(new(SizeType.Percent, 100));
        var tag = Label(item.Tag, 9, true);
        tag.ForeColor = Orange;
        row.Controls.Add(tag);
        row.Controls.Add(new IconBox(table.IconFor) { File = item.Path });
        var program = Label(item.Name, 10, true);
        row.Controls.Add(program);
        var why = Label(item.Reason.TrimEnd('.') + ". A lead, not proof.", 9);
        why.ForeColor = Soft;
        row.Controls.Add(why);
        hints.SetToolTip(program, $"{item.Name}, PID {item.Pid}\n{item.Path ?? "Path unavailable"}");
        hints.SetToolTip(why, why.Text);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
        void Add(string text, Action click, bool enabled = true, ButtonLook look = ButtonLook.Normal) =>
            buttons.Controls.Add(new RoundButton(text, click, look) { AutoSize = true, Enabled = enabled, Margin = new(Px(6), Px(3), 0, 0) });
        if (item.Address is { } address) Add("Block this IP…", () => BlockAddress(System.Net.IPAddress.Parse(address), item.Key, item.Name), true, ButtonLook.Danger);
        else Add("Block network…", () => BlockNetwork(item.Name, item.Path), Blockable(item.Path), ButtonLook.Danger);
        Add("End process…", () => Change(new GpuProcess(new(item.Key, item.Name, item.Path), null, null, []), null, false),
            ProcessActions.Allowed(item.Key), ButtonLook.Danger);
        bool watched = AlertsOn(item.Name, item.Path);
        Add(watched ? "Alert is on" : "Alert only", () => AlertOnly(item.Name, item.Path), !watched);
        hints.SetToolTip(buttons.Controls[^1], "Tells you when this program connects to the network. It blocks nothing. Change it under Rules.");
        Add("Investigate", () => OpenBehavior(item.Key), true, ButtonLook.Primary);
        row.Controls.Add(buttons);
        return row;
    }

    private void ShowColumnChoice() => table.HideColumns(ProcessTable.Optional
        .Where((_, i) => (preferences.MonitorColumns & 1 << i) == 0).Sum(o => 1 << o.Column));

    private void ChooseColumns()
    {
        var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), ShowCheckMargin = true, ShowImageMargin = false };
        for (int i = 0; i < ProcessTable.Optional.Length; i++)
        {
            int bit = 1 << i;
            menu.Items.Add(new ToolStripMenuItem(ProcessTable.Optional[i].Name, null, (_, _) =>
            {
                ApplyPreferences(CurrentPreferences() with { MonitorColumns = preferences.MonitorColumns ^ bit });
                ShowColumnChoice();
            }) { Checked = (preferences.MonitorColumns & bit) != 0 });
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(columnsButton, new Point(0, columnsButton.Height));
    }
}
