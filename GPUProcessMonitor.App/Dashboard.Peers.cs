using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly Button connections = Button("Connections");
    private readonly Dictionary<(ProcessKey Key, string Protocol, string Ip, int Port), PeerTotal> peers = [];
    private Form? peerDialog;
    private Action? updatePeers;
    private TextBox? peerFilter;
    private DateTimeOffset latestPeers;

    private sealed class PeerTotal(string name)
    {
        public readonly string Name = name;
        public DateTimeOffset Last;
        public string? Domains;
        public long? Down, Up;
        public double? DownloadRate, UploadRate;
        public bool Partial;
    }

    private void TrackPeers(Snapshot data)
    {
        latestPeers = data.Timestamp;
        foreach (var p in data.Network)
        foreach (var peer in p.Peers)
        {
            var key = (p.Info.Key, peer.Protocol, peer.Ip, peer.Port);
            if (!peers.TryGetValue(key, out var row) || !p.Info.Key.Verified)
                peers[key] = row = new(p.Info.Name);
            row.Last = data.Timestamp;
            row.DownloadRate = peer.DownloadBps;
            row.UploadRate = peer.UploadBps;
            row.Domains = peer.DnsCandidates ?? row.Domains;
            if (peer.ReceivedBytes.HasValue && peer.SentBytes.HasValue)
            {
                row.Down = (row.Down ?? 0) + peer.ReceivedBytes;
                row.Up = (row.Up ?? 0) + peer.SentBytes;
            }
            else row.Partial = true;
        }
        if (peers.Count > 5000)
            foreach (var key in peers.OrderBy(x => x.Value.Last).Take(peers.Count - 5000).Select(x => x.Key).ToList())
                peers.Remove(key);
        updatePeers?.Invoke();
    }

    private void ShowPeers(string search)
    {
        if (peerDialog != null)
        {
            if (peerFilter != null) peerFilter.Text = search;
            peerDialog.Activate();
            return;
        }
        var form = new Form { Text = "Connections · observed session totals", StartPosition = FormStartPosition.CenterParent,
            Size = new(1290, 590), MinimumSize = new(720,360), BackColor = Background, ForeColor = Ink,
            Padding = new(12), Font = Face(10), AutoScaleMode = AutoScaleMode.Dpi };
        if (!ShowInTaskbar) { form.StartPosition = FormStartPosition.Manual; form.Location = Location; form.ShowInTaskbar = false; }
        peerDialog = form;
        var layout = Theme.Layout([-1], 38, -1, 42);
        var find = new TextBox { Text = search, PlaceholderText = "Filter process, PID, address, port or DNS candidate",
            BackColor = Raised, ForeColor = Ink, Dock = DockStyle.Fill };
        peerFilter = find;
        var grid = new ThemedGrid { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, RowHeadersVisible = false, BackgroundColor = Theme.Panel,
            GridColor = Theme.Line, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
            ColumnHeadersDefaultCellStyle = new() { BackColor = Raised, ForeColor = Ink },
            DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected },
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, ColumnHeadersHeight = 35 };
        string[] headers = ["Process","PID","Type","Remote IP","Port","Down/s","Up/s","DNS candidates","Down (B)","Up (B)","Last seen","Coverage"];
        int[] widths = [146,65,58,143,60,100,100,185,95,95,90,96];
        for (int i = 0; i < headers.Length; i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = headers[i], Width = widths[i],
                SortMode = DataGridViewColumnSortMode.Automatic, ValueType = i is 5 or 6 ? typeof(double) : i is 8 or 9 ? typeof(long) :
                i is 1 or 4 ? typeof(int) : typeof(string) });
        grid.CellFormatting += (_, e) =>
        {
            if(e.ColumnIndex==3 && e.Value is string address)
            {
                e.Value=LiveLatency.Shared.Display(address);
                e.FormattingApplied=true;
            }
            if (e.ColumnIndex is 5 or 6)
            {
                e.Value = ProcessTable.Speed(e.Value as double?);
                e.FormattingApplied = true;
            }
        };
        ConnectionDiagnostics.Attach(grid,i=>i<grid.RowCount?grid[3,i].Value?.ToString():null,ip=>{ ShowMap(null); trafficMap!.TraceGlobe(ip); });
        var filters=Theme.Layout([-1,120],-1);
        filters.Controls.Add(find);
        var latency=LiveLatency.Shared.Toggle(grid);
        void FitIp()=>grid.Columns[3].Width=LogicalToDeviceUnits(latency.Checked?230:143);
        latency.CheckedChanged+=(_,_)=>FitIp();
        FitIp();
        filters.Controls.Add(latency);
        layout.Controls.Add(filters);
        layout.Controls.Add(grid);
        layout.Controls.Add(Label("Right-click for ping or trace route. Latest 5,000 endpoints · DNS cache matches can be shared. Blank bytes indicate unavailable counters. Totals exclude missed intervals.", 9));
        form.Controls.Add(layout);
        void Render()
        {
            if (form.IsDisposed || !form.Visible) return;
            var sort = grid.SortedColumn;
            var direction = grid.SortOrder;
            int scroll = grid.FirstDisplayedScrollingRowIndex;
            grid.Rows.Clear();
            foreach (var (key, row) in peers.OrderByDescending(x => x.Value.Last))
            {
                if (find.Text.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
                {
                    if (key.Key.Pid.ToString() != find.Text[4..].Trim()) continue;
                }
                else if (!($"{row.Name} {key.Key.Pid} {key.Protocol} {key.Ip} {key.Port} {row.Domains}")
                    .Contains(find.Text.Trim(),StringComparison.OrdinalIgnoreCase)) continue;
                grid.Rows.Add(row.Name, key.Key.Pid, key.Protocol, key.Ip, key.Port,
                    row.Last == latestPeers ? row.DownloadRate! : null!,
                    row.Last == latestPeers ? row.UploadRate! : null!, row.Domains ?? "—",
                    row.Down!, row.Up!, row.Last.LocalDateTime.ToString("HH:mm:ss"), row.Down == null ? "Unknown" :
                    row.Partial ? "Partial" : "Measured");
            }
            if (sort != null) grid.Sort(sort, direction == SortOrder.Descending ?
                System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            if (scroll > 0 && scroll < grid.RowCount) grid.FirstDisplayedScrollingRowIndex = scroll;
        }
        updatePeers = Render;
        find.TextChanged += (_, _) => Render();
        form.Shown += (_, _) => { DarkTitle(form); Render(); };
        form.FormClosed += (_, _) => { peerDialog = null; peerFilter = null; updatePeers = null; };
        form.Show(this);
    }
}
