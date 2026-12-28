using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Observed endpoints with session totals. Used by the Connections screen and the classic window.
internal sealed class PeersView : TableLayoutPanel
{
    internal sealed record Row(ProcessKey Key, string Name, string Protocol, string Ip, int Port, double? Down, double? Up,
        string? Domains, long? DownBytes, long? UpBytes, DateTimeOffset Last, string Coverage);

    private readonly Func<IEnumerable<Row>> source;
    private readonly TextBox find = new() { PlaceholderText = "Filter process, PID, address, port or DNS candidate", AccessibleName = "Filter connections",
        BackColor = Raised, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle,
        Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Label nothing = Theme.Label("", 10);
    private bool updating;
    private object? chosen;
    internal ThemedGrid Grid { get; } = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false, BackgroundColor = Theme.Panel, MultiSelect = false,
        GridColor = Theme.Line, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
        ColumnHeadersDefaultCellStyle = new() { BackColor = Raised, ForeColor = Ink, SelectionBackColor = Raised, SelectionForeColor = Ink },
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Theme.Selected, SelectionForeColor = Ink },
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, ColumnHeadersHeight = 35, AccessibleName = "Connections list" };
    public event Action? Changed;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Search { get => find.Text; set => find.Text = value; }
    public Row? Chosen => Grid.CurrentRow?.Tag as Row;
    public Row[] Rows => [.. Grid.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<Row>()];

    public PeersView(Func<IEnumerable<Row>> source, int[] widths, Action<System.Net.IPAddress> globe, Action<System.Net.IPAddress, bool>? open = null)
    {
        this.source = source;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 1;
        ColumnStyles.Add(new(SizeType.Percent, 100));
        RowCount = 3;
        RowStyles.Add(new(SizeType.Absolute, 38));
        RowStyles.Add(new(SizeType.Percent, 100));
        RowStyles.Add(new(SizeType.Absolute, 42));
        string[] headers = ["Process","PID","Type","Remote IP","Port","Down/s","Up/s","DNS candidates","Down (B)","Up (B)","Last seen","Coverage"];
        for (int i = 0; i < headers.Length; i++)
            Grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = headers[i], Width = widths[i],
                SortMode = DataGridViewColumnSortMode.Automatic, ValueType = i is 5 or 6 ? typeof(double) : i is 8 or 9 ? typeof(long) :
                i is 1 or 4 ? typeof(int) : typeof(string) });
        Grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 3 && e.Value is string address)
            {
                e.Value = LiveLatency.Shared.Display(address);
                e.FormattingApplied = true;
            }
            if (e.ColumnIndex is 5 or 6)
            {
                e.Value = ProcessTable.Speed(e.Value as double?);
                e.FormattingApplied = true;
            }
        };
        ConnectionDiagnostics.Attach(Grid, i => i < Grid.RowCount ? Grid[3, i].Value?.ToString() : null, globe, open);
        var filters = Theme.Layout([-1, 120], -1);
        filters.Controls.Add(find);
        var latency = LiveLatency.Shared.Toggle(Grid);
        // A flat box looks ticked in some themes while it is off.
        latency.FlatStyle = FlatStyle.Standard;
        void FitIp() => Grid.Columns[3].Width = LogicalToDeviceUnits(latency.Checked ? 230 : widths[3]);
        latency.CheckedChanged += (_, _) => FitIp();
        FitIp();
        filters.Controls.Add(latency);
        Controls.Add(filters, 0, 0);
        var list = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        nothing.ForeColor = Soft;
        nothing.Dock = DockStyle.Bottom;
        nothing.Height = 30;
        nothing.Visible = false;
        list.Controls.Add(Grid);
        list.Controls.Add(nothing);
        Controls.Add(list, 0, 1);
        Controls.Add(Theme.Label("Right-click for ping or trace route. Latest 5,000 endpoints · DNS cache matches can be shared. Blank bytes indicate unavailable counters. Totals exclude missed intervals.", 9), 0, 2);
        find.TextChanged += (_, _) => Render();
        VisibleChanged += (_, _) => Render();
        // The selection can change just before the current row does, so both are needed.
        void Choose()
        {
            if (updating || Grid.CurrentCell == null) return;
            chosen = Identity(Chosen);
            Changed?.Invoke();
        }
        Grid.SelectionChanged += (_, _) => Choose();
        Grid.CurrentCellChanged += (_, _) => Choose();
    }

    private static object? Identity(Row? row) => row == null ? null : (row.Key, row.Protocol, row.Ip, row.Port);

    public void Render()
    {
        if (IsDisposed || !Visible) return;
        var sort = Grid.SortedColumn;
        var direction = Grid.SortOrder;
        int scroll = Grid.FirstDisplayedScrollingRowIndex, side = Grid.HorizontalScrollingOffset;
        updating = true;
        try
        {
            Grid.Rows.Clear();
            string text = find.Text.Trim();
            foreach (var row in source())
            {
                if (text.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
                {
                    if (row.Key.Pid.ToString() != text[4..].Trim()) continue;
                }
                else if (!$"{row.Name} {row.Key.Pid} {row.Protocol} {row.Ip} {row.Port} {row.Domains}".Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
                int at = Grid.Rows.Add(row.Name, row.Key.Pid, row.Protocol, row.Ip, row.Port, row.Down!, row.Up!, row.Domains ?? "—",
                    row.DownBytes!, row.UpBytes!, row.Last.LocalDateTime.ToString("HH:mm:ss"), row.Coverage);
                Grid.Rows[at].Tag = row;
            }
            if (sort != null) Grid.Sort(sort, direction == SortOrder.Descending ?
                System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            // The list is refilled with every reading, so the chosen connection is found again.
            if (chosen != null)
                foreach (DataGridViewRow row in Grid.Rows)
                    if (chosen.Equals(Identity(row.Tag as Row))) { Grid.CurrentCell = row.Cells[0]; break; }
            chosen = Identity(Chosen);
            if (scroll >= 0 && scroll < Grid.RowCount) Grid.FirstDisplayedScrollingRowIndex = scroll;
            Grid.HorizontalScrollingOffset = side;
            nothing.Visible = Grid.RowCount == 0;
            nothing.Text = text.Length == 0 ? "No connections seen yet." : text.StartsWith("pid:", StringComparison.OrdinalIgnoreCase) ?
                "No connections seen for this process in this session." : "No matching connections.";
        }
        finally { updating = false; }
        Changed?.Invoke();
    }
}
