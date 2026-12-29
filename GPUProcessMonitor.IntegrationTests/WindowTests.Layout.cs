using System.Reflection;
using GPUProcessMonitor.App;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

// Arranging Compare, the globe, replay totals and automatic routes, with real readings where that matters.
public partial class WindowTests
{
    private static void Pointer(Control control, string action, Point at, int delta = 0) => typeof(Control).GetMethod("OnMouse" + action, Hidden)!
        .Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, delta)]);

    private static byte[] Picture(Control control)
    {
        using var shot = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(shot, control.ClientRectangle);
        using var stream = new MemoryStream();
        shot.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    [Fact]
    public async Task RealReadingsCanBeArrangedInCompare() => await Run(() => new Dashboard(new WindowsCollector())
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-15000, -15000) }, async form =>
    {
        form.ClientSize = new(1840, 1000);
        await Until(() => form.Rendered, "chart");
        Press(form, "Compare").PerformClick();
        var compare = Tree(form).Single(c => c.GetType().Name == "CompareWindow");
        var children = Tree(compare).ToArray();
        DataGridView[] Shown() => [.. children.OfType<DataGridView>().Where(g => g.Visible)];
        var ram = Shown().Single(g => g.Columns[2].HeaderText == "RAM (MiB)");
        string own = Environment.ProcessId.ToString();
        await Until(() => Column(ram, 1).Contains(own), "this process");
        var presets = children.OfType<ComboBox>().Single(c => c.AccessibleName == "Panels");
        foreach (int mode in new[] { 1, 2, 3 })
        {
            presets.SelectedIndex = mode;
            Assert.Equal(mode == 3 ? 8 : 4, Shown().Length);
            var cpu = Shown().Single(g => g.Columns[2].HeaderText == "CPU");
            await Until(() => cpu.RowCount > 0 && cpu[2, 0].Value?.ToString() != "—", "processor use");
            Assert.Contains(Shown(), g => g.Columns[2].HeaderText == "Read");
        }
        // New readings must not move rows during the checks.
        Press(form, "Live · Pause").PerformClick();
        CheckLayout(children);
        Press(form, "One table").PerformClick();
        var one = Assert.Single(Shown());
        Assert.Equal(14, one.ColumnCount);
        var query = children.OfType<TextBox>().Single();
        query.Text = "no-such-process-xyz";
        Assert.Equal(0, one.RowCount);
        query.Text = own;
        typeof(DataGridView).GetMethod("OnCellClick", Hidden)!.Invoke(one, [new DataGridViewCellEventArgs(0, Array.IndexOf(Column(one, 1), own))]);
        Press(form, "Details…").PerformClick();
        var details = Tree(form).Single(c => c.GetType().Name == "ProcessDetails");
        var text = Tree(details).OfType<TextBox>().Single();
        Assert.Contains("RAM working set", text.Text);
        foreach (string page in new[] { "GPU engines", "Endpoints" })
        {
            Press(details, page).PerformClick();
            Assert.NotEmpty(text.Text);
            Assert.DoesNotContain("RAM working set", text.Text);
        }
        Press(form, "Back to Compare").PerformClick();
        Assert.Empty(form.OwnedForms);

        // One line for each address, added up over its ports.
        query.Clear();
        Press(form, "Four tables").PerformClick();
        Snapshot Two(double down) => new(DateTimeOffset.Now, [], [])
        {
            Network = [new GpuProcess(new(new(500, 42), "example.exe", null), null, null, [])
            {
                DownloadBps = down + 25, UploadBps = 7,
                Peers = [new("TCP", "8.8.8.8", 443, "dns.google", null, null, down, 5), new("UDP", "8.8.8.8", 53, "dns.google", null, null, 25, 2),
                    new("TCP", "127.0.0.1", 80, null, null, null, 0, 0)]
            }]
        };
        void Present(double down) => compare.GetType().GetMethod("Present")!.Invoke(compare, [Two(down), null]);
        var network = Shown().Single(g => g.Columns[2].HeaderText == "Down");
        void Expand() => typeof(DataGridView).GetMethod("OnCellMouseClick", Hidden)!
            .Invoke(network, [new DataGridViewCellMouseEventArgs(0, 0, 6, 12, new MouseEventArgs(MouseButtons.Left, 1, 6, 12, 0))]);
        Present(100);
        Expand();
        Assert.Equal(3, network.RowCount);
        Assert.Equal("125 B/s", network[2, 1].Value);
        Present(150);
        Assert.Equal("175 B/s", network[2, 1].Value);
        Assert.Equal("7 B/s", network[3, 1].Value);
        Expand();
        Assert.Equal(1, network.RowCount);

        Press(form, "Monitor").PerformClick();
        form.Size = form.MinimumSize;
        form.Scale(new SizeF(1.5f, 1.5f));
        form.PerformLayout();
        Assert.True(Grid(form).Width >= 600 && Grid(form).Height > 100, Grid(form).Size.ToString());
    });

    [Fact]
    public async Task MapZoomsDragsAndPicksCountriesInBothViews() => await Run(() => Window(Usual), async form =>
    {
        Press(form, "Compare").PerformClick();
        form.ClientSize = new(1840, 1000);
        var map = await OpenMap(form);
        var canvas = (Control)Canvas(map);
        var list = Named(form, "Connections on the map");
        await Until(() => list.RowCount == 2, "connections");
        PointF Center() => (PointF)canvas.GetType().GetField("center", Hidden)!.GetValue(canvas)!;
        bool Chosen(string place) => Tree(map).OfType<Label>().Any(l => l.Visible && l.Text == place);
        string home = "United States of America";
        // A point in North America on the flat map.
        Point inside = new((int)(canvas.Width / 2f - 105 * Math.Min(canvas.Width - 20, (canvas.Height - 48) * 2.6) / 360), (int)(8 + (88 - 37) * (canvas.Height - 48) / 148d));
        Pointer(canvas, "Wheel", inside, 600);
        Assert.DoesNotContain(Tree(map).OfType<Label>(), l => l.Text == "100%");
        Pointer(canvas, "Down", inside);
        Pointer(canvas, "Up", inside);
        Assert.True(Chosen(home));
        Assert.Equal(2, list.RowCount);
        var before = Center();
        Pointer(canvas, "Down", inside);
        Pointer(canvas, "Move", new(inside.X + 80, inside.Y + 30));
        Pointer(canvas, "Up", new(inside.X + 80, inside.Y + 30));
        Assert.NotEqual(before, Center());
        Assert.True(Chosen(home));
        Press(map, "Fit map").PerformClick();
        Assert.Contains(Tree(map).OfType<Label>(), l => l.Text == "100%");
        Press(map, "All countries").PerformClick();

        Press(map, "3D globe").PerformClick();
        Press(map, "Auto rotate").PerformClick();
        Point middle = new(canvas.Width / 2, 8 + (canvas.Height - 48) / 2);
        double radius = .49 * Math.Min(canvas.Width - 20, canvas.Height - 48);
        var at = Center();
        Point turn = new(middle.X + (int)(radius * (at.X + 105) * Math.PI / 180), middle.Y + (int)(radius * (37 - at.Y) * Math.PI / 180));
        Pointer(canvas, "Down", middle);
        Pointer(canvas, "Move", turn);
        Pointer(canvas, "Up", turn);
        // Dragging stops the rotation.
        Assert.NotNull(Press(map, "Auto rotate"));
        Pointer(canvas, "Down", middle);
        Pointer(canvas, "Up", middle);
        Assert.True(Chosen(home), "globe at " + Center());
        Assert.Equal(2, list.RowCount);

        var moving = Picture(canvas);
        await Task.Delay(150);
        Assert.False(moving.SequenceEqual(Picture(canvas)));
        Press(map, "Pause motion").PerformClick();
        Press(form, "Live · Pause").PerformClick();
        var still = Picture(canvas);
        await Task.Delay(150);
        Assert.True(still.SequenceEqual(Picture(canvas)));
    });

    [Fact]
    public async Task MapReplayTotalsAreExact()
    {
        var folder = Directory.CreateTempSubdirectory("gpu-monitor-map-");
        using (var archive = new MapArchive(folder.FullName))
        {
            var end = DateTimeOffset.UtcNow;
            archive.Record(MapHistoryTests.Frame(end.AddSeconds(-26), 100));
            archive.Record(MapHistoryTests.Frame(end.AddSeconds(-3), 200));
            await Run(() => Window(Usual), async form =>
            {
                typeof(Dashboard).GetField("archive", Hidden)!.SetValue(form, archive);
                Press(form, "Compare").PerformClick();
                var map = await OpenMap(form);
                Press(map, "History").PerformClick();
                var period = (ComboBox)Tree(map).Single(c => c.AccessibleName == "Map period");
                var group = (ComboBox)Tree(map).Single(c => c.AccessibleName == "Group history");
                var past = Named(form, "Map history");
                foreach (int index in new[] { 3, 2, 1 })
                {
                    period.SelectedIndex = index;
                    await Until(() => group.Enabled && past.RowCount > 0, "history " + index);
                    foreach (var (by, rows) in new[] { (1, 1), (2, 2), (3, 3), (4, 3) })
                    {
                        group.SelectedIndex = by;
                        Assert.Equal(rows, past.RowCount);
                        if (by != 1) continue;
                        Assert.Equal("422 B", past[1, 0].Value);
                        Assert.Equal("44 B", past[2, 0].Value);
                    }
                    Assert.Contains(Column(past, 0), t => t.Contains("Shared"));
                    group.SelectedIndex = 0;
                }
                Press(map, "Replay").PerformClick();
                Assert.Equal("110 B", past[1, 0].Value);
                Press(map, "Pause").PerformClick();
                var timeline = Tree(map).OfType<TrackBar>().Single();
                timeline.Value = timeline.Maximum;
                typeof(TrackBar).GetMethod("OnScroll", Hidden)!.Invoke(timeline, [EventArgs.Empty]);
                Assert.Equal("210 B", past[1, 0].Value);
                Press(map, "Totals").PerformClick();
                Assert.Equal("320 B", past[1, 0].Value);
            });
        }
        folder.Delete(true);
    }

    [Fact]
    public async Task MapTracesAllConnectionsAndShowsPingTimes()
    {
        // Only addresses of this PC are contacted.
        var first = Row(500, 42, "editor.exe", Notepad, 30, 2048);
        first = first with { Peers = [first.Peers[0] with { Ip = "127.0.0.1" }] };
        var second = Row(501, 50, "second.exe", null, 10, 1024);
        second = second with { Peers = [second.Peers[0] with { Ip = "127.0.0.1" }, second.Peers[0] with { Ip = "127.0.0.2" }] };
        bool quiet = false;
        await Run(() => Window(() => quiet ? Frame(first, second) with { Network = [] } : Frame(first, second)), async form =>
        {
            Press(form, "Compare").PerformClick();
            var map = await OpenMap(form);
            var canvas = (Control)Canvas(map);
            var list = Named(form, "Connections on the map");
            await Until(() => list.RowCount == 3, "connections");
            var ping = Tree(map).OfType<CheckBox>().Single(c => c.AccessibleName == "Live ping");
            ping.Checked = true;
            await Until(() => list[0, 0].Value!.ToString()!.Contains(" ms"), "ping time");
            ping.Checked = false;
            Assert.DoesNotContain(" ms", list[0, 0].Value!.ToString());

            var all = Tree(map).OfType<CheckBox>().Single(c => c.AccessibleName == "Auto trace all active connections");
            Assert.False(all.Checked);
            Press(map, "Routes").PerformClick();
            all.Checked = true;
            object[] Paths() => [.. ((Array?)canvas.GetType().GetProperty("Paths")!.GetValue(canvas))?.Cast<object>() ?? []];
            object? Of(object path, string name) => path.GetType().GetProperty(name)!.GetValue(path);
            await Until(() => Paths() is { Length: 3 } p && p.All(x => (string?)Of(x, "State") == "Reached"), "three routes");
            Assert.Equal(2, Paths().Select(p => Of(p, "Color")).Distinct().Count());
            // Two programs with the same address share one measurement.
            Assert.Equal(2, Paths().Select(p => Of(p, "Hops")).Distinct().Count());
            // A reading without connections does not erase finished routes.
            quiet = true;
            await Until(() => list.RowCount == 0 || Column(list, 0).Length == 0, "quiet reading");
            foreach (string next in new[] { "3D globe", "Flat map" })
            {
                Assert.Equal(3, Paths().Length);
                var drawn = Picture(canvas);
                Press(map, "Hide traces").PerformClick();
                Assert.False(drawn.SequenceEqual(Picture(canvas)));
                Assert.True(all.Checked);
                Assert.Equal(3, Paths().Length);
                Press(map, "Show traces").PerformClick();
                Press(map, next).PerformClick();
            }
            all.Checked = false;
            Assert.Empty(Paths());
        });
    }

    [Theory]
    [InlineData("--map", false, false)]
    [InlineData("--globe", true, false)]
    [InlineData("--orbit", true, true)]
    public async Task MapSwitchesOpenTheMap(string look, bool globe, bool full) => await Run(() => Window(Usual), async form =>
    {
        typeof(Dashboard).GetMethod("StartMap", Hidden)!.Invoke(form, [look]);
        var map = (Form)typeof(Dashboard).GetField("trafficMap", Hidden)!.GetValue(form)!;
        var canvas = Canvas(map);
        Assert.True(map.Visible);
        Assert.Equal(globe, (bool)canvas.GetType().GetProperty("Globe")!.GetValue(canvas)!);
        Assert.Equal(full, form.OwnedForms.Length == 1);
        if (full) Assert.NotNull(Press(form.OwnedForms[0], "Stop rotation"));
        await Task.CompletedTask;
    });

    [Fact]
    public async Task MapKeepsItsViewAndRotationChoices() => await Run(() => Window(Usual), async form =>
    {
        var map = await OpenMap(form);
        MulticastDelegate Of(string name) => (MulticastDelegate)map.GetType().GetField(name, Hidden)!.GetValue(map)!;
        var options = Tree(map).OfType<Button>().Single(b => b.AccessibleName == "Rotation options").ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().ToArray();
        ToolStripMenuItem Option(string text) => options.Single(i => i.Text!.Contains(text));
        Press(map, "3D globe").PerformClick();
        foreach (string text in new[] { "80 seconds", "Westward", "Rotate when entering" }) Option(text).PerformClick();
        Tree(map).OfType<Button>().Single(b => b.AccessibleName == "Zoom in").PerformClick();
        // This is what the settings folder keeps between two starts.
        var view = Of("ReadView").DynamicInvoke()!;
        string saved = System.Text.Json.JsonSerializer.Serialize(view, view.GetType());
        foreach (string text in new[] { "40 seconds", "Eastward", "Rotate when entering" }) Option(text).PerformClick();
        Press(map, "Flat map").PerformClick();
        Of("RestoreView").DynamicInvoke(System.Text.Json.JsonSerializer.Deserialize(saved, view.GetType()));
        Assert.NotNull(Press(map, "Flat map"));
        foreach (string text in new[] { "80 seconds", "Westward", "Rotate when entering" }) Assert.True(Option(text).Checked, text);
        Assert.Contains(Tree(map).OfType<Label>(), l => l.Visible && l.Text == "125%");
    });

    [Fact]
    public async Task LayoutsAndStartScreenAreSaved()
    {
        var folder = Directory.CreateTempSubdirectory("gpu-monitor-layout-");
        string file = Path.Combine(folder.FullName, "settings.json"), layouts = Path.Combine(folder.FullName, "layouts.json");
        File.WriteAllText(file, """{"MapHistory":false}""");
        // Written by the old dashboard, which kept other details as well.
        File.WriteAllText(layouts, """{"Last":{"View":1,"MapFirst":true},"Named":{"Old one":{"View":2,"Width":0.5,"Height":0.5,"MapFirst":true,"Resources":{"Charts":[4,5],"Tables":[5,4],"ChartWidths":[0.5,0.5],"TableWidths":[0.5,0.5],"ChartRatio":0.5,"TableRatio":0.5,"Height":230,"Combined":false,"Preset":4},"Map":{"Globe":true,"Zoom":2,"X":10,"Y":20,"Ratio":0.6,"Columns":null,"Rotating":false},"Bounds":{"Location":{"IsEmpty":true,"X":0,"Y":0},"Size":{"IsEmpty":true,"Width":0,"Height":0},"X":0,"Y":0,"Width":0,"Height":0,"Left":0,"Top":0,"Right":0,"Bottom":0,"IsEmpty":true},"Maximized":false}}}""");
        try
        {
            await Run(() => Window(Usual, settings: new(file)), async form =>
            {
                typeof(Dashboard).GetField("layoutFile", Hidden)!.SetValue(form, layouts);
                void Do(string method, params object?[] with) => typeof(Dashboard).GetMethod(method, Hidden)!.Invoke(form, with);
                Press(form, "Settings").PerformClick();
                var list = Tree(form).OfType<ComboBox>().Single(c => c.AccessibleName == "Saved layout");
                void Load(string name)
                {
                    Do("ListLayouts", name);
                    Assert.Equal(name, list.Text);
                    typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", Hidden)!.Invoke(list, [EventArgs.Empty]);
                }
                string Panels() => Tree(form).OfType<Button>().Single(b => b.Text.StartsWith("Panels (")).Text;
                bool MapOpen() => (bool)typeof(Dashboard).GetField("mapOpen", Hidden)!.GetValue(form)!;
                Load("Old one");
                Assert.Equal("Panels (2)…", Panels());
                Assert.False(MapOpen());
                Assert.True(Press(form, "Delete layout").Enabled);

                var size = form.Size;
                await OpenMap(form);
                Do("KeepLayout", "Mine");
                Assert.Equal("Mine", list.Text);
                Press(form, "Reset view").PerformClick();
                Assert.Equal("Panels (4)…", Panels());
                Assert.False(MapOpen());
                Assert.False(Press(form, "Delete layout").Enabled);
                form.Size = form.MinimumSize;
                Load("Mine");
                Assert.Equal(size, form.Size);
                Assert.Equal("Panels (2)…", Panels());
                Assert.True(MapOpen());
                Do("RemoveLayout", "Mine");
                string text = File.ReadAllText(layouts);
                Assert.DoesNotContain("Mine", text);
                Assert.Contains("Old one", text);
                Assert.Contains("MapFirst", text);

                // A damaged file is left alone.
                File.WriteAllText(layouts, "{ damaged");
                Assert.Throws<TargetInvocationException>(() => Do("KeepLayout", "New"));
                Assert.Equal("{ damaged", File.ReadAllText(layouts));

                Assert.Equal("Settings", typeof(Dashboard).GetProperty("CurrentScreen", Hidden)!.GetValue(form));
                Tree(form).OfType<ComboBox>().Single(c => c.AccessibleName == "Start screen").SelectedIndex = 1;
                Assert.True(new SettingsFile(file).Load().StartOnCompare);
            });
            await Run(() => Window(Usual, settings: new(file)), async form =>
            {
                Assert.Equal("Compare", typeof(Dashboard).GetProperty("CurrentScreen", Hidden)!.GetValue(form));
                await Task.CompletedTask;
            });
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(OperationCategory.Network, "Remote=203.0.113.9; Port=443", "203.0.113.9")]
    [InlineData(OperationCategory.Network, "Remote=127.0.0.1; Port=443", null)]
    [InlineData(OperationCategory.Network, "Remote=0.0.0.0", null)]
    [InlineData(OperationCategory.Network, "Port=443", null)]
    public void OnlyRealAddressesCanBeBlocked(OperationCategory category, string evidence, string? expected) =>
        Assert.Equal(expected, EventGroup.Address(new(Guid.NewGuid(), DateTimeOffset.Now, 5, 42, "a.exe", category, "Test", "Connect", evidence)));

    private static void CheckLayout(Control[] children)
    {
        var menu = children.OfType<Button>().Single(b => b.Text.StartsWith("Panels (")).ContextMenuStrip!;
        var grids = children.OfType<DataGridView>().ToArray();
        for (int id = 7; id > 0; id--)
        {
            menu.Items[id].PerformClick();
            Assert.Equal(id, grids.Count(g => g.Visible));
        }
        Assert.False(menu.Items[0].Enabled);
        for (int id = 1; id < 8; id++)
        {
            menu.Items[id].PerformClick();
            Assert.Equal(id + 1, grids.Count(g => g.Visible));
        }
        static void Mouse(Control control, string action, Point p)
        {
            var method = typeof(Control).GetMethod("OnMouse" + action,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            method.Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0)]);
        }
        var ram = grids.Single(g => g.Visible && g.Columns[2].HeaderText == "RAM (MiB)");
        var own = ram.Rows.Cast<DataGridViewRow>().Single(r => r.Cells[1].Value?.ToString() == Environment.ProcessId.ToString());
        ram.FirstDisplayedScrollingRowIndex = own.Index;
        var bounds = ram.GetCellDisplayRectangle(0, own.Index, false);
        Mouse(ram, "Down", new(bounds.Left + 12, bounds.Top + 10));
        Mouse(ram, "Up", new(bounds.Left + 12, 12));
        Assert.Equal(Environment.ProcessId.ToString(), ram.Rows[0].Cells[1].Value?.ToString());
        var titles = children.OfType<Label>().Where(l => l.AccessibleDescription == "Drag to move within this group").ToArray();
        Assert.Equal(16, titles.Length);
        foreach (var title in titles.Where(t => t.Text.EndsWith("Network")))
        {
            var cell = title.Parent!;
            var surface = cell.Parent!;
            var next = surface.Controls.Cast<Control>().Single(c => c.Top == 0 && c.Left > 0 && c.Left < cell.Width * 2);
            int width = cell.Width;
            var edge = new Point(cell.Right + 3, 45);
            Mouse(surface, "Down", edge);
            Mouse(surface, "Move", new(edge.X + 45, edge.Y));
            Mouse(surface, "Up", edge);
            Assert.True(cell.Width > width);
            var target = title.PointToClient(next.PointToScreen(new Point(30,15)));
            Mouse(title, "Down", new(5,5));
            Mouse(title, "Move", target);
            Mouse(title, "Up", target);
            title.Capture = false;
            Assert.True(cell.Left > next.Left);
        }
        menu.Items.Cast<ToolStripItem>().Single(i => i.Text == "Reset layout").PerformClick();
        Assert.Equal(4, grids.Count(g => g.Visible));
    }
}
