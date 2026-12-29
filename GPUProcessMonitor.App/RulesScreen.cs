using System.Globalization;
using System.Text;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// What the screen needs from the window around it.
internal sealed record RuleLinks(Func<AlertRuleFile> Alerts, Func<BehaviorMonitor?> Monitor, AlertReviews Reviews, Func<FirewallState> Read,
    Func<string?, Bitmap?> Icon, Action<string> ShowAlerts, Action<string> OpenLocation, Func<Action, Control> Limits,
    Func<BehaviorOptions> Options, Action<BehaviorOptions> SaveOptions, Action<Exception> Error, RuleActions Actions, Func<Control> NewPrograms);

/// <param name="Add">Block or allow, then the program and the address.</param>
internal sealed record RuleActions(Action<bool, string?, string?> Add, Action<FirewallRule> Switch, Action<FirewallRule> Delete, Action<FirewallRule> Edit, Action Backups, Action Import);

// Rules: the firewall rules of this PC, for viewing, and the alert rules of this monitor.
internal sealed class RulesScreen : TableLayoutPanel
{
    private sealed record Line(AlertRule? Alert, FirewallRule? Rule, string AppliesTo, string Action, string What, string Owner, string? File, string Text)
    {
        public bool On => Alert?.On ?? Rule!.On;
        public bool Bad => Rule is { Missing: true } or { Duplicate: true } or { Readable: false } || Late;
        // Its scheduled end did not happen.
        public bool Late => Rule is { On: true, Until: { } end } && end < DateTimeOffset.UtcNow.AddMinutes(-1);
        public object Id => Alert != null ? Alert.Id : (Rule!.Source, Rule.Id);
    }

    internal static readonly string[] Tabs = ["Rules", "New programs", "Usage limits", "Monitoring & response"];
    private static readonly (AlertKind Kind, string Name, string Ask, string Help)[] Kinds = [
        (AlertKind.Connects, "Program network access", "Program file or full path", "Alert tells you when it connects. Block and Allow change Windows Firewall and need the full path."),
        (AlertKind.Address, "IP address", "IP address or range", "An alert is high, so Defender may scan the program. Blocking for every program can break apps that share the address."),
        (AlertKind.Starts, "Program starts", "Program file or full path", "Tells you when this program starts. The monitor does not stop programs from starting."),
        (AlertKind.Resource, "File or registry path", "File, folder or registry key", "Tells you when a program uses this path. It cannot block access.")];
    private static readonly string[] Owners = ["This monitor", "Windows Firewall Control", "Windows and apps", "Organization policy"];

