using GPUProcessMonitor.Core;
using GPUProcessMonitor.Sensors;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly History history = new();
    private readonly SensorWorker sensors = new(() => new HardwareSensors());
    private readonly HistoryPlot chart = new();
    private readonly ComboBox window = Combo("History", "60 sec", "5 min", "15 min", "60 min");
    private readonly ComboBox mode = Combo("Chart metric", "Utilization", "Memory", "Network");
    private readonly Label seriesA = Label("●  GPU", 9, true), seriesB = Label("", 9, true);
    private readonly ListBox engines = new() { Dock = DockStyle.Fill, ForeColor = Ink, BackColor = Theme.Panel,
        BorderStyle = BorderStyle.None, IntegralHeight = false, Font = Face(9.5f), HorizontalScrollbar = true,
        Margin = new(14, 3, 10, 10), DrawMode = DrawMode.OwnerDrawFixed };
    private readonly CheckBox sensorSwitch = new() { Text = "Sensors", Dock = DockStyle.Fill, ForeColor = Soft,
        AutoSize = true, FlatStyle = FlatStyle.Flat };
    private readonly Label engineTitle = Label("ENGINES", 9, true);
    private static readonly int[] Windows = [60, 300, 900, 3600];

    private Control Charts()
    {
        var layout = Theme.Layout([-1, 288], -1);
        layout.Padding = new(4, 3, 4, 3);
        var plot = Theme.Layout([-1], 40, -1);
        plot.BackColor = Theme.Panel;
        var tools = Theme.Layout([138, 148, -1, 100], -1);
        tools.Padding = new(10, 0, 10, 0);
        seriesA.Padding = new(12, 0, 0, 0);
        tools.Controls.Add(mode);
        tools.Controls.Add(seriesA);
        tools.Controls.Add(seriesB);
        tools.Controls.Add(window);
        plot.Controls.Add(tools);
        plot.Controls.Add(chart);
        layout.Controls.Add(plot);
        var right = Theme.Layout([-1], 40, -1);
        var head = Theme.Layout([-1, 100], -1);
        head.Padding = new(14, 0, 0, 0);
        right.Margin = new(10, 0, 0, 0);
        right.BackColor = Theme.Panel;
        engineTitle.ForeColor = Mint;
        head.Controls.Add(engineTitle);
        head.Controls.Add(sensorSwitch);
        right.Controls.Add(head);
        right.Controls.Add(engines);
        layout.Controls.Add(right);
        return layout;
    }

    private void ConfigureCharts()
    {
        window.SelectedIndexChanged += (_, _) => PlotHistory();
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (mode.SelectedIndex == 2 && filter.SelectedIndex != 4) OpenNetwork();
            else if (mode.SelectedIndex != 2 && filter.SelectedIndex == 4) filter.SelectedIndex = 0;
            PlotHistory();
        };
        sensorSwitch.CheckedChanged += (_, _) =>
        {
            sensors.Enabled = sensorSwitch.Checked && !sampler.Paused;
            ShowEngines();
        };
        engines.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var bounds = e.Bounds;
            using var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Selected : Theme.Panel);
            e.Graphics.FillRectangle(brush, bounds);
            var parts = ((string)engines.Items[e.Index]!).Split('\t');
            if (parts.Length == 2)
            {
                TextRenderer.DrawText(e.Graphics, parts[1], engines.Font, bounds, Mint,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                bounds.Width -= LogicalToDeviceUnits(85);
            }
            TextRenderer.DrawText(e.Graphics, parts[0], engines.Font, bounds, Ink,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };
        engines.ItemHeight = LogicalToDeviceUnits(24);
        engines.DpiChangedAfterParent += (_, _) => engines.ItemHeight = LogicalToDeviceUnits(24);
        ResizeEnd += (_, _) => PlotHistory();
    }

    private void PlotHistory()
    {
        if (snapshot == null || window.SelectedIndex < 0) return;
        bool memory = mode.SelectedIndex == 1;
        seriesA.Text = memory ? "●  Dedicated MiB" : "●  GPU";
        seriesA.ForeColor = memory ? Blue : Mint;
        seriesB.Text = memory ? "●  Shared MiB" : table.Selected is { Info.Key.Verified: true } selected
            ? $"●  {selected.Info.Name}  ·  {selected.Info.Key.Pid}" : "Select a verified PID for history";
        seriesB.ForeColor = memory ? Purple : Blue;
        bool network = mode.SelectedIndex == 2;
        if (network)
        {
            seriesA.Text = "●  Down KiB/s";
            seriesA.ForeColor = Blue;
            seriesB.ForeColor = Purple;
            seriesB.Text = table.Selected is { Info.Key.Verified: true } client
                ? $"●  Up KiB/s · {client.Info.Name} ({client.Info.Key.Pid})" : "Select a verified PID";
            if (snapshot.NetworkStatus.StartsWith("Network rates", StringComparison.Ordinal))
                seriesB.Text = "Rates require administrator access";
        }
        var seconds = Windows[window.SelectedIndex];
        chart.RefreshSeries(board == null && !network ? [] : history.Read(board?.Device.Id ?? default, table.Selected?.Info.Key,
            snapshot.Timestamp.AddSeconds(-seconds)), seconds, memory, network);
    }

    private void ShowEngines()
    {
        var list = new List<string>();
        engineTitle.Text = sensorSwitch.Checked ? "HARDWARE" : "ENGINES";
        if (sensorSwitch.Checked)
        {
            if (sensors.Latest is { } report)
            {
                foreach (var device in report.Values.GroupBy(v => v.Device))
                {
                    list.Add(device.Key);
                    foreach (var s in device) list.Add($"{s.Name}\t{s.Value:N1} {s.Unit}");
                }
                if (report.Error != null) list.Add(report.Error);
            }
            else list.Add("Waiting for sensors…");
        }
        else if (board != null)
            foreach (var e in board.Engines) list.Add($"{e.Engine}\t{Rate(e.Percent)}");
        if (list.Count == 0) list.Add("Engine data unavailable");
        if (engines.Items.Cast<string>().SequenceEqual(list)) return;
        int index = engines.TopIndex;
        engines.BeginUpdate();
        engines.Items.Clear();
        engines.Items.AddRange(list.ToArray());
        engines.TopIndex = Math.Clamp(index, 0, list.Count - 1);
        engines.EndUpdate();
        UpdateHardwareSummary();
        hints.SetToolTip(engines, string.Join(Environment.NewLine, list));
    }
}
