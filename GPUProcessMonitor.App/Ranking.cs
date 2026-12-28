using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed class Entry(ProcessKey key, string name)
{
    public ProcessKey Key => key;
    public string Name => name;
    public GpuProcess? Net, Gpu;
    private string? addresses;
    public string Addresses => addresses ??= NetworkRows.Summary(Net);
    public RamProcess? SystemRow;
    public long? Ram;
    public string? RamPath;
    public string? Path => Gpu?.Info.Path ?? Net?.Info.Path ?? RamPath;
    public double? Value(int col) => col switch
    {
        1 => Key.Pid, 2 => Net?.DownloadBps, 3 => Net?.UploadBps, 4 => Gpu?.Dedicated,
        5 => Gpu?.Shared, 6 => Gpu?.Utilization, 7 => Ram, 8 => SystemRow?.Cpu,
        9 => SystemRow?.ReadBps, 10 => SystemRow?.WriteBps, 11 => SystemRow?.Threads, 12 => SystemRow?.Handles, _ => null
    };
    public string Display(int col) => col switch
    {
        13 => Addresses, 0 => Name, 1 => Key.Pid.ToString(), 2 or 3 or 9 or 10 => ProcessTable.Speed(Value(col)),
        11 or 12 => Value(col)?.ToString("N0") ?? "—", 6 or 8 => Rate(Value(col)), _ => Value(col) is double b ? $"{b / 1048576:N1}" : "—"
    };
}

internal sealed class Ranking : ThemedGrid
{
    private readonly int kind;
    private readonly int[] fields;
    private Entry[] entries = [], parents = [];
    private readonly NetworkRows network = new();
    private void Toggle(int i)
    {
        if (i < 0 || i >= entries.Length || network[i] != null || entries[i].Net is not { } p) return;
        network.Toggle(p);
        Present(parents, selected);
        if (network.Expanded(p) && Rows[i].Displayed) FirstDisplayedScrollingRowIndex = i;
    }
    public Action ApplyIcons { get; private set; } = () => { };
    private int sort;
    private bool initialDisk;
    private bool descending = true;
    private ProcessKey? selected;
    private readonly List<ProcessKey> pins = [];
    private ProcessKey? drag;
    private Point origin;

    public void PrunePins(Dictionary<(ProcessKey,int),Entry> rows)
    {
        if (pins.Count != 0) pins.RemoveAll(key => !rows.ContainsKey((key, 0)));
    }

