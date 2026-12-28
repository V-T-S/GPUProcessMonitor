using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed class ProcessDetails : Form
{
    public ProcessDetails(Entry entry, DateTimeOffset? timestamp, Action<Entry> connections, Action<ProcessKey?>? activity = null)
    {
        Text = $"Process details   /   {entry.Name}   •   PID {entry.Key.Pid}";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Background;
        Font = Face(10);
        ClientSize = new(760, 510);
        MinimumSize = new(610, 430);
        Padding = new(16);
        var root = Theme.Layout([-1], 40, 30, 48, -1, 46);
        Controls.Add(root);
        root.Controls.Add(Theme.Label($"{entry.Name}    •    PID {entry.Key.Pid}", 16, true));
        var time = Theme.Label($"Snapshot   {timestamp?.LocalDateTime:G}     •     Select text to copy individual values", 9);
        time.ForeColor = Soft;
        root.Controls.Add(time);
        var nav = Theme.Layout([120,135,145,-1], -1);
        root.Controls.Add(nav);
        var content = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, BackColor = Theme.Panel, ForeColor = Ink, BorderStyle = BorderStyle.None,
            Font = Face(11), Margin = new(10) };
        var pane = Theme.Layout([-1], -1);
        pane.BackColor = Theme.Panel;
        pane.Controls.Add(content);
        root.Controls.Add(pane);
        var gpu = entry.Gpu;
        var net = entry.Net;
        var start = entry.Key.CreatedFileTime is long created ? DateTime.FromFileTime(created).ToString("G") : "Unavailable";
        string[] pages =
        [
            string.Join(Environment.NewLine, new[] {
                entry.Path ?? "Executable path unavailable", $"Started     {start}", "",
                $"RAM working set     {Memory(entry.Ram)}",
                $"CPU   {Rate(entry.SystemRow?.Cpu)}     Kernel {Rate(entry.SystemRow?.KernelCpu)}  User {Rate(entry.SystemRow?.UserCpu)}  Threads   {entry.SystemRow?.Threads:N0}     Handles   {entry.SystemRow?.Handles:N0}",
                $"Disk read   {ProcessTable.Speed(entry.SystemRow?.ReadBps)}     Write   {ProcessTable.Speed(entry.SystemRow?.WriteBps)}", "",
                $"GPU activity     {Rate(gpu?.Utilization)}", $"Dedicated VRAM     {Memory(gpu?.Dedicated)}",
                $"Shared GPU memory     {Memory(gpu?.Shared)}", "",
                $"Download     {ProcessTable.Speed(net?.DownloadBps)}      Upload     {ProcessTable.Speed(net?.UploadBps)}",
                $"Established TCP connections     {net?.TcpConnections?.ToString() ?? "—"}"
            }),
            gpu == null || gpu.Engines.IsEmpty ? "No GPU engine readings in this sample." :
                string.Join(Environment.NewLine, gpu.Engines.Select(e => $"{e.Engine}      {Rate(e.Percent)}")),
            net == null || net.Peers.IsEmpty ? "No endpoints in this sample. Use PID history to see earlier connections." :
                string.Join("\r\n\r\n", net.Peers.Select(p =>
                    $"{p.Protocol}    {p.Ip}    port {p.Port}     •     DNS candidates   {p.DnsCandidates ?? "—"}\r\n" +
                    $"Down   {ProcessTable.Speed(p.DownloadBps)}       Up   {ProcessTable.Speed(p.UploadBps)}"))
        ];
        Button[] buttons = [Theme.Button("Overview"), Theme.Button("GPU engines"), Theme.Button("Endpoints")];
        void SelectPage(int page)
        {
            content.Text = pages[page];
            for (int i = 0; i < buttons.Length; i++) buttons[i].ForeColor = i == page ? Mint : Ink;
        }
        foreach (var button in buttons)
        {
            nav.Controls.Add(button);
            button.Click += (_, _) => SelectPage(Array.IndexOf(buttons, button));
        }
        SelectPage(0);
        var actions = Theme.Layout([125,135,165,-1,115], -1);
        var copy = Theme.Button("Copy page");
        copy.Click += (_, _) => Ranking.Copy(Text + Environment.NewLine + time.Text.Split('•')[0] + Environment.NewLine + content.Text);
        var peers = Theme.Button("PID history");
        peers.Click += (_, _) => connections(entry);
        var close = Theme.Button("Close");
        close.Click += (_, _) => Close();
        CancelButton = close;
        actions.Controls.Add(copy);
        actions.Controls.Add(peers);
        var behavior = Theme.Button("Activity & evidence");
        behavior.Enabled = activity != null;
        behavior.Click += (_, _) => activity?.Invoke(entry.Key);
        actions.Controls.Add(behavior);
        actions.Controls.Add(close, 4, 0);
        root.Controls.Add(actions);
        Shown += (_, _) => DarkTitle(this);
    }
}
