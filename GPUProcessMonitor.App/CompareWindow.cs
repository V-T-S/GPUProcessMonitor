using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed class Overview(Snapshot data)
{
    public readonly DateTimeOffset Time = data.Timestamp;
    private readonly Dictionary<AdapterId, double?[]> devices = data.Adapters.ToDictionary(a => a.Device.Id,
        a => new double?[] { a.Dedicated, a.Shared, a.Utilization,
            a.Engines.Where(e => e.Engine.Type.Equals("Copy", StringComparison.OrdinalIgnoreCase)).Max(e => (double?)e.Percent) });
    private readonly double? down = data.Network.Any(p => p.DownloadBps.HasValue) ? data.Network.Sum(p => p.DownloadBps) : null;
    private readonly double? up = data.Network.Any(p => p.UploadBps.HasValue) ? data.Network.Sum(p => p.UploadBps) : null;
    private readonly long? used = data.Ram?.Total - data.Ram?.Available;
    private readonly double? cpu = data.Cpu, read = data.DiskRead, write = data.DiskWrite;
    internal readonly long? Threads = data.Ram?.Processes.Sum(p => (long)p.Threads);
    internal readonly long? Handles = data.Ram?.Processes.Sum(p => (long)p.Handles);
    public double?[] Values(AdapterId? id)
    {
        var gpu = id is {} key ? devices.GetValueOrDefault(key) : null;
        return [down, up, gpu?[0], gpu?[1], gpu?[2], gpu?[3], used, null, cpu, null, read, write, Threads, null, Handles, null];
    }
}

