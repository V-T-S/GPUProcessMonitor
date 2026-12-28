using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.App;

internal sealed class ProcessTable : ThemedGrid
{
    private GpuProcess[] rows = [];
    private IconCache? icons;
    private bool networkView;
    private readonly NetworkRows network = new();
    public int ProcessCount { get; private set; }
    private void Toggle(int index)
    {
        if (!networkView || index < 0 || index >= rows.Length || network[index] != null) return;
        var p = rows[index];
        network.Toggle(p);
        SortChanged?.Invoke();
        if (network.Expanded(p) && index < RowCount && Rows[index].Displayed) FirstDisplayedScrollingRowIndex = index;
    }
    // Engine, Shared and TCP are optional in the new window. The classic window shows every column.
    public static readonly (int Column, string Name)[] Optional = [(3, "Engine"), (5, "Shared memory"), (6, "TCP connections")];
    private int hidden;
    // The side panel leaves less room in the new window.
    public bool Narrow;
    public event Action? IconLoaded;
    public Bitmap? IconFor(string? path) => icons?.Get(path);
    public void HideColumns(int mask) { hidden = mask; ShowColumns(); }
    private void ShowColumns()
    {
        for (int i = 2; i <= 5; i++) Columns[i].Visible = !networkView && (hidden & 1 << i) == 0;
        Columns[6].Visible = networkView || (hidden & 1 << 6) == 0;
        Columns[9].Visible = networkView;
    }
    public void ApplyIcons() { SizeRows(); Invalidate(); }
    private int order = 2;
    private int? lastOrder;
    private bool lastDescending;
    private bool descending = true;
    public bool Updating { get; private set; }
    public GpuProcess? Selected => CurrentCell is { RowIndex: var i } && i >= 0 && i < rows.Length ? rows[i] : null;
    public event Action? SortChanged;
    private int Px(int n) => LogicalToDeviceUnits(n);