    private void Pin(ProcessKey key, int position)
    {
        if (!key.Verified) return;
        pins.Remove(key);
        if (position >= 0) pins.Insert(Math.Min(position, pins.Count), key);
        Present(parents, selected);
        if (RowCount > 0) FirstDisplayedScrollingRowIndex = 0;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        drag = null;
        var hit = HitTest(e.X, e.Y);
        if (e.Button == MouseButtons.Left && hit.Type == DataGridViewHitTestType.Cell &&
            hit.ColumnIndex == 0 && hit.RowIndex >= 0 && hit.RowIndex < entries.Length &&
            entries[hit.RowIndex].Key.Verified)
        {
            drag = entries[hit.RowIndex].Key;
            origin = e.Location;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var key = drag;
        drag = null;
        base.OnMouseUp(e);
        if (key == null || e.Button != MouseButtons.Left || !ClientRectangle.Contains(e.Location)
            || Math.Abs(e.Y - origin.Y) < SystemInformation.DragSize.Height) return;
        var hit = HitTest(e.X, e.Y);
        if (hit.Type == DataGridViewHitTestType.ColumnHeader) Pin(key.Value, 0);
        else if (hit.RowIndex >= 0) Pin(key.Value, hit.RowIndex);
    }

    public Ranking(int kind, Action<Entry> choose, Action<Entry> inspect, Action<Entry> connections, Action<ProcessKey?> showMap, Func<string?, Bitmap?> icon)
    {
        this.kind = kind;
        fields = kind switch { 0 => [0,1,2,3], 1 => [0,1,4,5], 2 => [0,1,6], 3 => [0,1,7],
            4 => [0,1,8], 5 => [0,1,9,10], 6 => [0,1,11], 7 => [0,1,12],
            _ => [0,1,2,3,13,4,5,6,7,8,9,10,11,12] };
        sort = fields[2];
        initialDisk = kind == 5;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BorderStyle = BorderStyle.None;
        BackgroundColor = Theme.Panel;
        EnableHeadersVisualStyles = false;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = false;
        ReadOnly = VirtualMode = DoubleBuffered = true;
        RowHeadersVisible = MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        GridColor = Raised;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        ColumnHeadersDefaultCellStyle = new() { BackColor = Raised, ForeColor = Soft, SelectionBackColor = Raised,
            Font = Face(8.5f,true), WrapMode = DataGridViewTriState.False };
        DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, Font = Face(9),
            SelectionBackColor = Theme.Selected, SelectionForeColor = Ink };
        ColumnHeadersHeight = 32;
        RowTemplate.Height = 29;
        string[] titles = ["Process","PID","Down","Up","VRAM","Shared","GPU","RAM (MiB)","CPU","Read","Write","Threads","Handles","Remote IPs"];
        foreach (int field in fields)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = titles[field],
                ToolTipText = field switch { 4 => "Dedicated GPU memory (MiB)", 5 => "Shared GPU memory (MiB)",
                    7 => "Working set (MiB)", _ => titles[field] },
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = field switch { 0 => 126, 13 => 160, 1 => 58, _ => 88 },
                SortMode = DataGridViewColumnSortMode.Programmatic,
                DefaultCellStyle = new() { Alignment = field is 0 or 13 ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight } });
        CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= entries.Length) return;
            int field = fields[e.ColumnIndex];
            e.Value = network[e.RowIndex] is { } ip ? field switch
            {
                0 => "↳ " + ip.Protocols, 2 => ProcessTable.Speed(ip.Down),
                3 => ProcessTable.Speed(ip.Up), 13 => LiveLatency.Label(ip), _ => ""
            } : entries[e.RowIndex].Display(field);
        };
        if (kind is 0 or 8)
        {
            CellMouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && e.ColumnIndex == 0 && e.X < LogicalToDeviceUnits(21)) Toggle(e.RowIndex);
            };
            CellFormatting += (_, e) =>
            {
                if (network[e.RowIndex] == null || e.CellStyle == null) return;
                e.CellStyle.BackColor = Theme.Background;
                e.CellStyle.ForeColor = Theme.Mint;
                if (e.ColumnIndex == 0) e.CellStyle.Padding = new(LogicalToDeviceUnits(10),0,0,e.CellStyle.Padding.Bottom);
            };
        }
        AllowUserToOrderColumns = AllowUserToResizeColumns = true;
        void Pad()
        {
            int footer = kind == 0 ? LogicalToDeviceUnits(19) : 0;
            RowTemplate.Height = LogicalToDeviceUnits(29) + footer;
            foreach (DataGridViewRow row in Rows) row.Height = RowTemplate.Height;
            foreach (DataGridViewColumn column in Columns)
            {
                int field = fields[column.Index];
                column.MinimumWidth = LogicalToDeviceUnits(field switch { 0 => 96, 1 => 48, 13 => 132, _ => 67 });
                column.DefaultCellStyle.Padding = new(field == 0 ? LogicalToDeviceUnits((kind is 0 or 8 ? 42 : 24) - (Theme.ShowIcons ? 0 : 20)) : 0, 0, 0, footer);
            }
        }
        ApplyIcons = () => { Pad(); Invalidate(); };
        if (kind == 0) RowPostPaint += (_, e) =>
        {
            if (e.RowIndex >= entries.Length) return;
            var bounds = new Rectangle(LogicalToDeviceUnits(5), e.RowBounds.Bottom - LogicalToDeviceUnits(22),
                ClientSize.Width - LogicalToDeviceUnits(28), LogicalToDeviceUnits(20));
            var row = entries[e.RowIndex];
            var line = network[e.RowIndex] is { } endpoint ? LiveLatency.Label(endpoint) : (row.Net != null && network.Expanded(row.Net)
                ? "IP addresses   •   Possible DNS names" : row.Addresses);
            TextRenderer.DrawText(e.Graphics, line, DefaultCellStyle.Font,
                bounds, Theme.Blue, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        };
        void FitColumns()
        {
            if (kind is not (0 or 1 or 5)) return;
            bool showPid = Width >= LogicalToDeviceUnits(317);
            if (Columns[1].Visible == showPid) return;
            Columns[1].Visible = showPid;
            Columns[0].MinimumWidth = LogicalToDeviceUnits(showPid ? 96 : 75);
            Columns[2].MinimumWidth = Columns[3].MinimumWidth = LogicalToDeviceUnits(showPid ? 67 : 61);
        }
        SizeChanged += (_,_) => FitColumns();
        HandleCreated += (_, _) => { Pad(); FitColumns(); };
        DpiChangedAfterParent += (_, _) => Pad();
        CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= entries.Length || e.Graphics == null) return;
            if (network[e.RowIndex] != null) return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            var entry = entries[e.RowIndex];
            int size = LogicalToDeviceUnits(16);
            if (kind is 0 or 8) network.Paint(this, e, entry.Net, LogicalToDeviceUnits(29));
            var rect = new Rectangle(e.CellBounds.Left + LogicalToDeviceUnits(kind is 0 or 8 ? 22 : 4),
                e.CellBounds.Top + (e.CellBounds.Height - size - (kind == 0 ? LogicalToDeviceUnits(19) : 0)) / 2, size, size);
            if (Theme.ShowIcons) IconCache.Paint(e.Graphics, icon(entry.Path), rect);
            if (pins.Contains(entry.Key))
            {
                using var marker = new SolidBrush(Theme.Orange);
                e.Graphics.FillRectangle(marker, e.CellBounds.Left, e.CellBounds.Top, LogicalToDeviceUnits(3), e.CellBounds.Height - 1);
            }
            e.Handled = true;
        };
        CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= entries.Length || e.ColumnIndex < 0) return;
            if (network[e.RowIndex] is { } ip) e.ToolTipText = LiveLatency.Label(ip) + "\nPossible DNS names";
            else if ((kind == 0 || fields[e.ColumnIndex] == 13 || kind == 8 && e.ColumnIndex == 0) &&
                entries[e.RowIndex].Net is { } net) e.ToolTipText = $"PID {net.Info.Key.Pid}   •   " + NetworkRows.Tip(net);
            else if (e.ColumnIndex == 0)
            {
                var entry = entries[e.RowIndex];
                e.ToolTipText = $"{entry.Name}   •   PID {entry.Key.Pid}\n{entry.Path ?? "Path unavailable"}\nDouble-click for details";
            }
        };
        CellClick += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < entries.Length) choose(entries[e.RowIndex]); };
        CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < entries.Length) inspect(entries[e.RowIndex]); };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Space && kind is 0 or 8 && CurrentCell != null)
            {
                e.SuppressKeyPress = true;
                Toggle(CurrentCell.RowIndex);
                return;
            }
            if (e.KeyCode != Keys.Enter || CurrentCell is not { RowIndex: var i } || i < 0 || i >= entries.Length) return;
            e.SuppressKeyPress = true;
            inspect(entries[i]);
        };
        var menu = new ContextMenuStrip { Renderer=new Dashboard.LayoutRenderer() };
        Disposed += (_, _) => menu.Dispose();
        Entry? target = null;
        var expand = menu.Items.Add("Expand IPs", null, (_, _) =>
        {
            if (target != null) Toggle(Array.FindIndex(entries, r => r.Key == target.Key));
        });
        menu.Items.Add("Process details…", null, (_, _) => { if (target != null) inspect(target); });
        var mapItem = menu.Items.Add("World map for process…", null, (_, _) => showMap(target?.Key));
        menu.Items.Add("Connections for PID…", null, (_, _) => { if (target != null) connections(target); });
        var pin = menu.Items.Add("Pin to top", null, (_, _) =>
        {
            if (target != null) Pin(target.Key, pins.Contains(target.Key) ? -1 : 0);
        });
        var clear = menu.Items.Add("Unpin all", null, (_, _) => { pins.Clear(); Present(parents, selected); });
        menu.Items.Add(new ToolStripSeparator());
        var copyPath = menu.Items.Add("Copy executable path", null, (_, _) => Copy(target?.Path));
        var copyIps = menu.Items.Add("Copy remote IPs", null, (_, _) => Copy(ProcessTable.Addresses(target?.Net)));
        menu.Items.Add("Copy PID", null, (_, _) => Copy(target?.Key.Pid.ToString()));
        CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.RowIndex >= entries.Length) return;
            target = entries[e.RowIndex];
            choose(target);
            expand.Visible = kind is 0 or 8 && target.Net != null;
            expand.Text = target.Net != null && network.Expanded(target.Net) ? "Collapse IPs" : "Expand IPs";
            mapItem.Enabled = target.Key.Verified && target.Net != null;
            pin.Enabled = target.Key.Verified;
            pin.Text = pins.Contains(target.Key) ? "Unpin process" : "Pin to top";
            clear.Enabled = pins.Count > 0;
            copyIps.Enabled = target.Addresses != "—";
            copyPath.Enabled = !string.IsNullOrEmpty(target.Path);
            menu.Show(Cursor.Position);
        };
        ColumnHeaderMouseClick += (_, e) =>
        {
            initialDisk = false;
            int field = fields[e.ColumnIndex];
            descending = field == sort ? !descending : field != 0;
            sort = field;
            Present(parents, selected);
            if (RowCount > 0) FirstDisplayedScrollingRowIndex = 0;
        };
    }

    internal static void Copy(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        try { Clipboard.SetText(value); }
        catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show("Clipboard is busy. Try again."); }
    }

    public void Highlight(ProcessKey? key)
    {
        selected = key;
        ClearSelection();
        if (key is { Verified: true } && Array.FindIndex(entries, r => r.Key == key) is int i && i >= 0)
            Rows[i].Selected = true;
    }

    public void Present(Entry[] all, ProcessKey? key)
    {
        int top = FirstDisplayedScrollingRowIndex;
        var rows = all.Where(r => kind switch { 0 => r.Net != null, 1 or 2 => r.Gpu != null, 3 or 4 or 5 or 6 or 7 => r.SystemRow != null, _ => true });
        IOrderedEnumerable<Entry> ordered = sort == 0
            ? (descending ? rows.OrderByDescending(r => r.Name) : rows.OrderBy(r => r.Name))
            : rows.OrderBy(r => r.Value(sort) == null).ThenBy(r => r.Value(sort) * (descending ? -1 : 1));
        if (sort == 13) ordered = descending ? rows.OrderByDescending(r => r.Addresses) : rows.OrderBy(r => r.Addresses);
        if (initialDisk) ordered = rows.OrderByDescending(r => r.Value(9) + r.Value(10));
        IEnumerable<Entry> ranked = ordered.ThenBy(r => r.Key.Pid);
        if (pins.Count > 0)
        {
            var positions = pins.Select((k,i) => (k,i)).ToDictionary(x => x.k, x => x.i);
            ranked = ranked.OrderBy(r => positions.GetValueOrDefault(r.Key, int.MaxValue));
        }
        parents = ranked.ToArray();
        entries = kind is 0 or 8 ? network.Build(parents, r => r.Net) : parents;
        RowCount = entries.Length;
        if (top > 0 && top < RowCount && Visible) FirstDisplayedScrollingRowIndex = top;
        foreach (DataGridViewColumn col in Columns)
            col.HeaderCell.SortGlyphDirection = initialDisk || fields[col.Index] != sort ? SortOrder.None :
                descending ? SortOrder.Descending : SortOrder.Ascending;
        Highlight(key);
        Invalidate();
    }
}