internal sealed partial class CompareWindow : Form
{
    private readonly Queue<Overview> history;
    private readonly ComboBox range = Combo("History", "60 sec", "5 min", "15 min", "60 min");
    private readonly TextBox search = new() { PlaceholderText = "Name, PID, IP or DNS", BackColor = Raised,
        ForeColor = Ink, Anchor = AnchorStyles.Left | AnchorStyles.Right, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label device = Theme.Label("", 10), status = Theme.Label("", 9);
    private readonly Label[] totals = new Label[8], details = new Label[8];
    private readonly Trace[] charts = new Trace[8];
    private readonly Ranking[] tables = new Ranking[9];
    private readonly PanelSurface split = new(false), cards = new(true);
    private readonly ComboBox preset = Combo("Panels", "GPU + network", "CPU + disk", "CPU, RAM, disk, GPU", "All 8 panels", "Custom");
    private readonly bool[] active = new bool[8];
    private readonly Button four = Theme.Button("Four tables"), one = Theme.Button("One table");
    private Snapshot? current;
    private Adapter? adapter;
    private ProcessKey? selection;
    private bool combined;

    private IconCache? icons;
    private readonly Button inspect = Theme.Button("Details…");
    private Entry? chosen;
    private readonly Action<string> showPeers;
    private readonly Action<ProcessKey?>? activity;
    private void Connections(Entry entry) => showPeers($"pid:{entry.Key.Pid}");
    // Set when this is a screen of the new window: details open in that window too.
    private readonly Action<Entry>? openDetails;
    private void Inspect(Entry entry)
    {
        if (openDetails != null) { openDetails(entry); return; }
        var dialog = new ProcessDetails(entry, current?.Timestamp, Connections, activity);
        if (Owner?.ShowInTaskbar == false) { dialog.StartPosition = FormStartPosition.Manual; dialog.Location = Location; }
        dialog.Show(TopLevelControl as Form ?? this);
    }

    public CompareWindow(Queue<Overview> history, Action<string> showPeers, bool remember, Action<ProcessKey?> showMap, bool embedded = false, Action<ProcessKey?>? activity = null, Action<Entry>? openDetails = null)
    {
        this.history = history;
        this.showPeers = showPeers;
        this.activity = activity;
        this.openDetails = openDetails;
        HandleCreated += (_, _) => icons ??= new IconCache(this);
        Disposed += (_, _) => icons?.Dispose();
        Text = "GPU Monitor   /   Compare";
        Font = Face(10);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Background;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new(1020, 590);
        ClientSize = new(Math.Min(1560, (Screen.PrimaryScreen?.WorkingArea.Width ?? 1440) - 40), 720);
        var layout = Theme.Layout([-1], 48, 202, 10, 48, -1, 30);
        layout.Padding = new(10, 4, 10, 4);
        Controls.Add(layout);
        var top = Theme.Layout([152,-1,140,208,110], -1);
        top.Controls.Add(Grip = Theme.Label(embedded && openDetails == null ? "⠿ Resources" : "Compare", embedded && openDetails == null ? 15 : 17, true));
        top.Controls.Add(device);
        var customize = Theme.Button("Choose panels…");
        top.Controls.Add(customize);
        top.Controls.Add(preset);
        top.Controls.Add(range);
        layout.Controls.Add(top);
        layout.Controls.Add(cards);
        var divider = new System.Windows.Forms.Panel { Cursor = Cursors.HSplit, Dock = DockStyle.Fill,
            Margin = Padding.Empty, AccessibleName = "Resize charts and tables" };
        layout.Controls.Add(divider);
        var tools = Theme.Layout(embedded ? [105,103,90,89,90,-1,155,180] : [120,110,100,96,112,-1,147,196], -1);
        tools.Controls.Add(Theme.Label("Processes", 13, true));
        tools.Controls.Add(four);
        tools.Controls.Add(one);
        inspect.Enabled = false;
        inspect.Click += (_, _) => { if (chosen != null) Inspect(chosen); };
        tools.Controls.Add(inspect);
        var map = Theme.Button(embedded ? "Map" : "World map");
        map.Click += (_, _) => showMap(embedded && chosen?.Key.Verified == true ? chosen.Key : null);
        tools.Controls.Add(map);
        tools.Controls.Add(Theme.Label("Name, PID, IP or DNS", 9), 6, 0);
        tools.Controls.Add(search, 7, 0);
        layout.Controls.Add(tools);
        var host = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        layout.Controls.Add(host);
        host.Controls.Add(split);
        status.ForeColor = Soft;
        layout.Controls.Add(status);
        string[] names = ["Network", "GPU memory", "GPU activity", "System RAM", "CPU", "Disk • HDD / SSD", "Threads", "Handles"];
        Color[] colors = [Blue, Purple, Mint, Orange, Color.FromArgb(255,142,153),
            Color.FromArgb(97,220,239), Color.FromArgb(192,220,119), Color.FromArgb(239,162,223)];
        var panels = new TableLayoutPanel[8];
        var sections = new TableLayoutPanel[8];
        for (int i = 0; i < 8; i++)
        {
            var card = panels[i] = Theme.Layout([-1], 28, 42, 26, -1);

            card.BackColor = Theme.Panel;
            card.Margin = new(4);
            card.Padding = new(12, 6, 12, 8);
            var title = Theme.Label(names[i], 11, true);
            Theme.TraceLabel(title,i,colors[i]);
            card.Controls.Add(title);
            card.Controls.Add(totals[i] = Theme.Label("—", 18, true));
            card.Controls.Add(details[i] = Theme.Label("", 9));
            details[i].ForeColor = Soft;
            card.Controls.Add(charts[i] = new Trace(colors[i]));
            var section = sections[i] = Theme.Layout([-1], 34, -1);
            section.Margin = new(4, 0, 4, 0);
            section.BackColor = Theme.Panel;
            var caption = Theme.Label("   " + names[i] + (i == 1 ? " (MiB)" : ""), 10, true);
            Theme.TraceLabel(caption,i,colors[i]);
            section.Controls.Add(caption);
            section.Controls.Add(tables[i] = new Ranking(i, Choose, Inspect, Connections, showMap, path => icons?.Get(path)));
            cards.Register(i, card, title);
            split.Register(i, section, caption);
        }
        host.Controls.Add(tables[8] = new Ranking(8, Choose, Inspect, Connections, showMap, path => icons?.Get(path)));
        ConfigureLayout(layout, divider, customize, names, panels, remember, embedded);
        four.Click += (_, _) => Mode(false);
        one.Click += (_, _) => Mode(true);
        search.TextChanged += (_, _) => RefreshRows();
        range.SelectedIndexChanged += (_, _) => Plot();
        Mode(combined);
        if (!embedded) Shown += (_, _) => Theme.DarkTitle(this);
    }

    public void ShowAllPanels()
    {
        preset.SelectedIndex = 3;
        Mode(false);
    }

    private void Mode(bool single)
    {
        combined = single;
        split.Visible = !single;
        tables[8].Visible = single;
        four.ForeColor = single ? Soft : Mint;
        one.ForeColor = single ? Mint : Soft;
        RefreshRows();
    }

    private void Choose(Entry entry)
    {
        chosen = entry;
        inspect.Enabled = true;
        selection = entry.Key;
        foreach (var t in tables) t.Highlight(selection);
    }

    private void RefreshRows()
    {
        if (current == null) return;
        var rows = new Dictionary<(ProcessKey,int), Entry>();
        Entry Get(ProcessKey key, string name, int source)
        {
            var identity = (key, key.Verified ? 0 : source);
            if (!rows.TryGetValue(identity, out var row)) rows[identity] = row = new(key, name);
            return row;
        }
        foreach (var p in current.Network) Get(p.Info.Key, p.Info.Name, 1).Net = p;
        if (adapter != null)
            foreach (var p in adapter.Processes) Get(p.Info.Key, p.Info.Name, 2).Gpu = p;
        if (current.Ram != null)
            foreach (var p in current.Ram.Processes)
            {
                var row = Get(p.Key, p.Name, 3);
                row.SystemRow = p;
                row.Ram = p.WorkingSet;
                row.RamPath = p.Path;
            }
        foreach (var table in tables) table.PrunePins(rows);
        var query = search.Text.Trim();
        var filtered = rows.Values.Where(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || r.Key.Pid.ToString().Contains(query) || r.Addresses.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selection is { Verified: true }) chosen = filtered.FirstOrDefault(r => r.Key == selection);
        else chosen = null;
        inspect.Enabled = chosen != null;
        for (int i = 0; i < tables.Length; i++)
            if (combined ? i == 8 : i < 8 && active[i]) tables[i].Present(filtered, selection);
    }

    private static string GiB(long? n) => n.HasValue ? $"{n / 1073741824d:N2} GiB" : "—";
    public void Present(Snapshot data, Adapter? gpu)
    {
        current = data;
        adapter = gpu;
        device.Text = $"{gpu?.Device.Name ?? "No GPU"}     •     {data.Timestamp.LocalDateTime:HH:mm:ss}";
        var values = history.LastOrDefault()?.Values(gpu?.Device.Id);
        totals[0].Text = "↓ " + ProcessTable.Speed(values?[0]);
        details[0].Text = "↑ " + ProcessTable.Speed(values?[1]) + "   upload";
        if (values?[0] == null && data.NetworkStatus.StartsWith("Network rates need elevated", StringComparison.Ordinal))
        {
            totals[0].Text = "Rates unavailable";
            details[0].Text = openDetails != null ? "Needs administrator access" : "Choose Enable rates… on the dashboard";
        }
        totals[1].Text = GiB(gpu?.Dedicated);
        details[1].Text = $"of {GiB(gpu?.Device.DedicatedCapacity)}   •   Shared {GiB(gpu?.Shared)}";
        totals[2].Text = Rate(gpu?.Utilization);
        details[2].Text = $"Busiest engine   •   Copy {Rate(values?[5])}";
        totals[3].Text = GiB(data.Ram?.Total - data.Ram?.Available);
        details[3].Text = $"of {GiB(data.Ram?.Total)}   •   Available {GiB(data.Ram?.Available)}";
        totals[4].Text = Rate(data.Cpu);
        details[4].Text = $"{Environment.ProcessorCount} logical processors   •   Total utilization";
        totals[5].Text = "R   " + ProcessTable.Speed(data.DiskRead);
        details[5].Text = "Write   " + ProcessTable.Speed(data.DiskWrite) +
            (data.DiskTracing ? "   •   All disks" : "   •   PID rates unavailable");
        totals[6].Text = values?[12]?.ToString("N0") ?? "—";
        details[6].Text = $"Across {data.Ram?.Processes.Length:N0} sampled processes";
        totals[7].Text = values?[14]?.ToString("N0") ?? "—";
        details[7].Text = "Open Windows object handles";
        status.Text = (values?[0] == null ? data.NetworkStatus + "   •   " : "") +
            (active[5] && !data.DiskTracing ? "Disk by process needs elevated tracing.   •   " : "") +
            "+ expands live IP rates. DNS names are possible matches. Drag titles to move and dividers to resize.";
        Plot();
        RefreshRows();
    }

    private void Plot()
    {
        if (current == null || range.SelectedIndex < 0) return;
        int[] seconds = [60,300,900,3600];
        double span = seconds[range.SelectedIndex];
        var points = history.Select(h => (X: 1 - (current.Timestamp - h.Time).TotalSeconds / span, H: h))
            .Where(p => p.X >= 0).Select(p => (p.X, p.H.Values(adapter?.Device.Id))).ToArray();
        for (int i = 0; i < charts.Length; i++) charts[i].UpdateTrace(points, i, span);
    }

    private sealed class Trace : Control
    {
        private readonly Color color;
        private (double X, double?[] Values)[] points = [];
        private int index;
        private double span;
        public Trace(Color color) { this.color = color; DoubleBuffered = true; Dock = DockStyle.Fill; }
        public void UpdateTrace((double,double?[])[] data, int i, double seconds)
        {
            points = data; index = i; span = seconds; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color trace=Theme.Accent(index,color);
            if(Theme.Style!=0 && Width>0 && Height>0)
            {
                using var gradient=new System.Drawing.Drawing2D.LinearGradientBrush(ClientRectangle,
                    Color.FromArgb(4,trace),Color.FromArgb(42,trace),90);
                e.Graphics.FillRectangle(gradient,ClientRectangle);
            }
            using var grid = new Pen(Line);
            for (int i = 1; i <= 4; i++) e.Graphics.DrawLine(grid, 0, i*(Height-1)/4, Width, i*(Height-1)/4);
            double max = index is 2 or 4 ? 100 : Math.Max(1, points.Select(p =>
                Math.Max(p.Values[index*2] ?? 0, p.Values[index*2+1] ?? 0)).DefaultIfEmpty().Max());
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            for (int j = 1; j >= 0; j--)
            {
                using var pen = new Pen(j == 0 ? trace : Soft, j == 0 ? 2 : 1);
                PointF? last = null;
                double prev = 0;
                foreach (var (x, values) in points)
                {
                    if (values[index*2+j] is not double v) { last = null; continue; }
                    PointF point = new((float)(x*(Width-3)), (float)(2+(Height-5)*(1-v/max)));
                    if (last.HasValue && (x-prev)*span <= 11)
                    {
                        if(Theme.Style!=0 && j==0)
                        {
                            using var glow=new Pen(Color.FromArgb(46,trace),5);
                            e.Graphics.DrawLine(glow,last.Value,point);
                        }
                        e.Graphics.DrawLine(pen, last.Value, point);
                    }
                    else e.Graphics.DrawEllipse(pen, point.X, point.Y, 1, 1);
                    last = point; prev = x;
                }
            }
        }
    }
}
