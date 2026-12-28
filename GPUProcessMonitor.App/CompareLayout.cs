using System.Text.Json;

namespace GPUProcessMonitor.App;

internal sealed partial class CompareWindow
{
    internal Action? SaveEmbeddedLayout { get; private set; }
    internal Action ResetPanels { get; private set; } = null!;
    internal Label Grip { get; private set; }
    internal Func<Workspace> CaptureLayout = null!;
    internal Action<Workspace> RestoreLayout = null!;
    internal sealed record Workspace(int[] Charts, int[] Tables, double[] ChartWidths, double[] TableWidths,
        double ChartRatio, double TableRatio, int Height, bool Combined, int Preset, int Range = 0, ColumnLayout[]? Columns = null);

    private void ConfigureLayout(TableLayoutPanel layout, Control divider, Button customize, string[] names,
        TableLayoutPanel[] panels, bool remember, bool embedded)
    {
        int[][] presets = [[0,1,2,3], [4,5,6,7], [4,3,5,2], [0,1,2,3,4,5,6,7]];
        string path = Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root, embedded && openDetails == null ? "full-layout.json" : "compare-layout.json");
        int preferred = 202;
        bool changing = false;
        int Px(int size) => LogicalToDeviceUnits(size);
        void ResizeCharts()
        {
            bool two = active.Count(x => x) > 4;
            int min = Px(two ? 236 : 135);
            int max = Math.Max(min, layout.ClientSize.Height - layout.Padding.Vertical - Px(two ? 351 : 264));
            int next = Math.Clamp(Px(preferred), min, max);
            if ((int)layout.RowStyles[1].Height != next) layout.RowStyles[1].Height = next;
        }
        void Apply(int[] ids, Workspace? saved = null)
        {
            bool two = ids.Length > 4;
            preferred = saved?.Height ?? (two ? 272 : 202);
            layout.SuspendLayout();
            for (int i = 0; i < 8; i++)
            {
                active[i] = ids.Contains(i);
                panels[i].RowStyles[0].Height = Px(two ? 21 : 28);
                panels[i].RowStyles[1].Height = Px(two ? 32 : 42);
                panels[i].RowStyles[2].Height = Px(two ? 21 : 26);
            }
            ResizeCharts();
            four.Text = ids.Length switch { 4 => "Four tables", 8 => "Eight tables", 1 => "Panel table", _ => $"{ids.Length} tables" };
            customize.Text = $"Panels ({ids.Length})…";
            cards.Configure(ids, saved?.ChartWidths, saved?.ChartRatio ?? .5);
            split.Configure(saved?.Tables ?? ids, saved?.TableWidths, saved?.TableRatio ?? .5);
            layout.ResumeLayout(true);
            RefreshRows();
        }
        void SetPreset(int index)
        {
            changing = true;
            preset.SelectedIndex = index;
            changing = false;
        }
        var menu = new ContextMenuStrip { Renderer=new Dashboard.LayoutRenderer(), ShowCheckMargin = true, ShowImageMargin = false, AutoClose = true };
        customize.ContextMenuStrip = menu;
        menu.Opening += (_, _) => SyncChecks();
        Disposed += (_, _) => menu.Dispose();
        for (int i = 0; i < names.Length; i++)
        {
            int id = i;
            var item = new ToolStripMenuItem(names[i]);
            item.Click += (_, _) =>
            {
                var ids = cards.Order;
                if (ids.Length == 1 && ids[0] == id) return;
                int[] Toggle(int[] values) => values.Contains(id) ? values.Where(x => x != id).ToArray() : [.. values, id];
                var next = Toggle(ids);
                var tableOrder = Toggle(split.Order);
                SetPreset(4);
                Apply(next);
                split.Configure(tableOrder);
                SyncChecks();
            };
            menu.Items.Add(item);
        }
        void SyncChecks()
        {
            for (int i = 0; i < 8; i++)
            {
                ((ToolStripMenuItem)menu.Items[i]).Checked = active[i];
                menu.Items[i].Enabled = !active[i] || active.Count(x => x) > 1;
            }
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Select all", null, (_, _) => { SetPreset(3); Apply(presets[3]); });
        menu.Items.Add("Match tables to charts", null, (_, _) =>
            split.Configure(cards.Order, cards.Weights, cards.Fraction));
        int defaultPreset = embedded && openDetails == null ? 3 : 0;
        ResetPanels = () => { SetPreset(defaultPreset); Apply(presets[defaultPreset]); Mode(false); };
        menu.Items.Add("Reset layout", null, (_, _) => ResetPanels());
        menu.Items.Add("Done", null, (_, _) => menu.Close());
        menu.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && menu.Items.Cast<ToolStripItem>().Take(8).Any(i => i.Selected))
                e.Cancel = true;
        };
        void ShowMenu()
        {
            SyncChecks();
            menu.Show(customize, new Point(0,customize.Height));
        }
        customize.Click += (_, _) => ShowMenu();
        preset.SelectedIndexChanged += (_, _) =>
        {
            if (changing || preset.SelectedIndex < 0) return;
            if (preset.SelectedIndex == 4) ShowMenu();
            else Apply(presets[preset.SelectedIndex]);
        };
        cards.Rearranged += () => SetPreset(4);
        split.Rearranged += () => SetPreset(4);
        layout.SizeChanged += (_, _) => ResizeCharts();
        divider.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Soft, 2);
            e.Graphics.DrawLine(pen, divider.Width / 2 - 24, divider.Height / 2, divider.Width / 2 + 24, divider.Height / 2);
        };
        divider.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) divider.Capture = true; };
        divider.MouseMove += (_, e) =>
        {
            if (!divider.Capture || e.Button != MouseButtons.Left) return;
            preferred = Math.Clamp((cards.Height + e.Y - divider.Height / 2) * 96 / DeviceDpi, 100, 1800);
            ResizeCharts();
        };
        divider.DoubleClick += (_, _) => { preferred = cards.Order.Length > 4 ? 272 : 202; ResizeCharts(); };

        SetPreset(defaultPreset);
        Apply(presets[defaultPreset]);
        CaptureLayout = () => new(cards.Order, split.Order, cards.Weights, split.Weights,
            cards.Fraction, split.Fraction, preferred, combined, preset.SelectedIndex, range.SelectedIndex,
            tables.Select(ColumnLayout.Read).ToArray());
        RestoreLayout = saved =>
        {
            if (saved.Charts is { Length: >= 1 and <= 8 } && saved.Tables != null &&
                saved.Charts.All(i => i is >= 0 and < 8) && saved.Charts.Distinct().Count() == saved.Charts.Length &&
                saved.Charts.Order().SequenceEqual(saved.Tables.Order()) && saved.Height is >= 100 and <= 1800)
            {
                SetPreset(saved.Preset is >= 0 and < 4 && presets[saved.Preset].SequenceEqual(saved.Charts)
                    ? saved.Preset : 4);
                Apply(saved.Charts, saved);
                Mode(saved.Combined);
                range.SelectedIndex = Math.Clamp(saved.Range,0,3);
                if (saved.Columns?.Length == tables.Length)
                    for (int i=0;i<tables.Length;i++) saved.Columns[i]?.Apply(tables[i]);
            }
        };
        if (!remember) return;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Workspace>(File.ReadAllText(path)) is { } saved)
                RestoreLayout(saved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        void SaveWorkspace()
        {
            var state = CaptureLayout();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(state));
                File.Move(temp, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (embedded) SaveEmbeddedLayout = SaveWorkspace;
        else FormClosed += (_, _) => SaveWorkspace();
    }
}

