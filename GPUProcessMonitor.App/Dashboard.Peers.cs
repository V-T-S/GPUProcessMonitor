using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly Button connections = Button("Connections");
    private readonly Dictionary<(ProcessKey Key, string Protocol, string Ip, int Port), PeerTotal> peers = [];
    private Form? peerDialog;
    private Action? updatePeers;
    private PeersView? peerView;
    private DateTimeOffset latestPeers;
    private (ProcessKey Key, string Name)? connectionScope;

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

    private IEnumerable<PeersView.Row> PeerRows() => peers.OrderByDescending(x => x.Value.Last).Select(x => new PeersView.Row(
        x.Key.Key, x.Value.Name, x.Key.Protocol, x.Key.Ip, x.Key.Port,
        x.Value.Last == latestPeers ? x.Value.DownloadRate : null, x.Value.Last == latestPeers ? x.Value.UploadRate : null,
        x.Value.Domains, x.Value.Down, x.Value.Up, x.Value.Last, x.Value.Down == null ? "Unknown" : x.Value.Partial ? "Partial" : "Measured"));

    private void TraceOnGlobe(System.Net.IPAddress ip)
    {
        if (modern) { OpenMap().TraceFromScreen(ip); return; }
        ShowMap(null);
        trafficMap!.TraceGlobe(ip);
    }

    private void ShowPeers(string search)
    {
        if (modern)
        {
            ShowScreen("Connections");
            peersScreen!.Search = search;
            return;
        }
        if (peerDialog != null)
        {
            if (peerView != null) peerView.Search = search;
            peerDialog.Activate();
            return;
        }
        var form = new Form { Text = "Connections · observed session totals", StartPosition = FormStartPosition.CenterParent,
            Size = new(1290, 590), MinimumSize = new(720,360), BackColor = Background, ForeColor = Ink,
            Padding = new(12), Font = Face(10), AutoScaleMode = AutoScaleMode.Dpi };
        if (!ShowInTaskbar) { form.StartPosition = FormStartPosition.Manual; form.Location = Location; form.ShowInTaskbar = false; }
        peerDialog = form;
        var view = peerView = new PeersView(PeerRows, [146,65,58,143,60,100,100,185,95,95,90,96], TraceOnGlobe) { Search = search };
        form.Controls.Add(view);
        updatePeers = view.Render;
        form.Shown += (_, _) => { DarkTitle(form); view.Render(); };
        form.FormClosed += (_, _) => { peerDialog = null; peerView = null; updatePeers = null; };
        form.Show(this);
    }

    private Control ConnectionsScreen()
    {
        var page = Theme.Layout([-1], 44, 0, -1);
        page.Controls.Add(Label("Connections", 17, true), 0, 0);
        var scope = new Card([-1, 110, 160, 140], -1) { Visible = false, Padding = new(14, 4, 14, 4), AccessibleName = "Connections of one process" };
        var who = Label("", 11, true);
        scope.Controls.Add(who);
        void Side(RoundButton button)
        {
            button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            button.Height = 30;
            button.Margin = new(4, 0, 0, 0);
            scope.Controls.Add(button);
        }
        var activity = new RoundButton("Its activity", () => { if (connectionScope is { } p) OpenBehavior(p.Key); }, ButtonLook.Primary);
        Side(activity);
        Side(new RoundButton("Show all processes", () => peersScreen!.Search = ""));
        Side(new RoundButton("Back to Monitor", () => ShowScreen("Monitor")));
        page.Controls.Add(scope, 0, 1);
        var card = new Card([-1], -1, 38) { Margin = Padding.Empty };
        var view = peersScreen = new PeersView(PeerRows, [138,54,46,124,50,84,84,146,80,80,74,78], TraceOnGlobe, ShowPing);
        updatePeers = view.Render;
        card.Controls.Add(view);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var needIp = new List<RoundButton>();
        RoundButton Add(string text, Action click, ButtonLook look = ButtonLook.Normal)
        {
            var button = new RoundButton(text, click, look) { AutoSize = true };
            actions.Controls.Add(button);
            return button;
        }
        void WithIp(string text, Action<System.Net.IPAddress> run) => needIp.Add(Add(text, () =>
        {
            if (LiveLatency.Unicast(view.Chosen?.Ip, out var ip)) run(ip);
        }));
        WithIp("Ping", ip => ShowPing(ip, false));
        WithIp("Trace route", ip => ShowPing(ip, true));
        WithIp("Trace on 3D globe", TraceOnGlobe);
        var copy = Add("Copy remote IPs", () => Ranking.Copy(string.Join(Environment.NewLine, view.Rows.Select(r => r.Ip).Distinct())));
        WithIp("Alert on this IP", ip => AlertAddress(ip, view.Chosen!.Key, view.Chosen.Name));
        WithIp("Block this IP…", ip => BlockAddress(ip, view.Chosen!.Key, view.Chosen.Name));
        needIp[^1].Look = ButtonLook.Danger;
        card.Controls.Add(actions);
        page.Controls.Add(card, 0, 2);
        view.Changed += () =>
        {
            bool one = view.Search.StartsWith("pid:", StringComparison.OrdinalIgnoreCase) && int.TryParse(view.Search[4..].Trim(), out _);
            if (one)
            {
                int pid = int.Parse(view.Search[4..].Trim());
                connectionScope = ProcessWith(pid);
                who.Text = $"Showing only {connectionScope?.Name ?? "process"} (PID {pid})";
                activity.Enabled = connectionScope != null;
            }
            else connectionScope = null;
            FollowMap();
            if (scope.Visible != one)
            {
                page.RowStyles[1].Height = one ? LogicalToDeviceUnits(50) : 0;
                scope.Visible = one;
            }
            bool usable = LiveLatency.Unicast(view.Chosen?.Ip, out _);
            foreach (var button in needIp) button.Enabled = usable;
            copy.Enabled = view.Grid.RowCount > 0;
        };
        return page;
    }
}