    public ProcessTable()
    {
        Dock = DockStyle.Fill;
        Margin = new(0);
        BorderStyle = BorderStyle.None;
        BackgroundColor = Theme.Panel;
        EnableHeadersVisualStyles = false;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = false;
        ReadOnly = VirtualMode = DoubleBuffered = true;
        RowHeadersVisible = MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        GridColor = Theme.Raised;
        ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Raised, ForeColor = Theme.Soft,
            SelectionBackColor = Theme.Raised, SelectionForeColor = Theme.Soft, Font = Theme.Face(9, true),
            Alignment = DataGridViewContentAlignment.MiddleLeft, WrapMode = DataGridViewTriState.False };
        DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Theme.Ink, Font = Theme.Face(9.5f),
            SelectionBackColor = Theme.Selected, SelectionForeColor = Theme.Ink };
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        string[] titles = ["Process", "PID", "GPU", "Engine", "Dedicated", "Shared", "TCP", "Down", "Up", "Remote IPs"];
        int[] weights = [24, 8, 9, 13, 13, 12, 7, 12, 12, 32];
        for (int i = 0; i < titles.Length; i++)
            Columns.Add(new DataGridViewTextBoxColumn { Name = titles[i], HeaderText = titles[i],
                FillWeight = weights[i], AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.Programmatic,
                DefaultCellStyle = new() { Alignment = i is 0 or 3 or 9 ?
                    DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight,
                    ForeColor = i == 2 ? Theme.Mint : i == 1 ? Theme.Soft : Theme.Ink } });
        AllowUserToOrderColumns = true;
        Columns[9].Visible = false;
        CellToolTipTextNeeded += (_, e) =>
        {
            if (e.ColumnIndex == 9 && e.RowIndex >= 0 && e.RowIndex < rows.Length)
                e.ToolTipText = network[e.RowIndex]?.Label ?? NetworkRows.Tip(rows[e.RowIndex]);
        };
        CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.ColumnIndex == 0 && e.X < Px(22)) Toggle(e.RowIndex);
        };
        KeyDown += (_, e) =>
        {
            if (networkView && e.KeyCode == Keys.Space && CurrentCell != null)
            {
                e.SuppressKeyPress = true;
                Toggle(CurrentCell.RowIndex);
            }
        };
        CellFormatting += (_, e) =>
        {
            if (!networkView || network[e.RowIndex] == null || e.CellStyle == null) return;
            e.CellStyle.BackColor = Theme.Background;
            e.CellStyle.ForeColor = Theme.Mint;
        };
        ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex < 0) return;
            descending = order == e.ColumnIndex ? !descending : e.ColumnIndex is 2 or >= 4;
            order = e.ColumnIndex;
            SortChanged?.Invoke();
        };
        CellMouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                CurrentCell = Rows[e.RowIndex].Cells[e.ColumnIndex];
        };
        CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= rows.Length) return;
            var p = rows[e.RowIndex];
            if (networkView && network[e.RowIndex] is { } ip)
            {
                e.Value = e.ColumnIndex switch
                {
                    0 => "↳ " + ip.Protocols, 7 => Speed(ip.Down), 8 => Speed(ip.Up), 9 => LiveLatency.Label(ip), _ => ""
                };
                return;
            }
            e.Value = e.ColumnIndex switch
            {
                0 => p.Info.Name, 1 => p.Info.Key.Pid.ToString(), 2 => Theme.Rate(p.Utilization),
                3 => p.Engines.IsEmpty ? "—" : p.Engines[0].Engine.ToString(),
                4 => Theme.Memory(p.Dedicated), 5 => Theme.Memory(p.Shared),
                6 => p.TcpConnections?.ToString() ?? "—", 7 => Speed(p.DownloadBps), 8 => Speed(p.UploadBps), _ => NetworkRows.Summary(p)
            };
        };
        CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != 0 || e.RowIndex < 0 || e.RowIndex >= rows.Length || e.Graphics == null) return;
            if (networkView && network[e.RowIndex] != null) return;
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            if (networkView) network.Paint(this, e, rows[e.RowIndex], e.CellBounds.Height);
            int size = Px(18);
            var bounds = new Rectangle(e.CellBounds.X + Px(networkView ? 24 : 10), e.CellBounds.Y + (e.CellBounds.Height - size) / 2, size, size);
            if (Theme.ShowIcons) IconCache.Paint(e.Graphics, icons?.Get(rows[e.RowIndex].Info.Path), bounds);
            e.Handled = true;
        };
        HandleCreated += (_, _) => { if (icons == null) { icons = new(this); icons.Loaded += () => IconLoaded?.Invoke(); } SizeRows(); };
        DpiChangedAfterParent += (_, _) => SizeRows();
    }

    private void SizeRows()
    {
        ColumnHeadersHeight = Px(36);
        RowTemplate.Height = Px(34);
        foreach (DataGridViewRow row in Rows) row.Height = RowTemplate.Height;
        // Setting a minimum width also rewrites the column's share of the space.
        var weights = Columns.Cast<DataGridViewColumn>().Select(c => c.FillWeight).ToArray();
        int[] widths = Narrow ? [128, 56, 60, 80, 94, 86, 50, 86, 86, 150] : [146, 64, 70, 94, 105, 96, 60, 96, 96, 180];
        for (int i = 0; i < Columns.Count; i++)
        {
            Columns[i].MinimumWidth = Px(widths[i]);
            Columns[i].DefaultCellStyle.Padding = new(Px(i == 0 ? (networkView ? 47 : 35) - (Theme.ShowIcons ? 0 : 25) : 4), 0, Px(8), 0);
            Columns[i].HeaderCell.Style.Alignment = Columns[i].DefaultCellStyle.Alignment;
            Columns[i].HeaderCell.Style.Padding = new(Px(8), 0, Px(5), 0);
        }
        if (Narrow) for (int i = 0; i < Columns.Count; i++) Columns[i].FillWeight = weights[i];
    }

    public static string Addresses(GpuProcess? process) => process == null || process.Peers.IsEmpty ? "—" :
        string.Join(", ", process.Peers.OrderByDescending(p => (p.DownloadBps ?? 0) + (p.UploadBps ?? 0))
            .Select(p => p.Ip).Distinct(StringComparer.OrdinalIgnoreCase));

    public static string Speed(double? value) => value switch
    {
        null => "—", >= 1048576 => $"{value / 1048576:N1} MiB/s",
        >= 1024 => $"{value / 1024:N1} KiB/s", _ => $"{value:N0} B/s"
    };

    public void Present(Adapter? board, string term, int filter, Snapshot? snapshot)
    {
        Updating = true;
        try
        {
            if (networkView != (filter == 4))
            {
                networkView = filter == 4;
                ShowColumns();
                SizeRows();
                order = networkView ? 7 : 2;
                descending = true;
                HorizontalScrollingOffset = 0;
            }
            var info = Selected?.Info;
            var key = info?.Key;
            int scroll = FirstDisplayedScrollingRowIndex;
            var query = (filter == 4 ? snapshot?.Network ?? [] : board?.Processes ?? []).Where(p =>
                (term.Length == 0 || p.Info.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (filter == 4 && p.Peers.Any(peer => peer.Ip.Contains(term, StringComparison.OrdinalIgnoreCase) || peer.DnsCandidates?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))
                || p.Info.Key.Pid.ToString().Contains(term) || p.Engines.Any(e =>
                    e.Engine.Type.Contains(term, StringComparison.OrdinalIgnoreCase))) &&
                (filter is 0 or 4 || filter == 1 && p.Utilization > 0 ||
                 filter == 2 && (p.Dedicated > 0 || p.Shared > 0) || filter == 3 && p.Info.Key.Verified));
            rows = query.ToArray();
            Array.Sort(rows, Compare);
            ProcessCount = rows.Length;
            rows = network.Build(rows, p => networkView ? p : null);
            if (RowCount != rows.Length) RowCount = rows.Length;
            if (lastOrder != order || lastDescending != descending)
            {
                if (lastOrder is int old) Columns[old].HeaderCell.SortGlyphDirection = SortOrder.None;
                Columns[order].HeaderCell.SortGlyphDirection = descending ? SortOrder.Descending : SortOrder.Ascending;
                lastOrder = order;
                lastDescending = descending;
            }
            if (rows.Length > 0)
            {
                var index = Array.FindIndex(rows, p => p.Info.Key == key &&
                    (p.Info.Key.Verified || p.Info.Name == info?.Name));
                index = Math.Max(index, 0);
                if (CurrentCell?.RowIndex != index) CurrentCell = Rows[index].Cells[0];
                if (scroll >= 0 && scroll < rows.Length && FirstDisplayedScrollingRowIndex != scroll)
                    FirstDisplayedScrollingRowIndex = scroll;
            }
            Invalidate();
        }
        finally { Updating = false; }
    }

    private int Compare(GpuProcess a, GpuProcess b)
    {
        int CompareValue<T>(T? x, T? y) where T : struct, IComparable<T> =>
            !x.HasValue || !y.HasValue ? y.HasValue.CompareTo(x.HasValue) :
            (descending ? -1 : 1) * x.Value.CompareTo(y.Value);
        int result = order switch
        {
            0 => (descending ? -1 : 1) * StringComparer.OrdinalIgnoreCase.Compare(a.Info.Name, b.Info.Name),
            1 => CompareValue<int>(a.Info.Key.Pid, b.Info.Key.Pid),
            2 => CompareValue(a.Utilization, b.Utilization),
            3 => (descending ? -1 : 1) * StringComparer.OrdinalIgnoreCase.Compare(
                a.Engines.FirstOrDefault().Engine.Type, b.Engines.FirstOrDefault().Engine.Type),
            4 => CompareValue(a.Dedicated, b.Dedicated),
            5 => CompareValue(a.Shared, b.Shared),
            6 => CompareValue(a.TcpConnections,b.TcpConnections),
            7 => CompareValue(a.DownloadBps,b.DownloadBps),
            8 => CompareValue(a.UploadBps,b.UploadBps),
            _ => (descending ? -1 : 1) * StringComparer.OrdinalIgnoreCase.Compare(Addresses(a), Addresses(b))
        };
        if (networkView && result == 0 && order == 7)
            result = CompareValue(a.UploadBps,b.UploadBps);
        return result != 0 ? result : a.Info.Key.Pid.CompareTo(b.Info.Key.Pid);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) icons?.Dispose();
        base.Dispose(disposing);
    }
}
