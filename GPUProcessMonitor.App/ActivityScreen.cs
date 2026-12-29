using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// What the screen needs from the window around it.
internal sealed record ActivityLinks(Func<BehaviorMonitor?> Monitor, AlertReviews Reviews, Func<ProcessKey, Entry?> Find,
    Func<Snapshot?> Sample, Func<string?, Bitmap?> Icon, Action<string> Connections, Action<Entry> End, Action<string> OpenLocation,
    Action<string, Control> OpenPage, Action Settings, Action BackToMonitor, Action<Exception> Error, Action ScopeChanged, Action<Entry> Block, Action<System.Net.IPAddress, ProcessKey, string> BlockAddress);

// Activity & evidence: the process, its events, and the evidence beside them.
internal sealed class ActivityScreen : TableLayoutPanel
{
    private sealed record Scope(ProcessKey? Key, string Text) { public override string ToString() => Text; }
    private sealed record Line(EventGroup Group, OperationEvent Event, bool Head, bool Open);
    private const int MaxLines = 6000;
    private readonly ActivityLinks links;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1500 };
    private readonly ToolTip hints = new() { AutoPopDelay = 18000 };

    private readonly Card summary = new([-1], 34, -1, 38) { AccessibleName = "Process summary" };
    private readonly IconBox icon;
    private readonly Label title = Label("", 12, true), identity = Label("", 9), waiting = Label("", 9.5f, true);
    private readonly Label[] facts = [.. Enumerable.Range(0, 6).Select(_ => Label("", 9.5f))];
    private readonly RoundButton memory, location, end, block;

    private readonly ComboBox scopes = Combo("Process", "All processes"), categories = Combo("Category",
        ["All categories", .. ActivityTools.Categories.Select(c => c.Name)]);
    private readonly TextBox search = new() { PlaceholderText = "PID, process, operation or evidence", AccessibleName = "Search events", BackColor = Raised,
        ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new(4) };
    private readonly CheckBox alertsOnly = Check("Alerts only"), group = Check("Group repeats"), history = Check("Saved history");
    private readonly ThemedGrid grid = new() { Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BorderStyle = BorderStyle.None, BackgroundColor = Theme.Panel, GridColor = Raised, EnableHeadersVisualStyles = false,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = 30,
        AccessibleName = "Events", Margin = Padding.Empty };
    private readonly Label counts = Label("", 9), nothing = Label("", 10);
    private readonly TableLayoutPanel events;
    private readonly RoundButton ignoredButton = new("Ignored alerts (0)");
    private readonly System.Windows.Forms.Panel ignoredRows = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    private bool showIgnored;

    private readonly TableLayoutPanel evidence;
    private readonly Label position = Label("", 9), say = Label("", 10, true), why = Label("", 9.5f), help = Label("", 9), state = Label("", 9.5f, true);
    private readonly RoundButton previous, next, review, ignore, undo, blockIp, verify, channel, copy, only;
    private readonly TextBox detail = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, BackColor = Raised, ForeColor = Ink, AccessibleName = "Evidence details", Margin = new(0, 4, 0, 4) };

    private OperationEvent[] matched = [], historical = [];
    private List<Line> lines = [];
    private readonly HashSet<EventGroup.Identity> opened = [];
    private ProcessKey? process;
    private OperationEvent? shown;
    private bool shownHead, updating, syncing, loading;
    private object? token;
    private long lastHistory;
    private string? note;

    private static CheckBox Check(string text) => new() { Text = text, Dock = DockStyle.Fill, ForeColor = Ink, Font = Face(9.5f), Margin = new(6, 0, 0, 0) };

    public ActivityScreen(ActivityLinks links)
    {
        this.links = links;
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 1;
        ColumnStyles.Add(new(SizeType.Percent, 100));
        RowCount = 3;
        RowStyles.Add(new(SizeType.Absolute, 44));
        RowStyles.Add(new(SizeType.Absolute, 0));
        RowStyles.Add(new(SizeType.Percent, 100));

        var head = Theme.Layout([-1, 164, 146], -1);
        head.Controls.Add(Label("Activity & evidence", 17, true));
        head.Controls.Add(Side(new RoundButton("Monitoring settings", links.Settings)));
        head.Controls.Add(Side(new RoundButton("Coverage / losses", ShowCoverage)));
        Controls.Add(head, 0, 0);

        // The process these events belong to.
        var name = Theme.Layout([28, -1, 230, 160, 142, 126], -1);
        name.Controls.Add(icon = new IconBox(links.Icon));
        title.AutoEllipsis = true;
        name.Controls.Add(title);
        identity.ForeColor = Soft;
        name.Controls.Add(identity);
        waiting.ForeColor = Orange;
        name.Controls.Add(waiting);
        name.Controls.Add(Side(new RoundButton("Show all processes", () => FocusProcess(null))));
        name.Controls.Add(Side(new RoundButton("Back to Monitor", links.BackToMonitor)));
        summary.Controls.Add(name, 0, 0);
        var table = Theme.Layout([-46, -27, -27], -1, -1);
        foreach (var fact in facts) table.Controls.Add(fact);
        summary.Controls.Add(table, 0, 1);
        var actions = Flow();
        RoundButton Act(string text, Action click, ButtonLook look = ButtonLook.Normal)
        {
            var button = new RoundButton(text, () => { try { click(); } catch (Exception e) { links.Error(e); } }, look) { AutoSize = true };
            actions.Controls.Add(button);
            return button;
        }
        Act("Its connections", () => { if (process is { } key) links.Connections($"pid:{key.Pid}"); }, ButtonLook.Primary);
        memory = Act("Memory / CPU map", OpenMemory);
        location = Act("Open location", () => { if (Program()?.Path is { } path) links.OpenLocation(path); });
        Act("Scan with Defender", () => { }).Enabled = false;
        end = Act("End process…", () => { if (Program() is { } found) links.End(found); }, ButtonLook.Danger);
        block = Act("Block network…", () => { if (Program() is { } found) links.Block(found); }, ButtonLook.Danger);
        summary.Controls.Add(actions, 0, 2);
        summary.Visible = false;
        Controls.Add(summary, 0, 1);

        events = new Card([-1], 38, -1, 0, 36, 34) { Margin = Padding.Empty };
        var filters = Theme.Layout([-30, -40, -30, 102, 122, 116], -1);
        group.Checked = true;
        foreach (Control c in new Control[] { scopes, search, categories, alertsOnly, group, history }) filters.Controls.Add(c);
        events.Controls.Add(filters, 0, 0);

        var body = Theme.Layout([-1, 330], -1);
        SetupGrid();
        var list = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        nothing.ForeColor = Soft;
        nothing.TextAlign = ContentAlignment.TopLeft;
        nothing.Padding = new(4, 8, 4, 0);
        list.Controls.Add(grid);
        list.Controls.Add(nothing);
        body.Controls.Add(list);
        var side = new Card([-1], -1) { BackColor = Raised, Margin = new(12, 0, 0, 0), Padding = new(12, 6, 6, 6), AccessibleName = "Evidence" };
        var scroll = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        ThemedGrid.DarkScroll(scroll);
        ThemedGrid.DarkScroll(detail);
        evidence = Theme.Layout([-1], 32, 42, 0, 0, 0, -1, 72);
        evidence.Dock = DockStyle.None;
        evidence.Location = Point.Empty;
        scroll.Controls.Add(evidence);
        // Low windows scroll the evidence instead of squeezing it.
        scroll.SizeChanged += (_, _) =>
        {
            int least = LogicalToDeviceUnits(366);
            bool bar = scroll.Height < least;
            evidence.Size = new(scroll.Width - (bar ? SystemInformation.VerticalScrollBarWidth : 0) - LogicalToDeviceUnits(4), Math.Max(least, scroll.Height));
        };
        side.Controls.Add(scroll);
        body.Controls.Add(side);
        // Wider windows give the evidence more room.
        body.SizeChanged += (_, _) => body.ColumnStyles[1].Width = Math.Clamp(body.Width * 36 / 100, LogicalToDeviceUnits(330), LogicalToDeviceUnits(520));

        var top = Theme.Layout([78, -1, 78, 52], -1);
        top.Controls.Add(Label("Evidence", 11, true));
        position.ForeColor = Soft;
        top.Controls.Add(position);
        top.Controls.Add(Side(previous = new RoundButton("Previous", () => Step(-1))));
        top.Controls.Add(Side(next = new RoundButton("Next", () => Step(1))));
        evidence.Controls.Add(top, 0, 0);
        say.TextAlign = why.TextAlign = help.TextAlign = ContentAlignment.TopLeft;
        evidence.Controls.Add(say, 0, 1);
        why.ForeColor = Orange;
        evidence.Controls.Add(why, 0, 2);
        var decide = Flow();
        state.Dock = DockStyle.None;
        state.AutoSize = true;
        state.Margin = new(0, 6, 10, 0);
        review = new("Mark reviewed", () => Decide(e => links.Reviews.Review(e, Latest(e))), ButtonLook.Primary) { AutoSize = true };
        ignore = new("Ignore from now on", Ignore) { AutoSize = true };
        undo = new("Undo", () => Decide(e =>
        {
            if (links.Reviews.State(e) == AlertState.Ignored) links.Reviews.StopIgnoring(e);
            else links.Reviews.UndoReview(e);
        })) { AutoSize = true };
        blockIp = new("Block this IP…", () =>
        {
            if (shown != null && EventGroup.Address(shown) is { } ip) links.BlockAddress(System.Net.IPAddress.Parse(ip), shown.Key, shown.Process);
        }, ButtonLook.Danger) { AutoSize = true };
        decide.Controls.AddRange([review, ignore, state, undo, blockIp]);
        evidence.Controls.Add(decide, 0, 3);
        help.ForeColor = Soft;
        evidence.Controls.Add(help, 0, 4);
        evidence.Controls.Add(detail, 0, 5);
        var record = Flow();
        copy = new("Copy evidence", () => { if (shown != null) Ranking.Copy(detail.Text); }) { AutoSize = true };
        only = new("Only this process", () => { if (shown != null) FocusProcess(shown.Key); }) { AutoSize = true };
        verify = new("Verify original record", Verify) { AutoSize = true };
        channel = new("Open event channel", () =>
        {
            try { if (shown != null) ActivityTools.OpenChannel(shown); }
            catch (Exception e) { links.Error(e); }
        }) { AutoSize = true };
        record.Controls.AddRange([copy, only, verify, channel]);
        evidence.Controls.Add(record, 0, 6);
        events.Controls.Add(body, 0, 1);

        ThemedGrid.DarkScroll(ignoredRows);
        ignoredRows.Visible = false;
        events.Controls.Add(ignoredRows, 0, 2);
        var foot = Theme.Layout([-1, 154, 100, 134], -1);
        counts.ForeColor = Soft;
        foot.Controls.Add(counts);
        ignoredButton.Click += (_, _) => { showIgnored = !showIgnored; ShowIgnored(); };
        foot.Controls.Add(Side(ignoredButton));
        foot.Controls.Add(Side(new RoundButton("Export CSV", () => Export(false))));
        foot.Controls.Add(Side(new RoundButton("Export Markdown", () => Export(true))));
        events.Controls.Add(foot, 0, 3);
        var limits = Label("Windows does not report everything a program does, so this list can be incomplete. Evidence describes an event; it does not prove harm. Passwords, file contents and network contents are not collected.", 9);
        limits.ForeColor = Soft;
        events.Controls.Add(limits, 0, 4);
        Controls.Add(events, 0, 2);

        scopes.SelectedIndexChanged += (_, _) => { if (!syncing && scopes.SelectedItem is Scope s) FocusProcess(s.Key); };
        scopes.Items.Clear();
        scopes.Items.Add(new Scope(null, "All processes"));
        syncing = true;
        scopes.SelectedIndex = 0;
        syncing = false;
        search.TextChanged += (_, _) => Present();
        categories.SelectedIndexChanged += (_, _) => Present();
        alertsOnly.CheckedChanged += (_, _) => Present();
        group.CheckedChanged += (_, _) => Present();
        history.CheckedChanged += async (_, _) => { if (history.Checked) await LoadHistory(); else Present(); };
        refresh.Tick += async (_, _) =>
        {
            if (history.Checked && Environment.TickCount64 - lastHistory > 15000) await LoadHistory();
            else Present();
        };
        VisibleChanged += (_, _) => { refresh.Enabled = Visible; if (Visible) Present(); };
    }

    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private static RoundButton Side(RoundButton button)
    {
        button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        button.Height = 30;
        button.Margin = new(4, 0, 0, 0);
        return button;
    }

    private void SetupGrid()
    {
        grid.ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Soft, SelectionBackColor = Theme.Panel, Font = Face(9) };
        grid.DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink, Font = Face(9.5f) };
        grid.RowTemplate.Height = 27;
        foreach (var (text, weight, least) in new[] { ("Time", 15, 66), ("Process", 27, 84), ("PID", 11, 46), ("What happened", 47, 88), ("Times", 11, 52), ("Level", 11, 54), ("Status", 15, 68) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = text, FillWeight = weight, MinimumWidth = least, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.CellValueNeeded += (_, e) => { if (e.RowIndex < lines.Count) e.Value = Cell(lines[e.RowIndex], e.ColumnIndex); };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= lines.Count || e.CellStyle == null) return;
            var line = lines[e.RowIndex];
            bool child = Child(line);
            if (child) e.CellStyle.ForeColor = Soft;
            if (child && e.ColumnIndex == 3) e.CellStyle.Padding = new(LogicalToDeviceUnits(16), 0, 0, 0);
            if (e.ColumnIndex == 4 && line.Head) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Mint;
            if (e.ColumnIndex is 5 or 6 && links.Reviews.State(line.Event) == AlertState.ToReview) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Orange;
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= lines.Count) return;
            var line = lines[e.RowIndex];
            e.ToolTipText = e.ColumnIndex == 4 && line.Head ? line.Open ? "Hide the single events" : "Show the single events" : e.ColumnIndex == 3 ? line.Event.Evidence : "";
        };
        // The selection can change just before the current row does, so both are needed.
        void Choose()
        {
            if (updating || grid.CurrentCell is not { } cell || cell.RowIndex >= lines.Count) return;
            shown = lines[cell.RowIndex].Event;
            shownHead = lines[cell.RowIndex].Head;
            note = null;
            ShowEvidence();
        }
        grid.SelectionChanged += (_, _) => Choose();
        grid.CurrentCellChanged += (_, _) => Choose();
        grid.CellClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == 4) Flip(e.RowIndex); };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != 4) Flip(e.RowIndex); };
        grid.KeyDown += (_, e) =>
        {
            if (grid.CurrentCell is not { } cell || cell.RowIndex >= lines.Count || !lines[cell.RowIndex].Head) return;
            bool open = lines[cell.RowIndex].Open;
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Right && !open || e.KeyCode == Keys.Left && open)
            {
                Flip(cell.RowIndex);
                e.Handled = true;
            }
        };
    }

    private static bool Child(Line line) => !line.Head && line.Group.Events.Length > 1;

    private object? Cell(Line line, int column)
    {
        var e = line.Event;
        return column switch
        {
            0 => e.Time.LocalDateTime.Date == DateTime.Today ? e.Time.LocalDateTime.ToString("HH:mm:ss") : e.Time.LocalDateTime.ToString("g"),
            1 => e.Process,
            2 => e.Pid,
            3 => What(line),
            4 => line.Head ? $"{(line.Open ? "▾" : "▸")} ×{line.Group.Events.Length}" : "",
            5 => e.Severity,
            _ => Child(line) ? "" : Word(links.Reviews.State(e))
        };
    }

    private static string Word(AlertState state) => state switch
    { AlertState.ToReview => "To review", AlertState.Reviewed => "Reviewed", AlertState.Ignored => "Ignored", _ => "—" };

    private static string What(Line line)
    {
        string? target = EventGroup.Target(line.Event);
        // One row for different targets must not look as if only the last one was used.
        if (line.Head && line.Group.Events.Take(200).Any(e => EventGroup.Target(e) != target)) target = "several targets";
        return target == null ? line.Event.Operation : $"{line.Event.Operation} · {target}";
    }

    private Entry? Program() => process is { } key ? links.Find(key) : null;

    public ProcessKey? Subject => process;

    /// <summary>All processes with an alert for this reason.</summary>
    public void ShowAlerts(string reason)
    {
        FocusProcess(null);
        syncing = true;
        alertsOnly.Checked = true;
        search.Text = reason;
        syncing = false;
        Present();
    }

    public void FocusProcess(ProcessKey? key)
    {
        process = key;
        opened.Clear();
        shown = null;
        note = null;
        token = null;
        syncing = true;
        search.Text = "";
        categories.SelectedIndex = 0;
        alertsOnly.Checked = false;
        syncing = false;
        Present();
        links.ScopeChanged();
    }

    private async Task LoadHistory()
    {
        if (loading || links.Monitor() is not { } monitor) return;
        loading = true;
        lastHistory = Environment.TickCount64;
        try { historical = await Task.Run(monitor.ReadHistory); }
        finally { loading = false; }
        Present();
    }

    private void Present()
    {
        if (IsDisposed || !Visible || syncing) return;
        var monitor = links.Monitor();
        var live = monitor?.SnapshotEvents() ?? [];
        IEnumerable<OperationEvent> items = history.Checked ? live.Concat(historical).DistinctBy(e => e.Id).OrderByDescending(e => e.Time).ToArray() : live;
        ShowScopes(items);
        if (process is { } key) items = items.Where(e => key.Verified ? e.Key == key : e.Pid == key.Pid && !e.Key.Verified);
        ShowSummary(items);
        if (alertsOnly.Checked) items = items.Where(e => e.Alert);
        if (categories.SelectedIndex > 0)
        {
            var category = ActivityTools.Categories[categories.SelectedIndex - 1].Value;
            items = items.Where(e => e.Category == category);
        }
        string term = search.Text.Trim();
        if (term.Length > 0) items = items.Where(e => e.Pid.ToString() == term ||
            (e.Process + " " + e.Operation + " " + e.Evidence + " " + e.Category + " " + e.Source + " " + e.Reason).Contains(term, StringComparison.OrdinalIgnoreCase));
        matched = items.ToArray();
        ignoredButton.Text = $"Ignored alerts ({links.Reviews.Ignored.Length})";
        var now = (matched.Length, matched.FirstOrDefault()?.Id, matched.LastOrDefault()?.Id, links.Reviews.Version, group.Checked, process);
        if (!now.Equals(token))
        {
            token = now;
            Rebuild();
            if (showIgnored) ShowIgnored();
        }
        counts.Text = monitor == null ? "Activity recording is not running." :
            $"{matched.Length:N0} events in {lines.Count:N0} rows{(lines.Count == MaxLines ? " (the newest are shown)" : "")}  •  Session alerts {monitor.AlertCount:N0}  •  Dropped {monitor.Dropped:N0}";
        hints.SetToolTip(counts, counts.Text);
    }

    private void Rebuild()
    {
        var next = new List<Line>();
        if (group.Checked)
            foreach (var g in EventGroup.Of(matched))
            {
                bool many = g.Events.Length > 1, open = many && opened.Contains(g.Key);
                next.Add(new(g, g.Latest, many, open));
                if (open) next.AddRange(g.Events.Select(e => new Line(g, e, false, false)));
                if (next.Count >= MaxLines) break;
            }
        else next.AddRange(matched.Take(MaxLines).Select(e => new Line(new(EventGroup.KeyOf(e), [e]), e, false, false)));
        if (next.Count > MaxLines) next.RemoveRange(MaxLines, next.Count - MaxLines);

        int first = grid.FirstDisplayedScrollingRowIndex;
        var top = first > 0 && first < lines.Count ? lines[first] : null;
        updating = true;
        try
        {
            lines = next;
            if (grid.RowCount != lines.Count) grid.RowCount = lines.Count;
            nothing.Visible = lines.Count == 0;
            nothing.Text = links.Monitor() == null ? "Activity recording is available in the normal Windows dashboard." :
                "No matching events so far. Events appear here as Windows reports them.";
            grid.Visible = lines.Count > 0;
            int at = Find(shown, shownHead);
            if (at < 0)
            {
                at = Math.Max(0, lines.FindIndex(l => links.Reviews.State(l.Event) == AlertState.ToReview));
                shown = lines.Count == 0 ? null : lines[at].Event;
                shownHead = lines.Count > 0 && lines[at].Head;
            }
            // A repeat that needs a review replaces the reviewed event shown for its row.
            else if (lines[at].Head && links.Reviews.State(lines[at].Event) != links.Reviews.State(shown!)) shown = lines[at].Event;
            if (lines.Count > 0)
            {
                if (grid.CurrentCell?.RowIndex != at) grid.CurrentCell = grid[0, at];
                grid.Rows[at].Selected = true;
                // Reading further down must not be interrupted by new events.
                if (top != null && Find(top.Event, top.Head) is >= 0 and var row) grid.FirstDisplayedScrollingRowIndex = row;
            }
        }
        finally { updating = false; }
        grid.Invalidate();
        ShowEvidence();
    }

    private int Find(OperationEvent? e, bool head)
    {
        if (e == null) return -1;
        int at = head ? -1 : lines.FindIndex(l => !l.Head && l.Event.Id == e.Id);
        // A single event can become the first of a group, and a group can become a single event.
        if (at >= 0) return at;
        var key = EventGroup.KeyOf(e);
        return lines.FindIndex(l => l.Group.Key == key && (group.Checked || l.Event.Id == e.Id));
    }

    private void Flip(int row)
    {
        var line = lines[row];
        if (!line.Head) return;
        if (!opened.Remove(line.Group.Key)) opened.Add(line.Group.Key);
        shown = line.Event;
        shownHead = true;
        Rebuild();
    }

    private void Step(int step)
    {
        int row = (grid.CurrentCell?.RowIndex ?? -1) + step;
        if (row >= 0 && row < lines.Count) grid.CurrentCell = grid[0, row];
    }

    private DateTimeOffset Latest(OperationEvent e)
    {
        int at = Find(e, shownHead);
        return at >= 0 && lines[at].Group.Latest.Time > e.Time ? lines[at].Group.Latest.Time : e.Time;
    }

    private void ShowEvidence()
    {
        var e = shown;
        int at = Find(e, shownHead);
        evidence.Visible = e != null;
        if (e == null) return;
        position.Text = $"{at + 1:N0} of {lines.Count:N0}";
        previous.Enabled = at > 0;
        next.Enabled = at < lines.Count - 1;
        int repeats = at >= 0 && lines[at].Head ? lines[at].Group.Events.Length : 1;
        string? target = EventGroup.Target(e);
        say.Text = $"{e.Process}: {e.Operation}{(target == null ? "" : " · " + target)}" + (repeats > 1 ? $". Seen {repeats:N0} times; one is shown." : "");
        hints.SetToolTip(say, say.Text);
        var current = links.Reviews.State(e);
        bool alert = current != AlertState.None, todo = current == AlertState.ToReview;
        foreach (var (row, height) in new[] { (2, 38), (3, 36), (4, 34) }) evidence.RowStyles[row].Height = alert ? LogicalToDeviceUnits(height) : 0;
        blockIp.Visible = EventGroup.Address(e) != null;
        // The third button needs a second line.
        if (blockIp.Visible) evidence.RowStyles[3].Height = LogicalToDeviceUnits(alert ? 71 : 36);
        why.Text = e.Reason ?? "";
        hints.SetToolTip(why, why.Text);
        review.Visible = ignore.Visible = todo;
        state.Visible = undo.Visible = alert && !todo;
        state.Text = Word(current);
        undo.Text = current == AlertState.Ignored ? "Alert me again" : "Undo";
        help.Text = note ?? current switch
        {
            AlertState.Ignored => "You are not alerted when this program does this. It is still recorded.",
            AlertState.Reviewed => "You will be alerted if it happens again.",
            _ => "Reviewed: you are alerted if it happens again. Ignore: no more alerts for this program and reason."
        };
        hints.SetToolTip(help, help.Text);
        if (detail.Tag is not Guid id || id != e.Id)
        {
            detail.Tag = e.Id;
            detail.Text = ActivityTools.Describe(e);
        }
        verify.Enabled = channel.Enabled = ActivityTools.HasRecord(e);
        only.Enabled = e.Pid > 0 && process != e.Key;
    }

    private void Decide(Action<OperationEvent> change)
    {
        if (shown is not { } e) return;
        note = null;
        try { change(e); }
        catch (Exception ex) { links.Error(ex); }
        Present();
    }

    private async void Ignore()
    {
        if (shown is not { } e) return;
        ignore.Enabled = false;
        try
        {
            string? problem = await Task.Run(() => links.Reviews.Ignore(e));
            if (IsDisposed) return;
            if (shown?.Id == e.Id) note = problem;
        }
        catch (Exception ex) { if (!IsDisposed) links.Error(ex); }
        if (IsDisposed) return;
        ignore.Enabled = true;
        Present();
        ShowEvidence();
    }

    private async void Verify()
    {
        if (shown is not { } e) return;
        verify.Enabled = false;
        string result = await Task.Run(() => BehaviorMonitor.VerifyOriginal(e));
        if (IsDisposed || shown?.Id != e.Id) return;
        verify.Enabled = true;
        detail.AppendText("\r\n\r\n" + result);
    }

    private async void OpenMemory()
    {
        if (process is not { Verified: true } key || links.Monitor() is not { } monitor) return;
        memory.Enabled = false;
        var report = await MemoryReport.Read(monitor, links.Sample(), key);
        if (IsDisposed) { report.Dispose(); return; }
        memory.Enabled = true;
        // The user may have moved on while the map was read.
        if (Visible && process == key) links.OpenPage($"Memory and CPU · {title.Text} · PID {key.Pid}", report);
        else report.Dispose();
    }

    private void ShowCoverage() => links.OpenPage("Telemetry coverage", TextPage(links.Monitor()?.Coverage ?? "Activity recording is not running."));

    internal static Control TextPage(string text)
    {
        var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            BackColor = Theme.Panel, ForeColor = Ink, Text = text, Margin = Padding.Empty };
        ThemedGrid.DarkScroll(box);
        var card = new Card([-1], -1, 38);
        card.Controls.Add(box);
        card.Controls.Add(new RoundButton("Copy text", () => Ranking.Copy(box.Text)) { AutoSize = true, Anchor = AnchorStyles.Left });
        return card;
    }

    private async void Export(bool markdown)
    {
        try { await ActivityTools.Export(FindForm()!, matched, markdown); }
        catch (Exception e) { links.Error(e); }
    }

    private void ShowScopes(IEnumerable<OperationEvent> items)
    {
        if (scopes.DroppedDown) return;
        var next = items.DistinctBy(e => e.Key).Where(e => e.Pid > 0).Select(e => new Scope(e.Key, $"{e.Process}, PID {e.Pid}"))
            .OrderBy(s => s.Text, StringComparer.OrdinalIgnoreCase).ToList();
        if (process is { } key && next.All(s => s.Key != key))
            next.Insert(0, new(key, $"{links.Find(key)?.Name ?? "Process"}, PID {key.Pid}"));
        next.Insert(0, new(null, "All processes"));
        syncing = true;
        if (!next.SequenceEqual(scopes.Items.Cast<Scope>()))
        {
            scopes.BeginUpdate();
            scopes.Items.Clear();
            scopes.Items.AddRange([.. next]);
            scopes.EndUpdate();
        }
        int at = next.FindIndex(s => s.Key == process);
        if (scopes.SelectedIndex != at) scopes.SelectedIndex = at;
        syncing = false;
    }

    private void ShowSummary(IEnumerable<OperationEvent> items)
    {
        bool on = process != null;
        if (summary.Visible != on)
        {
            RowStyles[1].Height = on ? LogicalToDeviceUnits(142) : 0;
            summary.Visible = on;
        }
        if (process is not { } key) return;
        var own = items.ToArray();
        var found = links.Find(key);
        title.Text = found?.Name ?? own.FirstOrDefault()?.Process ?? "Process";
        identity.Text = $"PID {key.Pid}  •  {(key.Verified ? "verified lifetime" : "unverified identity")}";
        int open = own.Count(e => links.Reviews.State(e) == AlertState.ToReview);
        waiting.Text = open == 0 ? "" : open == 1 ? "1 alert to review" : $"{open:N0} alerts to review";
        icon.File = found?.Path;
        string start = key.CreatedFileTime is long t ? DateTime.FromFileTime(t).ToString("g") : "unknown";
        void Set(int i, string text)
        {
            if (facts[i].Text == text) return;
            facts[i].Text = text;
            hints.SetToolTip(facts[i], text);
        }
        Set(0, found == null ? "Not in the latest reading; it may have ended" : found.Path ?? "Program file unavailable");
        Set(1, $"CPU {Rate(found?.SystemRow?.Cpu)}, RAM {Memory(found?.Ram)}");
        Set(2, $"GPU {Rate(found?.Gpu?.Utilization)}, {Memory(found?.Gpu?.Dedicated)}");
        Set(3, $"Started {start}");
        Set(4, $"Down {ProcessTable.Speed(found?.Net?.DownloadBps)}, up {ProcessTable.Speed(found?.Net?.UploadBps)}");
        Set(5, $"{own.Length:N0} events, {own.Count(e => e.Alert):N0} alerts");
        memory.Enabled = key.Verified && found != null;
        location.Enabled = found?.Path != null;
        end.Enabled = found != null && ProcessActions.Allowed(key);
        block.Enabled = Dashboard.Blockable(found?.Path);
    }

    private void ShowIgnored()
    {
        ignoredRows.SuspendLayout();
        foreach (var old in ignoredRows.Controls.Cast<Control>().ToArray()) old.Dispose();
        ignoredRows.Visible = showIgnored;
        events.RowStyles[2].Height = showIgnored ? LogicalToDeviceUnits(112) : 0;
        ignoredButton.Active = showIgnored;
        if (showIgnored)
        {
            var rows = new List<Control>();
            Label Text(string text)
            {
                var label = Label(text, 9.5f);
                label.ForeColor = Soft;
                label.Dock = DockStyle.Top;
                label.Height = LogicalToDeviceUnits(24);
                return label;
            }
            var items = links.Reviews.Ignored;
            rows.Add(Text(items.Length == 0 ? "Nothing is ignored." : "Ignored events are still recorded. If the program file changes, its alerts come back."));
            foreach (var ended in links.Reviews.Ended.Reverse()) rows.Add(Text($"Ended because the program file changed: {ended.Process}. {ended.Reason}"));
            foreach (var item in items)
            {
                var row = Theme.Layout([190, -1, 134], -1);
                row.Dock = DockStyle.Top;
                row.Height = LogicalToDeviceUnits(36);
                var who = Label(item.Process, 10, true);
                hints.SetToolTip(who, item.Path);
                row.Controls.Add(who);
                var reason = Label(item.Reason, 9.5f);
                hints.SetToolTip(reason, item.Reason);
                row.Controls.Add(reason);
                row.Controls.Add(Side(new RoundButton("Alert me again", () =>
                {
                    try { links.Reviews.StopIgnoring(item); }
                    catch (Exception e) { links.Error(e); }
                    // The row belongs to the button that is still handling this click.
                    BeginInvoke(() => { Present(); ShowIgnored(); });
                })));
                rows.Add(row);
            }
            // Docked rows stack from the last one added.
            foreach (var row in Enumerable.Reverse(rows)) ignoredRows.Controls.Add(row);
        }
        ignoredRows.ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { refresh.Dispose(); hints.Dispose(); }
        base.Dispose(disposing);
    }
}
