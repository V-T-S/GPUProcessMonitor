using System.Net;
using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// What the fold-out map needs from the window around it.
internal sealed record MapLinks(Action Close, Action<ProcessKey> Activity, Action<IPAddress> Ping, Func<HashSet<(ProcessKey Key, string Ip)>> Alerts,
    Action<IPAddress, ProcessKey, string> AlertRule, Action<IPAddress, ProcessKey, string> Block);

// The map below the screens: everyday controls in one row, the rest in tabs beside the map.
internal sealed partial class TrafficMap
{
    private readonly MapLinks links;
    private CheckBox livePing=null!;
    private (ProcessKey Key, string Name)? follow, pinned;
    private bool showAll;
    private TableLayoutPanel fold = null!, side = null!, historyPage = null!;
    private RoundButton projection = null!, motion = null!, scopeButton = null!, liveButton = null!, closeButton = null!, details = null!, traceChosen = null!;
    private readonly Label scopeText = Theme.Label("", 11, true), placeText = Theme.Label("", 10, true), dnsText = Theme.Label("", 9),
        noConnections = Theme.Label("", 9.5f), noHistory = Theme.Label("", 9.5f), noRoute = Theme.Label("", 9.5f);
    private readonly List<(RoundButton Tab, Control Page)> tabs = [];
    private readonly List<(Control Button, Func<Link, bool> Allowed)> chosenActions = [];
    private readonly ThemedGrid cards = List("Connections on the map"), past = List("Map history"), hops = List("Route steps");
    private Link? chosen;
    private bool fillingCards;
    private HashSet<(ProcessKey Key, string Ip)> alerts = [];
    private (PathView Path, RouteHop? Hop)[] steps = [];
    private const int SideWidth = 376;