    private readonly RuleLinks links;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 2000 };
    private readonly ToolTip hints = new() { AutoPopDelay = 18000 };
    private readonly Dictionary<string, (Control Page, RoundButton Button)> tabs = [];
    private readonly System.Windows.Forms.Panel pages = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly System.Windows.Forms.Panel newPage = new() { Dock = DockStyle.Fill }, limitsPage = new() { Dock = DockStyle.Fill }, watchPage = new() { Dock = DockStyle.Fill };

    private readonly Label source = Label("Reading the rules on this PC…", 9.5f), counts = Label("", 9);
    private readonly RoundButton again, badOnly = new("Invalid or duplicate"), create, undo, export;
    private readonly TextBox search = Input("Search rules", "Search rules (! excludes)");
    private readonly ComboBox kinds = Combo("Rule type", "All types", "Alert", "Block", "Allow", "Temporary", "Turned off", "Made by learning mode"), owners = Combo("Managed by", ["Managed by anyone", .. Owners]);
    private readonly TableLayoutPanel card;

    private readonly TableLayoutPanel form;
    private readonly Label formTitle = Label("New rule", 11, true), formHelp = Label("", 9);
    private readonly ComboBox formKind = Combo("Rule for", [.. Kinds.Select(k => k.Name)]);
    private readonly TextBox formTarget = Input("Applies to", ""), formProgram = Input("Only for this program", "Only this program (blank: every program)");
    private readonly RoundButton formSave, formBlock, formAllow;
    private AlertRule? editing, deleted;

    private readonly ThemedGrid grid = new() { Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BorderStyle = BorderStyle.None, BackgroundColor = Theme.Panel, GridColor = Raised, EnableHeadersVisualStyles = false,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = 30,
        AccessibleName = "Rules list", Margin = Padding.Empty };
    private readonly Label nothing = Label("No rules match these filters.", 10);
    private readonly TableLayoutPanel side;
    private readonly Label title = Label("", 11, true), say = Label("", 9.5f), note = Label("", 9);
    private readonly TextBox detail = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, BackColor = Raised, ForeColor = Ink, AccessibleName = "Rule details", Margin = new(0, 4, 0, 4) };
    private readonly RoundButton review, edit, flip, remove, location, copy;

    private FirewallState? state;
    private Line[] all = [], lines = [];
    private Line? shown;
    private int sorted = -1;
    private bool descending, filling, reading;
    private long readAt;
    private AlertRule[] listed = [];
    private Dictionary<string, int> waiting = [];
    private (long, int) counted = (-1, -1);

    private static TextBox Input(string name, string hint) => new() { AccessibleName = name, PlaceholderText = hint, BackColor = Raised, ForeColor = Ink,
        BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new(4) };
    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private static RoundButton Side(RoundButton button)
    {
        button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        button.Height = 30;
        button.Margin = new(4, 0, 0, 0);
        return button;
    }
    private RoundButton Auto(string text, Action click, ButtonLook look = ButtonLook.Normal) => new(text, () =>
    {
        try { click(); } catch (Exception e) { links!.Error(e); }
    }, look) { AutoSize = true };

    public RulesScreen(RuleLinks links)
    {
        this.links = links;
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 1;
        ColumnStyles.Add(new(SizeType.Percent, 100));
        RowCount = 2;
        RowStyles.Add(new(SizeType.Absolute, 44));
        RowStyles.Add(new(SizeType.Percent, 100));
        var head = Theme.Layout([100, -1], -1);
        head.Controls.Add(Label("Rules", 17, true));
        var bar = Flow();
        bar.Padding = new(0, 5, 0, 0);
        head.Controls.Add(bar);
        Controls.Add(head, 0, 0);
        Controls.Add(pages, 0, 1);

        // The list of rules.
        card = new Card([-1], 32, 38, 0, -1, 34, 34) { Margin = Padding.Empty };
        var top = Theme.Layout([-1, 104], -1);
        source.ForeColor = Soft;
        top.Controls.Add(source);
        top.Controls.Add(Side(again = new("Read again", () => _ = Load(true))));
        card.Controls.Add(top, 0, 0);
        var filters = Theme.Layout([-1, 118, 210, 186, 122], -1);
        filters.Controls.Add(search);
        filters.Controls.Add(kinds);
        filters.Controls.Add(owners);
        filters.Controls.Add(Side(badOnly));
        filters.Controls.Add(Side(create = new("New rule", () => New(AlertKind.Connects, "", null), ButtonLook.Primary)));
        card.Controls.Add(filters, 0, 1);

        form = Theme.Layout([-1], 26, 38, 24, 40);
        form.BackColor = Raised;
        form.Padding = new(12, 4, 12, 0);
        form.Visible = false;
        form.AccessibleName = "Alert rule form";
        form.Controls.Add(formTitle);
        var fields = Theme.Layout([190, -55, -45, 96], -1);
        formTarget.BackColor = formProgram.BackColor = Theme.Panel;
        fields.Controls.Add(formKind, 0, 0);
        fields.Controls.Add(formTarget, 1, 0);
        fields.Controls.Add(formProgram, 2, 0);
        fields.Controls.Add(Side(new("Browse…", Browse)), 3, 0);
        form.Controls.Add(fields);
        formHelp.ForeColor = Soft;
        form.Controls.Add(formHelp);
        var decide = Flow();
        decide.Controls.Add(formSave = Auto("Add alert", SaveForm, ButtonLook.Primary));
        decide.Controls.Add(formBlock = Auto("Block…", () => Firewall(true), ButtonLook.Danger));
        decide.Controls.Add(formAllow = Auto("Allow…", () => Firewall(false)));
        decide.Controls.Add(Auto("Cancel", CloseForm));
        form.Controls.Add(decide);
        card.Controls.Add(form, 0, 2);

        var body = Theme.Layout([-1, 300], -1);
        SetupGrid();
        var list = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        nothing.ForeColor = Soft;
        nothing.TextAlign = ContentAlignment.TopLeft;
        nothing.Padding = new(4, 8, 4, 0);
        list.Controls.Add(grid);
        list.Controls.Add(nothing);
        body.Controls.Add(list);
        side = new Card([-1], 26, 54, 38, 0, -1, 70) { BackColor = Raised, Margin = new(12, 0, 0, 0), Padding = new(12, 6, 8, 4), AccessibleName = "Selected rule" };
        say.TextAlign = note.TextAlign = ContentAlignment.TopLeft;
        side.Controls.Add(title, 0, 0);
        side.Controls.Add(say, 0, 1);
        side.Controls.Add(note, 0, 2);
        var news = Flow();
        news.Controls.Add(review = Auto("Review", () => { if (shown?.Alert is { } rule) links.ShowAlerts(rule.Reason); }, ButtonLook.Primary));
        side.Controls.Add(news, 0, 3);
        ThemedGrid.DarkScroll(detail);
        side.Controls.Add(detail, 0, 4);
        var act = Flow();
        act.Controls.Add(edit = Auto("Edit…", () => { if (shown?.Alert is { } rule) New(rule.Kind, rule.Target, rule.Program, rule); else if (shown?.Rule is { } stored) links.Actions.Edit(stored); }));
        act.Controls.Add(flip = Auto("Turn off", () => { if (shown?.Alert is { } rule) { links.Alerts().Replace(rule with { On = !rule.On }); Rebuild(); } else if (shown?.Rule is { } stored) links.Actions.Switch(stored); }));
        act.Controls.Add(remove = Auto("Delete", Delete, ButtonLook.Danger));
        act.Controls.Add(location = Auto("Open location", () => { if (shown?.File is { } file) links.OpenLocation(file); }));
        act.Controls.Add(copy = Auto("Copy details", () => { if (shown != null) Ranking.Copy(title.Text + Environment.NewLine + detail.Text); }));
        side.Controls.Add(act, 0, 5);
        body.Controls.Add(side);
        body.SizeChanged += (_, _) => body.ColumnStyles[1].Width = Math.Clamp(body.Width * 34 / 100, LogicalToDeviceUnits(300), LogicalToDeviceUnits(480));
        card.Controls.Add(body, 0, 3);

        var foot = Theme.Layout([-1, 104, 168, 82, 82], -1);
        counts.ForeColor = Soft;
        foot.Controls.Add(counts, 0, 0);
        foot.Controls.Add(Side(undo = new("Undo delete", () => Try(() =>
        {
            if (deleted is not { } rule) return;
            deleted = null;
            links.Alerts().Add(rule);
            Rebuild(rule.Id);
        })) { Visible = false }), 1, 0);
        var backup = Side(new("Back up and restore…", () => Try(links.Actions.Backups)));
        var import = Side(new("Import…", () => Try(links.Actions.Import)));
        foot.Controls.Add(backup, 2, 0);
        foot.Controls.Add(import, 3, 0);
        foot.Controls.Add(Side(export = new("Export…", () => Try(Export))), 4, 0);
        card.Controls.Add(foot, 0, 4);
        var limits = Label("Alerts notify you once per program until you review them. Firewall changes need administrator rights and use the group “GPU Process Monitor”. If Windows Firewall Control has Secure Rules on, authorize that group there first, or it may disable or delete them.", 9);
        limits.ForeColor = Soft;
        card.Controls.Add(limits, 0, 5);

        Control[] content = [card, newPage, limitsPage, watchPage];
        for (int i = 0; i < Tabs.Length; i++)
        {
            string name = Tabs[i];
            var button = new RoundButton(name, () => ShowTab(name)) { AutoSize = true, AccessibleName = name + " tab" };
            bar.Controls.Add(button);
            content[i].Visible = false;
            pages.Controls.Add(content[i]);
            tabs[name] = (content[i], button);
        }

        search.TextChanged += (_, _) => Filter();
        kinds.SelectedIndexChanged += (_, _) => Filter();
        owners.SelectedIndexChanged += (_, _) => Filter();
        badOnly.Click += (_, _) => { badOnly.Active = !badOnly.Active; Filter(); };
        formKind.SelectedIndexChanged += (_, _) => ShowForm();
        formTarget.TextChanged += (_, _) => ShowForm();
        foreach (var box in new[] { formTarget, formProgram })
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter && formSave.Enabled) { e.SuppressKeyPress = true; Try(SaveForm); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CloseForm(); }
            };
        refresh.Tick += (_, _) => Count();
        VisibleChanged += (_, _) => refresh.Enabled = Visible;
        ShowTab("Rules");
    }

    private void Try(Action action) { try { action(); } catch (Exception e) { links.Error(e); } }

    /// <summary>Called when the screen opens from the menu or a button.</summary>
    public void Open()
    {
        _ = Load(false);
        Rebuild();
    }

    public void ShowTab(string name)
    {
        // These pages show the saved values every time they open.
        void Fill(System.Windows.Forms.Panel page, Func<Control> content)
        {
            foreach (var old in page.Controls.Cast<Control>().ToArray()) old.Dispose();
            page.Controls.Add(content());
        }
        if (name == "New programs") Fill(newPage, links.NewPrograms);
        if (name == "Usage limits") Fill(limitsPage, () => links.Limits(() => tabs[name].Button.Focus()));
        if (name == "Monitoring & response") Fill(watchPage, WatchPage);
        pages.SuspendLayout();
        foreach (var (key, (page, button)) in tabs)
        {
            page.Visible = key == name;
            button.Active = key == name;
        }
        pages.ResumeLayout(true);
    }

    private Control WatchPage()
    {
        var content = new Card([-1], -1, 38) { Margin = Padding.Empty };
        var editor = new MonitoringOptions(links.Options(), lists: false);
        content.Controls.Add(editor);
        var foot = Theme.Layout([-1, 130], -1);
        var saved = Label("", 9.5f);
        saved.ForeColor = Mint;
        saved.TextAlign = ContentAlignment.MiddleRight;
        foot.Controls.Add(saved);
        foot.Controls.Add(Side(new("Save changes", () => Try(() => { links.SaveOptions(editor.Read()); saved.Text = "Saved"; }), ButtonLook.Primary)));
        content.Controls.Add(foot);
        return content;
    }

    /// <summary>Reads the rules again and selects one of them.</summary>
    public async Task Reload(string? select)
    {
        while (reading) await Task.Delay(50);
        await Load(true);
        if (select == null || IsDisposed) return;
        shown = all.FirstOrDefault(l => l.Rule is { Source: RuleSource.Local } r && r.Id.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? shown;
        ClearFilters();
        Filter();
    }

    public int LearnedCount => all.Count(l => l.Rule?.Learned == true);
    public bool ControlInstalled => state?.ControlInstalled == true;
    public void ShowLearned()
    {
        ShowTab("Rules");
        ClearFilters();
        kinds.SelectedIndex = 6;
    }
    /// <summary>Shows the current state again when the New programs tab is open.</summary>
    public void RefreshNew() { if (newPage.Visible) ShowTab("New programs"); }

    /// <summary>While Windows asks for approval, no second change can start.</summary>
    public void Busy(string? text)
    {
        busy = text != null;
        if (text != null) source.Text = text;
        else ShowSource();
        ShowForm();
        ShowSide();
    }
    private bool busy;

    private void ClearFilters()
    {
        search.Text = "";
        kinds.SelectedIndex = owners.SelectedIndex = 0;
        badOnly.Active = false;
    }

    private async Task Load(bool now)
    {
        if (reading || !now && state != null && Environment.TickCount64 - readAt < 60000) return;
        reading = true;
        again.Enabled = false;
        source.Text = "Reading the rules on this PC…";
        try
        {
            state = await Task.Run(links.Read);
            readAt = Environment.TickCount64;
            if (IsDisposed) return;
            ShowSource();
        }
        catch (Exception e)
        {
            if (IsDisposed) return;
            source.Text = "The firewall rules could not be read: " + e.Message;
        }
        finally { reading = false; if (!IsDisposed) again.Enabled = true; }
        Rebuild();
    }

    private void ShowSource()
    {
        if (state is not { } s) return;
        source.Text = $"Read from this PC at {s.Time.LocalDateTime:HH:mm:ss}  •  Windows Firewall: {s.Rules.Length:N0} rules  •  Windows Firewall Control: {(s.ControlInstalled ? $"found, manages {s.Rules.Count(r => r.Owner == RuleOwner.FirewallControl):N0}" : "not found")}" +
            (s.OutgoingBlocked is { } blocked ? $"  •  Outgoing without a rule: {(blocked ? "blocked" : "allowed")}" : "");
        hints.SetToolTip(source, source.Text);
    }

    private static string OwnerName(RuleOwner owner) => Owners[(int)owner];

    private static Line Describe(AlertRule r)
    {
        string name = r.Kind is AlertKind.Connects or AlertKind.Starts ? FileName(r.Target) : r.Target;
        if (r.Program != null) name += $" ({FileName(r.Program)})";
        string what = r.Kind switch { AlertKind.Connects => "Outgoing", AlertKind.Address => "IP address", AlertKind.Starts => "Program starts", _ => "File or registry" };
        string? file = r.Kind is AlertKind.Connects or AlertKind.Starts ? r.Target : r.Program;
        if (file != null && !Path.IsPathFullyQualified(file)) file = null;
        return new(r, null, name, "Alert", what, Owners[0], file, string.Join(' ', name, r.Target, r.Program, "Alert", what, Owners[0]));
    }

    private static Line Describe(FirewallRule r)
    {
        string? program = r.File ?? r.Program;
        string name = program == null || r.Service != null || r.Package != null ? r.Name : program.Equals("System", StringComparison.OrdinalIgnoreCase) ? "System" : FileName(program);
        string ports = string.Join(", ", r.Incoming ? r.LocalPorts : r.RemotePorts);
        string what = (r.Incoming ? "Incoming" : "Outgoing") + (r.Protocol == "Any" ? "" : ", " + r.Protocol) + (ports.Length > 0 ? " " + ports : "");
        string owner = OwnerName(r.Owner);
        return new(null, r, name, r.Action, what, owner, r.File, string.Join(' ', name, r.Name, program, r.Service, r.Package, r.Action, what, owner, r.Group,
            string.Join(' ', r.RemoteAddresses), string.Join(' ', r.LocalPorts), string.Join(' ', r.RemotePorts)));
    }

    private static string FileName(string path) => path[(path.LastIndexOf('\\') + 1)..];

    private void Rebuild(Guid? select = null)
    {
        listed = links.Alerts().Rules;
        all = [.. listed.OrderByDescending(r => r.Created).Select(Describe),
            .. (state?.Rules ?? []).Select(Describe).OrderBy(l => l.AppliesTo, StringComparer.CurrentCultureIgnoreCase)];
        int bad = all.Count(l => l.Bad);
        badOnly.Text = $"Invalid or duplicate ({bad:N0})";
        undo.Visible = deleted != null;
        if (select is { } id) shown = all.FirstOrDefault(l => l.Alert?.Id == id);
        counted = (-1, -1);
        Count();
        Filter();
    }

    // New alerts per rule. The reason of an alert names its rule.
    private void Count()
    {
        if (!links.Alerts().Rules.SequenceEqual(listed)) { Rebuild(); return; }
        if (links.Monitor() is not { } monitor) return;
        var now = (monitor.AlertCount, links.Reviews.Version);
        if (now == counted) return;
        counted = now;
        waiting = monitor.SnapshotEvents().Where(e => e.Reason != null && links.Reviews.State(e) == AlertState.ToReview)
            .GroupBy(e => e.Reason!).ToDictionary(g => g.Key, g => g.Count());
        grid.Invalidate();
        ShowSide();
    }

    private void Filter()
    {
        string[] terms = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<Line> found = all.Where(l => terms.All(t => t[0] == '!' ? t.Length == 1 || !l.Text.Contains(t[1..], StringComparison.OrdinalIgnoreCase) :
            l.Text.Contains(t, StringComparison.OrdinalIgnoreCase)));
        if (kinds.SelectedIndex == 6) found = found.Where(l => l.Rule?.Learned == true);
        else if (kinds.SelectedIndex == 5) found = found.Where(l => !l.On);
        else if (kinds.SelectedIndex == 4) found = found.Where(l => l.Rule?.Until != null);
        else if (kinds.SelectedIndex > 0) found = found.Where(l => l.Action == kinds.Text);
        if (owners.SelectedIndex > 0) found = found.Where(l => l.Owner == owners.Text);
        if (badOnly.Active) found = found.Where(l => l.Bad);
        if (sorted >= 0)
        {
            string Key(Line l) => Cell(l, sorted);
            found = descending ? found.OrderByDescending(Key, StringComparer.CurrentCultureIgnoreCase) : found.OrderBy(Key, StringComparer.CurrentCultureIgnoreCase);
        }
        filling = true;
        try
        {
            lines = [.. found];
            int first = grid.FirstDisplayedScrollingRowIndex;
            grid.RowCount = lines.Length;
            grid.Visible = lines.Length > 0;
            nothing.Visible = lines.Length == 0;
            nothing.Text = reading && state == null ? "Reading the rules on this PC…" : "No rules match these filters.";
            int at = shown == null ? -1 : Array.FindIndex(lines, l => l.Id.Equals(shown.Id));
            bool moved = at < 0;
            if (moved) at = 0;
            shown = lines.Length == 0 ? null : lines[at];
            if (lines.Length > 0)
            {
                if (grid.CurrentCell?.RowIndex != at) grid.CurrentCell = grid[0, at];
                grid.Rows[at].Selected = true;
                if (!moved && first >= 0 && first < lines.Length && at >= first && at < first + grid.DisplayedRowCount(false)) grid.FirstDisplayedScrollingRowIndex = first;
            }
        }
        finally { filling = false; }
        int alerts = all.Count(l => l.Alert != null);
        counts.Text = $"{lines.Length:N0} of {all.Length:N0} shown  •  {alerts:N0} alert rule{(alerts == 1 ? "" : "s")}";
        if (links.Alerts().Problem is { } problem) { counts.Text = problem; hints.SetToolTip(counts, problem); }
        export.Enabled = lines.Length > 0;
        grid.Invalidate();
        ShowSide();
    }

    private void SetupGrid()
    {
        grid.ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Soft, SelectionBackColor = Theme.Panel, Font = Face(9) };
        grid.DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink, Font = Face(9.5f) };
        grid.RowTemplate.Height = 27;
        foreach (var (text, weight, least) in new[] { ("Applies to", 33, 120), ("Rule", 9, 46), ("What", 21, 90), ("Lasts", 12, 66), ("Status", 13, 68), ("Managed by", 21, 80) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = text, FillWeight = weight, MinimumWidth = least, SortMode = DataGridViewColumnSortMode.Programmatic });
        grid.CellValueNeeded += (_, e) => { if (e.RowIndex < lines.Length) e.Value = Cell(lines[e.RowIndex], e.ColumnIndex); };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= lines.Length || e.CellStyle == null) return;
            var line = lines[e.RowIndex];
            if (e.ColumnIndex == 0) e.CellStyle.Padding = new(Theme.ShowIcons ? LogicalToDeviceUnits(26) : 0, 0, 0, 0);
            if (!line.On) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Soft;
            else if (e.ColumnIndex == 1) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = line.Action switch { "Alert" => Blue, "Block" => Orange, "Allow" => Mint, _ => Soft };
            else if (e.ColumnIndex == 4 && (line.Bad || Waiting(line) > 0 || Gap(line) != null)) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Orange;
        };
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= lines.Length || e.ColumnIndex != 0 || !Theme.ShowIcons || e.Graphics == null) return;
            e.Paint(e.ClipBounds, DataGridViewPaintParts.All);
            int size = LogicalToDeviceUnits(18);
            IconCache.Paint(e.Graphics, links.Icon(lines[e.RowIndex].File), new(e.CellBounds.X + LogicalToDeviceUnits(4), e.CellBounds.Y + (e.CellBounds.Height - size) / 2, size, size));
            e.Handled = true;
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < lines.Length) e.ToolTipText = e.ColumnIndex == 0 ? lines[e.RowIndex].File ?? lines[e.RowIndex].AppliesTo : Cell(lines[e.RowIndex], e.ColumnIndex);
        };
        void Choose()
        {
            if (filling || grid.CurrentCell is not { } cell || cell.RowIndex >= lines.Length) return;
            shown = lines[cell.RowIndex];
            ShowSide();
        }
        // The selection can change just before the current row does, so both are needed.
        grid.SelectionChanged += (_, _) => Choose();
        grid.CurrentCellChanged += (_, _) => Choose();
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && shown?.Alert is { } rule) New(rule.Kind, rule.Target, rule.Program, rule); };
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            descending = sorted == e.ColumnIndex && !descending;
            sorted = e.ColumnIndex;
            foreach (DataGridViewColumn column in grid.Columns)
                column.HeaderCell.SortGlyphDirection = column.Index != sorted ? SortOrder.None : descending ? SortOrder.Descending : SortOrder.Ascending;
            Filter();
        };
    }

    private int Waiting(Line line) => line.Alert is { On: true } rule ? waiting.GetValueOrDefault(rule.Reason) : 0;

    // Why an alert rule cannot work at the moment.
    private string? Gap(Line line)
    {
        if (line.Alert is not { On: true } rule) return null;
        if (links.Monitor() is not { } monitor) return "Not recording";
        var need = rule.Kind switch
        {
            AlertKind.Starts => OperationCategory.ProcessThread,
            AlertKind.Resource => AlertRule.IsRegistry(AlertRule.Normalize(rule.Target, null)) ? OperationCategory.Registry : OperationCategory.File,
            _ => OperationCategory.Network
        };
        if (!monitor.Options.Enabled(need)) return "Not monitored";
        return rule.Kind != AlertKind.Resource || monitor.SeesResources ? null : "Needs administrator";
    }

    private string Cell(Line line, int column) => column switch
    {
        0 => line.AppliesTo, 1 => line.Action, 2 => line.What, 3 => Lasts(line.Rule?.Until), 5 => line.Owner,
        _ => line.Late ? "Not ended" : line.Rule is { Readable: false } ? "Not readable" : !line.On ? "Off" : line.Rule is { Missing: true } ? "Invalid" : line.Rule is { Duplicate: true } ? "Duplicate" :
            Waiting(line) is > 0 and var n ? $"{n:N0} new" : Gap(line) ?? "On"
    };

    internal static string Lasts(DateTimeOffset? until)
    {
        if (until is not { } end) return "Always";
        var left = end - DateTimeOffset.UtcNow;
        return left <= TimeSpan.Zero ? "Ending" : left.TotalMinutes < 100 ? $"{Math.Ceiling(left.TotalMinutes):N0} min left" : $"{Math.Ceiling(left.TotalHours):N0} h left";
    }

    private static string Say(FirewallRule r)
    {
        if (!r.Readable) return "This rule is stored in a form the monitor does not understand.";
        string who = r.Service != null ? "this Windows service" : r.Package != null ? "this app" : r.Program != null ? "this program" : "any program";
        string text = (r.Action, r.Incoming) switch
        {
            ("Allow", true) => $"Lets other devices connect to {who}.",
            ("Allow", false) => $"Lets {who} connect out.",
            ("Block", true) => $"Stops other devices from connecting to {who}.",
            ("Block", false) => $"Stops {who} from connecting out.",
            _ => $"Action “{r.Action}” for {who}."
        };
        return text + (r.Limited ? " Only under the conditions below." : "");
    }

    private static string Say(AlertRule r) => r.Kind switch
    {
        AlertKind.Connects => "Alerts you when this program connects to the network.",
        AlertKind.Address => $"Alerts you when {(r.Program == null ? "any program" : FileName(r.Program))} connects to this address.",
        AlertKind.Starts => "Alerts you when this program starts.",
        _ => "Alerts you when a program uses this path. It cannot block access."
    };

    private void ShowSide()
    {
        side.Visible = shown != null;
        if (shown is not { } line) return;
        void Set(Control c, string text) { if (c.Text != text) c.Text = text; }
        int news = Waiting(line);
        Set(title, line.AppliesTo);
        hints.SetToolTip(title, line.AppliesTo);
        Set(say, line.Alert != null ? Say(line.Alert) : Say(line.Rule!));
        string? gap = Gap(line);
        string about = line.Alert != null ? gap switch
            {
                "Not recording" => "Activity recording is not running, so this rule cannot alert you now.",
                "Not monitored" => "This kind of activity is turned off under Monitoring & response, so this rule cannot alert you.",
                "Needs administrator" => "Windows reports file and registry use only with administrator access, so this rule cannot alert you now.",
                _ => line.Alert.Kind == AlertKind.Starts ? "Programs that run for less than a moment can be missed with standard access." : "Created in this monitor. It is not a firewall rule."
            }
            : line.Late ? "This timed rule should have ended. Its scheduled task did not run. You can delete it here."
            : line.Rule is { Missing: true } ? "The program file no longer exists, so this rule does nothing now."
            : line.Rule is { Duplicate: true } ? "Another rule that is on does exactly the same thing."
            : line.Rule!.Owner == RuleOwner.Policy ? "Set by an organization policy, so it can only be viewed." : line.Rule.Owner == RuleOwner.Monitor ? (line.Rule.Learned ? "Created by learning mode of this monitor." : "Created by this monitor.") + (line.Rule.Until is { } end ? $" Ends {end.LocalDateTime:g}." : "")
            : "Not created by this monitor. Changing it asks you first and saves a backup.";
        Set(note, about);
        note.ForeColor = line.Bad || gap != null ? Orange : Soft;
        hints.SetToolTip(note, about);
        float room = news > 0 ? LogicalToDeviceUnits(36) : 0;
        if (side.RowStyles[3].Height != room) side.RowStyles[3].Height = room;
        review.Visible = news > 0;
        Set(review, $"Review {news:N0} new");
        Set(detail, line.Alert != null ? Details(line.Alert) : Details(line.Rule!));
        edit.Enabled = flip.Enabled = remove.Enabled = line.Alert != null || !busy && line.Rule is { Readable: true, Source: RuleSource.Local };
        Set(remove, line.Rule is { Owner: RuleOwner.Monitor, Action: "Block" } ? "Unblock" : "Delete");
        Set(flip, line.On ? "Turn off" : "Turn on");
        location.Enabled = line.File != null && line.Rule is not { Missing: true };
    }

    private static string Details(AlertRule r)
    {
        var text = new StringBuilder();
        text.AppendLine((r.Kind switch { AlertKind.Address => "Address: ", AlertKind.Resource => "Path: ", _ => "Program: " }) + r.Target);
        if (r.Kind == AlertKind.Address) text.AppendLine("Program: " + (r.Program ?? "Any"));
        if (r.Created > DateTimeOffset.UnixEpoch) text.AppendLine("Created: " + r.Created.LocalDateTime.ToString("g", CultureInfo.CurrentCulture));
        if (r.Kind is AlertKind.Connects or AlertKind.Starts && !r.Target.Contains('\\')) text.AppendLine("Any program with this file name matches, wherever it is.");
        return text.ToString();
    }

    private static string Details(FirewallRule r)
    {
        var text = new StringBuilder();
        void Add(string name, string? value) { if (!string.IsNullOrEmpty(value)) text.AppendLine($"{name}: {value}"); }
        static string List(IEnumerable<string> items, string any) => string.Join(", ", items) is { Length: > 0 } joined ? joined : any;
        Add("Name", r.Name);
        Add("Program", r.File ?? r.Program ?? "Any");
        Add("Service", r.Service);
        Add("App package", r.Package);
        Add("Direction", r.Incoming ? "Incoming" : "Outgoing");
        Add("Protocol", r.Protocol);
        Add("Ports on this PC", List(r.LocalPorts, "Any"));
        Add("Ports on the other side", List(r.RemotePorts, "Any"));
        Add("Addresses on this PC", List(r.LocalAddresses, "Any"));
        Add("Addresses on the other side", List(r.RemoteAddresses, "Any"));
        Add("Networks", List(r.Profiles, "All"));
        Add("Other conditions", List(r.Other, ""));
        Add("Group", r.Group);
        Add("Description", r.Description);
        Add("Rule ID", r.Id);
        return text.ToString();
    }

    /// <summary>Opens the form with a suggestion. Nothing is created until the user presses the button.</summary>
    public void New(AlertKind kind, string target, string? program, AlertRule? edit = null)
    {
        ShowTab("Rules");
        editing = edit;
        formTitle.Text = edit == null ? "New rule" : "Edit alert rule";
        formSave.Text = edit == null ? "Add alert" : "Save alert";
        formTarget.Text = target;
        formProgram.Text = program ?? "";
        formKind.SelectedIndex = Array.FindIndex(Kinds, k => k.Kind == kind);
        card.RowStyles[2].Height = LogicalToDeviceUnits(140);
        form.Visible = true;
        ShowForm();
        formTarget.Focus();
        formTarget.SelectAll();
    }

    private void ShowForm()
    {
        var (kind, _, ask, help) = Kinds[Math.Max(0, formKind.SelectedIndex)];
        formTarget.PlaceholderText = ask;
        formProgram.Enabled = kind == AlertKind.Address;
        formProgram.PlaceholderText = kind == AlertKind.Address ? "Only this program (blank: every program)" : "";
        bool empty = formTarget.Text.Trim().Length == 0;
        string? problem = null;
        if (!empty) AlertRule.Create(kind, formTarget.Text, null, out problem);
        formHelp.Text = problem ?? help;
        formHelp.ForeColor = problem == null ? Soft : Orange;
        hints.SetToolTip(formHelp, formHelp.Text);
        formSave.Enabled = !empty && problem == null;
        // The firewall needs the exact file, not only a name.
        bool usable = formSave.Enabled && !busy && editing == null && (kind == AlertKind.Address || kind == AlertKind.Connects && Path.IsPathFullyQualified(formTarget.Text.Trim().Trim('"')));
        formBlock.Enabled = formAllow.Enabled = usable;
        formBlock.Visible = formAllow.Visible = kind is AlertKind.Address or AlertKind.Connects && editing == null;
    }

    private void SaveForm()
    {
        var kind = Kinds[formKind.SelectedIndex].Kind;
        if (AlertRule.Create(kind, formTarget.Text, formProgram.Text, out string? problem) is not { } rule)
        {
            formHelp.Text = problem;
            formHelp.ForeColor = Orange;
            return;
        }
        var file = links.Alerts();
        if (editing is { } old) file.Replace(rule = rule with { Id = old.Id, On = old.On, Created = old.Created });
        else rule = file.Add(rule);
        CloseForm();
        // The new rule must be visible, whatever was filtered.
        ClearFilters();
        Rebuild(rule.Id);
        grid.Focus();
    }

    private void Firewall(bool block)
    {
        var kind = Kinds[formKind.SelectedIndex].Kind;
        if (AlertRule.Create(kind, formTarget.Text, formProgram.Text, out string? problem) is not { } rule) { formHelp.Text = problem; return; }
        links.Actions.Add(block, kind == AlertKind.Address ? rule.Program : rule.Target, kind == AlertKind.Address ? rule.Target : null);
    }

    public void CloseForm()
    {
        editing = null;
        form.Visible = false;
        card.RowStyles[2].Height = 0;
    }

    private void Delete()
    {
        if (shown?.Rule is { } stored) { links.Actions.Delete(stored); return; }
        if (shown?.Alert is not { } rule) return;
        if (editing?.Id == rule.Id) CloseForm();
        links.Alerts().Remove(rule.Id);
        deleted = rule;
        Rebuild();
    }

    private void Browse()
    {
        var owner = FindForm();
        var kind = Kinds[formKind.SelectedIndex].Kind;
        if (kind == AlertKind.Resource)
        {
            using var folder = new FolderBrowserDialog { Description = "Choose a folder. You can also type a file or registry key.", UseDescriptionForTitle = true };
            if (folder.ShowDialog(owner) == DialogResult.OK) formTarget.Text = folder.SelectedPath;
            return;
        }
        using var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*", Title = "Choose a program" };
        if (dialog.ShowDialog(owner) == DialogResult.OK) (kind == AlertKind.Address ? formProgram : formTarget).Text = dialog.FileName;
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "List shown now (*.csv)|*.csv|Rules of this monitor, for import (*.json)|*.json", FileName = $"rules-{DateTime.Now:yyyyMMdd-HHmmss}", AddExtension = true };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        if (dialog.FilterIndex == 2) File.WriteAllText(dialog.FileName, RuleExchange.Write(links.Alerts().Rules, state?.Rules ?? []));
        else File.WriteAllText(dialog.FileName, Csv(), new UTF8Encoding(true));
    }

    /// <summary>The rules shown now, in the order shown now.</summary>
    internal string Csv()
    {
        var text = new StringBuilder("AppliesTo,Rule,What,Status,ManagedBy,Name,Program,Service,Package,Protocol,LocalPorts,RemotePorts,LocalAddresses,RemoteAddresses,Networks,OtherConditions,Group,Description,RuleId\r\n");
        foreach (var l in lines)
        {
            var r = l.Rule;
            static string? List(IEnumerable<string>? items) => items == null ? null : string.Join("; ", items);
            text.AppendLine(string.Join(",", new[] { l.AppliesTo, l.Action, l.What, Cell(l, 4), l.Owner, r?.Name ?? l.Alert!.Reason, r != null ? r.File ?? r.Program : l.File ?? l.Alert!.Program,
                r?.Service, r?.Package, r?.Protocol, List(r?.LocalPorts), List(r?.RemotePorts), List(r?.LocalAddresses), List(r?.RemoteAddresses), List(r?.Profiles), List(r?.Other),
                r?.Group, r?.Description, r?.Id ?? l.Alert!.Id.ToString() }.Select(BehaviorRules.CsvCell)));
        }
        return text.ToString();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { refresh.Dispose(); hints.Dispose(); }
        base.Dispose(disposing);
    }
}