    private static ThemedGrid List(string name) => new()
    {
        Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None, BackgroundColor = Theme.Panel, GridColor = Raised,
        EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = 26, AccessibleName = name, Margin = Padding.Empty, Font = Face(9.5f),
        DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Theme.Selected, SelectionForeColor = Ink },
        ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Soft, SelectionBackColor = Theme.Panel, SelectionForeColor = Soft }
    };

    private static void AddColumns(ThemedGrid list, params (string Title, float Share)[] columns)
    {
        foreach (var (title, share) in columns)
            list.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, FillWeight = share, MinimumWidth = 30, SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    // A list and the text that takes its place while it is empty.
    private static Control Swap(ThemedGrid list, Label nothing)
    {
        var box = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        nothing.ForeColor = Soft;
        nothing.TextAlign = ContentAlignment.TopLeft;
        nothing.Padding = new(2, 8, 2, 0);
        nothing.Visible = false;
        box.Controls.Add(list);
        box.Controls.Add(nothing);
        return box;
    }

    private static void ShowNothing(ThemedGrid list, Label nothing, string? text)
    {
        nothing.Text = text ?? "";
        nothing.Visible = text != null;
        list.Visible = text == null;
    }

    private static RoundButton Fit(Button button, int gap = 6)
    {
        button.Dock = DockStyle.None;
        button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        button.Height = 30;
        button.Margin = new(gap, 0, 0, 0);
        return (RoundButton)button;
    }

    private static Label Note(string text) { var note = Theme.Label(text, 8.5f); note.ForeColor = Soft; return note; }
    private static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new(0, 3, 0, 0) };
    private static RoundButton Auto(Button button) { button.Dock = DockStyle.None; button.AutoSize = true; return (RoundButton)button; }

    private void BuildFold(MapLinks window)
    {
        Text = "World map";
        AccessibleName = "World map";
        BackColor = Background;
        ForeColor = Ink;
        Font = Face(10);
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        canvas.AccessibleName = "World map";
        canvas.Picked += SelectCountry;

        fold = new Card([-1], 38, 38, 0, -1) { Margin = Padding.Empty, Padding = new(14, 6, 14, 8), AccessibleName = "World map panel" };
        var head = Theme.Layout([140, -1, 152, 0, 100, 96], -1);
        head.Controls.Add(closeButton = Fit(new RoundButton("▾ World map", () => { screen?.Close(); window.Close(); }), 0), 0, 0);
        scopeText.Margin = new(12, 0, 0, 0);
        head.Controls.Add(scopeText, 1, 0);
        head.Controls.Add(scopeButton = Fit(new RoundButton("Show all processes", FlipScope)), 2, 0);
        head.Controls.Add(liveButton = Fit(new RoundButton("Back to live", () => period.SelectedIndex = 0)), 3, 0);
        head.Controls.Add(details = Fit(new RoundButton("Hide details", () => ShowDetails(!side.Visible))), 4, 0);
        head.Controls.Add(Fit(expand), 5, 0);
        expand.Click += (_, _) => FlipFullScreen();
        fold.Controls.Add(head, 0, 0);

        var tools = Theme.Layout([-1, 88, 40, 52, 40, 74, 122], -1);
        search.AccessibleName = "Search the map";
        search.BorderStyle = BorderStyle.FixedSingle;
        search.Margin = Padding.Empty;
        tools.Controls.Add(search);
        tools.Controls.Add(projection = Fit(new RoundButton("3D globe", () => ToggleGlobe())));
        projection.AccessibleName = "Map projection";
        tools.Controls.Add(Fit(new RoundButton("−", () => canvas.ZoomBy(.8f)) { AccessibleName = "Zoom out" }));
        var zoom = Theme.Label("100%", 10, true);
        zoom.TextAlign = ContentAlignment.MiddleCenter;
        canvas.ZoomChanged += scale => zoom.Text = $"{scale * 100:0}%";
        tools.Controls.Add(zoom);
        tools.Controls.Add(Fit(new RoundButton("+", () => canvas.ZoomBy(1.25f)) { AccessibleName = "Zoom in" }, 0));
        tools.Controls.Add(Fit(new RoundButton("Fit map", canvas.ResetView)));
        motion = Fit(new RoundButton("Pause motion"));
        motion.Click += (_, _) => ToggleMotion(motion);
        tools.Controls.Add(motion);
        fold.Controls.Add(tools, 0, 1);

        var globe = Row();
        globe.Controls.Add(Auto(new RoundButton("Turn left", () => canvas.Turn(-30))));
        globe.Controls.Add(Auto(new RoundButton("Turn right", () => canvas.Turn(30))));
        globe.Controls.Add(Auto(rotation));
        globe.Controls.Add(Auto(rotationOptions));
        SetupRotationOptions();
        fold.Controls.Add(globe, 0, 2);

        var body = Theme.Layout([-1, SideWidth], -1);
        var left = Theme.Layout([-1], -1, 24, 18);
        left.Controls.Add(canvas);
        var legend = Theme.Layout([102, 84, -1], -1);
        var down = Theme.Label("●  Download", 9.5f);
        down.ForeColor = Mint;
        var up = Theme.Label("●  Upload", 9.5f);
        up.ForeColor = Orange;
        legend.Controls.Add(down);
        legend.Controls.Add(up);
        status.ForeColor = Soft;
        legend.Controls.Add(status);
        left.Controls.Add(legend);
        left.Controls.Add(Note("Countries are estimates, looked up on this PC without sending addresses anywhere. Map data: Natural Earth, sapics."));
        body.Controls.Add(left);
        side = new Card([-1], 36, -1) { BackColor = Raised, Margin = new(12, 0, 0, 0), Padding = new(10, 6, 10, 6), AccessibleName = "Map details" };
        var choices = Theme.Layout([-1, -1, -1], -1);
        side.Controls.Add(choices);
        var pages = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        side.Controls.Add(pages);
        foreach (var (title, page) in new[] { ("Connections", ConnectionsTab(window)), ("History", HistoryTab()), ("Routes", RoutesTab()) })
        {
            int index = tabs.Count;
            var tab = Fit(new RoundButton(title, () => ShowTab(index)), index == 0 ? 0 : 6);
            tab.AccessibleName = title + " tab";
            choices.Controls.Add(tab);
            page.Visible = false;
            pages.Controls.Add(page);
            tabs.Add((tab, page));
        }
        body.Controls.Add(side);
        fold.Controls.Add(body, 0, 3);
        Controls.Add(fold);
        // Sizes set from here on are already in device pixels.
        PerformAutoScale();

        canvas.Interacting += () => Rotate(false);
        rotation.Click += (_, _) =>
        {
            if (rotating) { Rotate(false); return; }
            if (!canvas.Motion) ToggleMotion(motion);
            if (country != null) SelectCountry(null);
            canvas.OrbitStart();
            Rotate(true);
        };
        resumeMotion = motion.PerformClick;
        ReadView = () => canvas.ReadView() with { Rotating = rotating, LapSeconds = lapSeconds, Westward = westward, StartMode = startMode, SpinOnExpand = spinOnExpand };
        RestoreView = v =>
        {
            ApplyView(v, projection, motion);
            fold.RowStyles[2].Height = v.Globe ? LogicalToDeviceUnits(36) : 0;
            globe.Visible = v.Globe;
        };
        clearTrace.Visible = false;
        SetTraceVisibility(false);
        SetupAutoTrace();
        refreshDetails = ShowRoute;
        WireHistory();
        RestoreView(new());
        ShowTab(0);
        ShowPlace();
        ShowScope();
    }

    private Control ConnectionsTab(MapLinks window)
    {
        var page = Theme.Layout([-1], 32, -1, 22, 70);
        var head = Theme.Layout([-1, 108, 96], -1);
        head.Controls.Add(placeText, 0, 0);
        countryButton.Click += (_, _) => SelectCountry(null);
        head.Controls.Add(Fit(countryButton), 1, 0);
        countryButton.Height = 26;
        var latency = livePing = LiveLatency.Shared.Toggle(cards);
        // A flat box looks ticked in some themes while it is off.
        latency.FlatStyle = FlatStyle.Standard;
        latency.Margin = new(8, 0, 0, 0);
        latency.CheckedChanged += (_, _) => cards.Invalidate();
        head.Controls.Add(latency, 2, 0);
        page.Controls.Add(head);
        AddColumns(cards, ("Connection", 100));
        cards.ColumnHeadersVisible = false;
        cards.RowTemplate.Height = LogicalToDeviceUnits(56);
        cards.CellValueNeeded += (_, e) => e.Value = e.RowIndex < rows.Length ? Describe(rows[e.RowIndex]) : null;
        cards.CellPainting += PaintCard;
        void Choose()
        {
            if (fillingCards || cards.CurrentCell is not { } cell || cell.RowIndex >= rows.Length) return;
            chosen = rows[cell.RowIndex];
            ShowChosen();
        }
        cards.SelectionChanged += (_, _) => Choose();
        cards.CurrentCellChanged += (_, _) => Choose();
        cards.VisibleChanged += (_, _) => { if (cards.Visible) ShowConnections(); };
        cards.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < rows.Length && rows[e.RowIndex].Key.Verified) Pin(rows[e.RowIndex].Key, rows[e.RowIndex].Name); };
        ConnectionDiagnostics.Attach(cards, i => i < rows.Length ? rows[i].Ip.Ip : null, ip => StartTrace(ip, true), (ip, route) =>
        {
            if (route) StartTrace(ip, canvas.Globe);
            else { screen?.Close(); window.Ping(ip); }
        });
        page.Controls.Add(Swap(cards, noConnections));
        dnsText.ForeColor = Soft;
        page.Controls.Add(dnsText);
        var actions = Row();
        void Add(string text, Action<Link> run, Func<Link, bool> allowed, ButtonLook look = ButtonLook.Normal)
        {
            var button = Auto(new RoundButton(text, () => { if (chosen is { } link) run(link); }, look));
            button.Margin = new(0, 0, 5, 4);
            actions.Controls.Add(button);
            chosenActions.Add((button, allowed));
        }
        static bool Reachable(Link link) => LiveLatency.Unicast(link.Ip.Ip, out _);
        void WithIp(Link link, Action<IPAddress> run) { if (LiveLatency.Unicast(link.Ip.Ip, out var ip)) run(ip); }
        Add("Activity", link => { screen?.Close(); window.Activity(link.Key); }, _ => true, ButtonLook.Primary);
        Add("Trace route", link => WithIp(link, ip => StartTrace(ip, canvas.Globe)), Reachable);
        Add("Ping", link => WithIp(link, ip => { screen?.Close(); window.Ping(ip); }), Reachable);
        Add("Copy IP", link => Ranking.Copy(link.Ip.Ip), _ => true);
        Add("Alert on this IP", link => WithIp(link, ip => { screen?.Close(); window.AlertRule(ip, link.Key, link.Name); }), Reachable);
        Add("Block this IP…", link => WithIp(link, ip => { screen?.Close(); window.Block(ip, link.Key, link.Name); }), Reachable, ButtonLook.Danger);
        page.Controls.Add(actions);
        return page;
    }

    private Control HistoryTab()
    {
        historyPage = Theme.Layout([-1], 36, 0, 0, 22, -1, 34);
        var choose = Theme.Layout([-1, -1], -1);
        choose.Controls.Add(period, 0, 0);
        choose.Controls.Add(grouping, 1, 0);
        historyPage.Controls.Add(choose, 0, 0);
        var run = Theme.Layout([78, 64, 70, 80, -1], -1);
        run.Controls.Add(Fit(play, 0), 0, 0);
        play.AccessibleName = "Replay history";
        run.Controls.Add(speed, 1, 0);
        speed.Margin = new(6, 0, 0, 0);
        run.Controls.Add(Fit(summary), 2, 0);
        run.Controls.Add(Fit(reload), 3, 0);
        historyPage.Controls.Add(run, 0, 1);
        timeline.Margin = new(0, 6, 0, 0);
        historyPage.Controls.Add(timeline, 0, 2);
        historyPage.Controls.Add(timeText, 0, 3);
        AddColumns(past, ("Process", 190), ("Down", 78), ("Up", 78));
        past.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < historical.Length) e.Value = e.ColumnIndex == 0 ? HistoryName(historical[e.RowIndex]) : Amount(e.ColumnIndex == 1 ? historical[e.RowIndex].Bytes.Down : historical[e.RowIndex].Bytes.Up);
        };
        past.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < historical.Length) e.ToolTipText = HistoryTip(historical[e.RowIndex]); };
        past.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < historical.Length) Pin(historical[e.RowIndex].Key, historical[e.RowIndex].Name); };
        historyPage.Controls.Add(Swap(past, noHistory), 0, 4);
        historyPage.Controls.Add(Note("Kept on this PC for 7 days. Recording needs administrator access and can be turned off in Settings."), 0, 5);
        return historyPage;
    }

    private Control RoutesTab()
    {
        var page = Theme.Layout([-1], 28, 38, -1, 34);
        autoTrace.Text = "Auto trace all connections shown";
        autoTrace.FlatStyle = FlatStyle.Standard;
        autoTrace.ForeColor = Ink;
        page.Controls.Add(autoTrace);
        var actions = Row();
        actions.Controls.Add(traceChosen = Auto(new RoundButton("Trace route", () =>
        {
            if (chosen != null && LiveLatency.Unicast(chosen.Ip.Ip, out var ip)) StartTrace(ip, canvas.Globe);
        }, ButtonLook.Primary)));
        traceVisibility.AccessibleName = "Toggle trace overlay";
        traceVisibility.Click += (_, _) => { SetTraceVisibility(true, !canvas.TracesHidden); ShowFoldStatus(); };
        actions.Controls.Add(Auto(traceVisibility));
        actions.Controls.Add(Auto(clearTrace));
        page.Controls.Add(actions);
        AddColumns(hops, ("Step", 48), ("Address", 130), ("Time", 72), ("Country", 104));
        hops.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex >= steps.Length) return;
            var (path, hop) = steps[e.RowIndex];
            e.Value = hop == null ? e.ColumnIndex == 1 ? RouteTitle(path) : "" : e.ColumnIndex switch
                { 0 => hop.Number, 1 => hop.Address, 2 => hop.Time.Length == 0 ? "—" : hop.Time, _ => hop.Place?.Name ?? "Unknown" };
        };
        // A route starts with a title across the whole row.
        hops.RowPrePaint += (_, e) =>
        {
            if (e.RowIndex >= steps.Length || steps[e.RowIndex] is not { Hop: null, Path: var path }) return;
            using var back = new SolidBrush(Theme.Panel);
            e.Graphics.FillRectangle(back, e.RowBounds);
            TextRenderer.DrawText(e.Graphics, RouteTitle(path), hops.Font, Rectangle.Inflate(e.RowBounds, -4, 0), path.Color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.Handled = true;
        };
        hops.CellToolTipTextNeeded += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < steps.Length && steps[e.RowIndex].Hop == null) e.ToolTipText = RouteTitle(steps[e.RowIndex].Path); };
        hops.VisibleChanged += (_, _) => { if (hops.Visible) ShowRoute(); };
        autoTrace.CheckedChanged += (_, _) => { ShowRoute(); ShowFoldStatus(); };
        page.Controls.Add(Swap(hops, noRoute));
        page.Controls.Add(Note("Tracing and ping send small test messages to the address, so its owner may notice them."));
        return page;
    }

    private static string RouteTitle(PathView path) => (path.Process.Length == 0 ? "Route" : path.Process) + $" to {path.Ip} · " + path.State switch
    {
        "Reached" => "reached", "Partial" => "last address did not answer", "Previous" => "earlier result", "Queued" => "waiting",
        "Tracing" => "tracing…", "Unavailable" => "not available", _ => path.State
    };

    private void ShowTab(int index)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            tabs[i].Tab.Active = i == index;
            tabs[i].Page.Visible = i == index;
        }
        if (index == 2) ShowRoute();
    }

    // The process of the current screen. Choosing another one ends a process pinned by hand.
    internal void Follow(ProcessKey? key, string name)
    {
        if (follow?.Key == key) return;
        follow = key is { } k ? (k, name) : null;
        pinned = null;
        ShowScope();
    }

    internal void Pin(ProcessKey key, string name)
    {
        showAll = false;
        pinned = follow?.Key == key ? null : (key, name);
        ShowScope();
    }

    internal void ShowEveryProcess() { showAll = true; pinned = null; ShowScope(); }

    private void FlipScope()
    {
        if (filter != null) ShowEveryProcess();
        else { showAll = false; ShowScope(); }
    }

    private void ShowScope()
    {
        var now = showAll ? null : pinned ?? follow;
        scopeText.Text = now is { } p ? $"Showing {p.Name} (PID {p.Key.Pid})" : "Showing all processes";
        scopeButton.Text = now == null ? "Follow this screen" : "Show all processes";
        scopeButton.Visible = now != null || follow != null;
        if (filter == now?.Key) return;
        filter = now?.Key;
        if (country != null) SelectCountry(null);
        else RefreshLinks();
    }

    private void ShowPlace()
    {
        placeText.Text = country?.Name ?? "All countries";
        countryButton.Visible = country != null;
        if (country != null && !InHistory) ShowTab(0);
    }

    private static string Ports(GpuProcess process, string ip)
    {
        int[] ports = [.. process.Peers.Where(p => p.Ip.Equals(ip, StringComparison.OrdinalIgnoreCase)).Select(p => p.Port).Distinct().Order()];
        return ports.Length == 0 ? "" : ports.Length == 1 ? $", port {ports[0]}" :
            ", ports " + string.Join(" ", ports.Take(3)) + (ports.Length > 3 ? $" and {ports.Length - 3} more" : "");
    }

    private static string Address(Link link) => link.Ip.Ip + link.Ports + LiveLatency.Shared.Display(link.Ip.Ip)[link.Ip.Ip.Length..];
    private static string Traffic(Link link) => $"{link.Place?.Name ?? "Local or unknown place"} · Down {ProcessTable.Speed(link.Ip.Down)}, up {ProcessTable.Speed(link.Ip.Up)}";
    private bool Alerted(Link link) => alerts.Contains((link.Key, link.Ip.Ip));
    private string Describe(Link link) => $"{link.Name}, PID {link.Key.Pid}{(Alerted(link) ? ", alert to review" : "")}, {Address(link)}, {Traffic(link)}";

    private void PaintCard(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= rows.Length || e.Graphics == null) return;
        var link = rows[e.RowIndex];
        e.PaintBackground(e.CellBounds, true);
        int Px(int n) => LogicalToDeviceUnits(n);
        var area = Rectangle.Inflate(e.CellBounds, -Px(8), -Px(3));
        int line = area.Height / 3;
        const TextFormatFlags look = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        int used = 0;
        if (Alerted(link))
        {
            const string alert = "Alert to review";
            used = TextRenderer.MeasureText(e.Graphics, alert, cards.Font, Size.Empty, look & ~TextFormatFlags.EndEllipsis).Width + Px(8);
            TextRenderer.DrawText(e.Graphics, alert, cards.Font, new Rectangle(area.X, area.Y, area.Width, line), Orange, look | TextFormatFlags.Right);
        }
        using var bold = new Font(cards.Font, FontStyle.Bold);
        int width = Math.Min(TextRenderer.MeasureText(e.Graphics, link.Name, bold, Size.Empty, look & ~TextFormatFlags.EndEllipsis).Width + Px(2), area.Width - used);
        TextRenderer.DrawText(e.Graphics, link.Name, bold, new Rectangle(area.X, area.Y, width, line), Ink, look);
        TextRenderer.DrawText(e.Graphics, $"PID {link.Key.Pid}", cards.Font, new Rectangle(area.X + width + Px(8), area.Y, Math.Max(0, area.Width - used - width - Px(8)), line), Soft, look);
        TextRenderer.DrawText(e.Graphics, Address(link), cards.Font, new Rectangle(area.X, area.Y + line, area.Width, line), Ink, look);
        TextRenderer.DrawText(e.Graphics, Traffic(link), cards.Font, new Rectangle(area.X, area.Y + 2 * line, area.Width, line), Soft, look);
        e.Handled = true;
    }

    private void ShowConnections()
    {
        if (InHistory)
        {
            ShowNothing(cards, noConnections, "The map shows recorded history. Go back to live to see current connections.");
            chosen = null;
            ShowChosen();
            return;
        }
        alerts = links.Alerts();
        // A steady order, so entries do not move away while you read or click. Alerts come first.
        rows = [.. rows.OrderByDescending(Alerted).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key.Pid).ThenBy(r => r.Ip.Ip, StringComparer.Ordinal)];
        ShowNothing(cards, noConnections, rows.Length > 0 ? null : data == null ? "Waiting for the first reading." :
            search.TextLength > 0 ? "No matching connections." : country != null ? $"No connections to {country.Name} right now." :
            filter != null ? "No connections right now for this process. “Show all processes” shows the others." : "No connections right now.");
        int at = Array.FindIndex(rows, r => r.Key == chosen?.Key && r.Ip.Ip == chosen.Ip.Ip);
        if (at < 0 && rows.Length > 0) at = 0;
        chosen = at < 0 ? null : rows[at];
        fillingCards = true;
        try
        {
            if (cards.RowCount != rows.Length) cards.RowCount = rows.Length;
            if (at >= 0 && cards.Visible && cards.CurrentCell?.RowIndex != at) cards.CurrentCell = cards[0, at];
        }
        finally { fillingCards = false; }
        cards.Invalidate();
        ShowChosen();
    }

    private void ShowChosen()
    {
        dnsText.Text = chosen == null ? "" : "Possible DNS name: " + (chosen.Ip.Names.Length == 0 ? "unknown" : chosen.Ip.Names);
        foreach (var (button, allowed) in chosenActions)
        {
            bool on = chosen != null && allowed(chosen);
            if (button.Enabled != on) button.Enabled = on;
        }
        bool traceable = chosen != null && LiveLatency.Unicast(chosen.Ip.Ip, out _);
        string text = traceable ? "Trace " + chosen!.Ip.Ip : "Trace route";
        if (traceChosen.Text != text) traceChosen.Text = text;
        traceChosen.Enabled = traceable;
    }

    private void ShowFoldStatus()
    {
        if (InHistory) return;
        int away = rows.Count(r => r.Place == null);
        status.Text = !canvas.TracesHidden && (canvas.Destination != null || canvas.Paths != null) ? "Numbers are the steps of the route" :
            (rows.Length == 1 ? "1 connection" : $"{rows.Length} connections") + (away > 0 ? $"  •  {away} local or unknown place" : "") +
            (rows.Length > 0 && rows.All(r => r.Ip.Down == null) ? "  •  Speeds need administrator access" : "");
        string[] places = [.. rows.Select(r => r.Place?.Name).OfType<string>().Distinct()];
        canvas.AccessibleName = "World map showing " + (places.Length == 0 ? "no connections" : "connections to " + string.Join(", ", places));
    }

    private void ShowHistoryRows()
    {
        historyPage.SuspendLayout();
        foreach (int row in new[] { 1, 2 }) historyPage.RowStyles[row].Height = InHistory ? LogicalToDeviceUnits(36) : 0;
        historyPage.ResumeLayout(true);
        liveButton.Visible = InHistory;
        ((TableLayoutPanel)liveButton.Parent!).ColumnStyles[3].Width = InHistory ? LogicalToDeviceUnits(104) : 0;
        if (InHistory) ShowTab(1);
        ShowPast();
        ShowConnections();
    }

    private static readonly string[] HistoryTitles = ["Process, IP and DNS name", "Process", "Country and process", "IP and process", "DNS name and process"];

    private string HistoryName(HistoricRow row)
    {
        string process = $"{row.Name} (PID {row.Key.Pid})";
        return grouping.SelectedIndex switch
        {
            1 => process, 2 => $"{row.Place}\n{process}", 3 => $"{row.Ip}\n{process}", 4 => $"{row.Dns}\n{process}",
            _ => $"{process}\n{row.Ip} · {row.Dns}"
        };
    }

    private void ShowPast()
    {
        bool waiting = InHistory && recorded == null;
        ShowNothing(past, noHistory, !InHistory ? "Choose a period to see totals and replay past connections on the map." :
            waiting ? "Reading local history…" : historical.Length == 0 ? "Nothing recorded for this selection." : null);
        int height = LogicalToDeviceUnits(grouping.SelectedIndex == 1 ? 28 : 42);
        past.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        if (past.RowTemplate.Height != height) { past.RowCount = 0; past.RowTemplate.Height = height; }
        past.Columns[0].HeaderText = HistoryTitles[Math.Max(0, grouping.SelectedIndex)];
        if (past.RowCount != historical.Length) past.RowCount = historical.Length;
        past.Invalidate();
    }

    private void StartTrace(IPAddress ip, bool globe)
    {
        RunTrace(ip, globe);
        ShowTab(2);
        ShowFoldStatus();
    }

    internal void TraceFromScreen(IPAddress ip) => StartTrace(ip, true);

    // The switches --globe, --orbit and --orbit-ping.
    internal void Start(bool orbit, bool ping)
    {
        ShowEveryProcess();
        if (!canvas.Globe) ToggleGlobe();
        if (orbit && screen == null) FlipFullScreen();
        if (orbit && !rotating) rotation.PerformClick();
        if (ping) livePing.Checked = true;
    }

    private void ShowRoute()
    {
        if (IsDisposed || Disposing) return;
        PathView[] routes = canvas.Paths ?? (canvas.Destination is not { } to ? [] :
            [new("", default, to, Orange, [.. canvas.Trace], canvas.Tracing ? "Tracing" : canvas.Trace.LastOrDefault()?.Address == to ? "Reached" : "Partial")]);
        steps = [.. routes.SelectMany(r => r.Hops.Select(h => (r, (RouteHop?)h)).Prepend((r, null)))];
        ShowNothing(hops, noRoute, steps.Length > 0 ? null : autoTrace.Checked ? "No connections to trace." : InHistory ? "Go back to live to trace a route." :
            chosen == null ? "No connection to trace." : "See the path your traffic takes to an address.");
        if (hops.RowCount != steps.Length) hops.RowCount = steps.Length;
        hops.Invalidate();
    }

    private void ShowDetails(bool visible)
    {
        side.Visible = visible;
        ((TableLayoutPanel)side.Parent!).ColumnStyles[1].Width = visible ? LogicalToDeviceUnits(SideWidth) : 0;
        details.Text = visible ? "Hide details" : "Show details";
    }

    // Folding hides the map; nothing keeps playing out of sight.
    internal void Fold()
    {
        screen?.Close();
        StopReplay();
        autoTrace.Checked = false;
    }

    internal void Unfold(Snapshot? latest)
    {
        if (latest != null) Present(latest);
        closeButton.Focus();
    }

    private void FlipFullScreen()
    {
        if (screen != null) { screen.Close(); return; }
        var owner = (Form)TopLevelControl!;
        var bounds = Screen.FromControl(this).Bounds;
        if (!owner.ShowInTaskbar) bounds = new Rectangle(owner.Location, new Size(1600, 900));
        var window = screen = new Presentation { Text = "World map", FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
            Bounds = bounds, BackColor = Theme.Background, ForeColor = Ink, Font = Font, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.None };
        window.Controls.Add(fold);
        closeButton.Enabled = false;
        expand.Text = "Exit full";
        window.FormClosing += (_, _) =>
        {
            screen = null;
            if (IsDisposed || Disposing) return;
            Controls.Add(fold);
            closeButton.Enabled = true;
            expand.Text = "Full screen";
        };
        window.Show(owner);
        if (canvas.Globe && spinOnExpand && !rotating) rotation.PerformClick();
        canvas.Focus();
    }
}
