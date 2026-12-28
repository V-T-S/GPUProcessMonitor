using GPUProcessMonitor.App;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

[Collection("Windows")]
public class WindowTests
{
    [Fact]
    public async Task DashboardSmoke()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Dashboard(new WindowsCollector())
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-15000, -15000)
                };
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await Task.Delay(1800);
                        using var prepaint = new Bitmap(form.Width, form.Height);
                        form.Controls[0].DrawToBitmap(prepaint, form.Controls[0].Bounds);
                        await Task.Delay(1250);
                        Assert.True(form.Rendered);
                        var controls = Tree(form).ToArray();
                        var grid = controls.OfType<DataGridView>().Single();
                        if (Environment.GetEnvironmentVariable("GPU_REQUIRE_COUNTERS") == "1") Assert.True(grid.RowCount > 0);
                        if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string file)
                        {
                            using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                            form.Controls[0].DrawToBitmap(bitmap, form.Controls[0].Bounds);
                            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        controls.OfType<Button>().Single(b => b.Text == "Connections").PerformClick();
                        await Task.Delay(300);
                        var peers = Assert.Single(form.OwnedForms);
                        Assert.Equal(12, Tree(peers).OfType<DataGridView>().Single().ColumnCount);
                        peers.Close();
                        controls.OfType<Button>().Single(b => b.Text == "Compare").PerformClick();
                        var compare = Assert.Single(form.OwnedForms);
                        compare.ClientSize = new(1540, 700);
                        using var firstPaint = new Bitmap(compare.ClientSize.Width, compare.ClientSize.Height);
                        compare.Controls[0].DrawToBitmap(firstPaint, compare.Controls[0].Bounds);
                        await Task.Delay(1700);
                        var children = Tree(compare).ToArray();
                        var grids = children.OfType<DataGridView>().Where(g => g.Visible).ToArray();
                        Assert.Equal(4, grids.Length);
                        var ram = grids.Single(g => g.Columns.Cast<DataGridViewColumn>().Any(c => c.HeaderText == "RAM (MiB)"));
                        Assert.True(ram.RowCount > 0);
                        Assert.Contains(ram.Rows.Cast<DataGridViewRow>(), r => r.Cells[1].Value?.ToString() == Environment.ProcessId.ToString());
                        if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string capture)
                        {
                            using var shot = new Bitmap(compare.ClientSize.Width, compare.ClientSize.Height);
                            compare.Controls[0].DrawToBitmap(shot, compare.Controls[0].Bounds);
                            shot.Save(Path.Combine(Path.GetDirectoryName(capture)!, "compare.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        if (Environment.GetEnvironmentVariable("GPU_CHECK_PANELS") == "1")
                        {
                            var doubleClick = typeof(DataGridView).GetMethod("OnCellDoubleClick",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                            foreach (var panel in grids)
                            {
                                Assert.True(panel.RowCount > 0, panel.Columns[2].HeaderText);
                                var row = panel.Rows[0];
                                string pid = row.Cells[1].Value!.ToString()!;
                                string name = row.Cells[0].Value!.ToString()!;
                                doubleClick.Invoke(panel, [new DataGridViewCellEventArgs(0, 0)]);
                                var window = Assert.Single(compare.OwnedForms);
                                Assert.Contains(name, window.Text);
                                Assert.EndsWith("PID " + pid, window.Text);
                                var widgets = Tree(window).ToArray();
                                var body = widgets.OfType<TextBox>().Single();
                                Assert.Contains("RAM working set", body.Text);
                                foreach (string pageName in new[] { "GPU engines", "Endpoints", "Overview" })
                                {
                                    widgets.OfType<Button>().Single(b => b.Text == pageName).PerformClick();
                                    Assert.NotEmpty(body.Text);
                                }
                                window.Close();
                            }
                        }
                        var presets = children.OfType<ComboBox>().Single(c => c.AccessibleName == "Panels");
                        foreach (int mode in new[] { 1, 2, 3 })
                        {
                            presets.SelectedIndex = mode;
                            compare.PerformLayout();
                            var visible = children.OfType<DataGridView>().Where(g => g.Visible).ToArray();
                            Assert.Equal(mode == 3 ? 8 : 4, visible.Length);
                            var cpu = visible.Single(g => g.Columns[2].HeaderText == "CPU");
                            Assert.True(cpu.RowCount > 0);
                            Assert.NotEqual("—", cpu.Rows[0].Cells[2].Value?.ToString());
                            Assert.Contains(visible, g => g.Columns[2].HeaderText == "Read");
                            if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string panelFile)
                            {
                                using var shot = new Bitmap(compare.ClientSize.Width, compare.ClientSize.Height);
                                compare.Controls[0].DrawToBitmap(shot, compare.Controls[0].Bounds);
                                shot.Save(Path.Combine(Path.GetDirectoryName(panelFile)!, $"panels-{mode}.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                        CheckLayout(children);
                        children.OfType<Button>().Single(b => b.Text == "One table").PerformClick();
                        var unified = Assert.Single(children.OfType<DataGridView>(), g => g.Visible);
                        Assert.Equal(14, unified.ColumnCount);
                        Assert.Contains(unified.Columns.Cast<DataGridViewColumn>(), c => c.HeaderText == "Remote IPs");
                        var query = children.OfType<TextBox>().Single();
                        query.Text = "no-such-process-xyz";
                        Assert.Equal(0, unified.RowCount);
                        query.Text = Environment.ProcessId.ToString();
                        Assert.True(unified.RowCount > 0);
                        var click = typeof(DataGridView).GetMethod("OnCellClick",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                        int index = unified.Rows.Cast<DataGridViewRow>().Single(r =>
                            r.Cells[1].Value?.ToString() == Environment.ProcessId.ToString()).Index;
                        click.Invoke(unified, [new DataGridViewCellEventArgs(0, index)]);
                        children.OfType<Button>().Single(b => b.Text == "Details…").PerformClick();
                        var details = Assert.Single(compare.OwnedForms);
                        var options = Tree(details).ToArray();
                        var content = options.OfType<TextBox>().Single();
                        Assert.Contains("RAM working set", content.Text);
                        Assert.Contains("testhost", content.Text, StringComparison.OrdinalIgnoreCase);
                        foreach (string page in new[] { "GPU engines", "Endpoints" })
                        {
                            options.OfType<Button>().Single(b => b.Text == page).PerformClick();
                            Assert.NotEmpty(content.Text);
                            Assert.DoesNotContain("RAM working set", content.Text);
                        }
                        details.Close();
                        query.Clear();
                        children.OfType<Button>().Single(b => b.Text == "Four tables").PerformClick();
                        var networkGrid = grids.Single(g => g.Columns[2].HeaderText == "Down");
                        var present = compare.GetType().GetMethod("Present")!;
                        Snapshot Frame(double down) => new Snapshot(DateTimeOffset.Now, [], [])
                        {
                            Network = [new GpuProcess(new(new(500,42),"example.exe",null),null,null,[])
                            {
                                DownloadBps = down + 25, UploadBps = 7,
                                Peers = [
                                    new("TCP","8.8.8.8",443,"dns.google",null,null,down,5),
                                    new("UDP","8.8.8.8",53,"dns.google",null,null,25,2),
                                    new("TCP","127.0.0.1",80,null,null,null,0,0)]
                            }]
                        };
                        present.Invoke(compare, [Frame(100), null]);
                        var expand = typeof(DataGridView).GetMethod("OnCellMouseClick",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                        void Expand() => expand.Invoke(networkGrid, [new DataGridViewCellMouseEventArgs(0,0,6,12,
                            new MouseEventArgs(MouseButtons.Left,1,6,12,0))]);
                        Expand();
                        Assert.Equal(3,networkGrid.RowCount);
                        Assert.Equal("125 B/s", networkGrid.Rows[1].Cells[2].Value);
                        present.Invoke(compare, [Frame(150), null]);
                        Assert.Equal("175 B/s", networkGrid.Rows[1].Cells[2].Value);
                        Assert.Equal("7 B/s", networkGrid.Rows[1].Cells[3].Value);
                        if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string rowFile)
                        {
                            using var shot = new Bitmap(networkGrid.Width, networkGrid.Height);
                            networkGrid.DrawToBitmap(shot, networkGrid.ClientRectangle);
                            shot.Save(Path.Combine(Path.GetDirectoryName(rowFile)!, "ip-rows.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Expand();
                        Assert.Equal(1,networkGrid.RowCount);
                        children.OfType<Button>().Single(b => b.Text == "World map").PerformClick();
                        var world = form.OwnedForms.Single(w => w.Text.Contains("World map"));
                        for (int n = 0; n < 50 && Tree(world).OfType<Label>().Any(l => l.Text.StartsWith("Loading offline")); n++)
                            await Task.Delay(100);
                        world.GetType().GetMethod("Present")!.Invoke(world, [Frame(150)]);
                        var worldGrid = Tree(world).OfType<DataGridView>().Single();
                        Assert.Equal(2, worldGrid.RowCount);
                        Assert.Equal("dns.google", worldGrid.Rows[0].Cells[4].Value);
                        Assert.NotEqual("Local / unknown", worldGrid.Rows[0].Cells[2].Value);
                        Assert.Equal("Local / unknown", worldGrid.Rows[1].Cells[2].Value);
                        if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string mapFile)
                        {
                            using var shot = new Bitmap(world.ClientSize.Width,world.ClientSize.Height);
                            world.Controls[0].DrawToBitmap(shot, world.Controls[0].Bounds);
                            shot.Save(Path.Combine(Path.GetDirectoryName(mapFile)!, "world.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        CheckCountry(world, worldGrid, Frame(150));
                        await CheckLatency(world,worldGrid,Frame(150));
                        world.Close();
                        await CheckAutoRoutes(Frame(150));
                        await CheckReplay(Frame(150));
                        compare.Close();
                        form.OpenNetwork();
                        Assert.False(grid.Columns[2].Visible);
                        Assert.True(grid.Columns[9].Visible);
                        Assert.True(grid.Columns[7].Visible && grid.Columns[8].Visible);
                        var metric = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Chart metric");
                        Assert.Equal("Network", metric.Text);
                        metric.SelectedIndex = 1;
                        Assert.Equal("Memory", metric.Text);
                        Assert.True(grid.Columns[2].Visible);
                        var pause = controls.OfType<Button>().Single(b => b.Text == "Pause");
                        pause.PerformClick();
                        Assert.Equal("Resume", pause.Text);
                        var search = controls.OfType<TextBox>().Single();
                        int before = grid.RowCount;
                        search.Text = "impossible-name--00000000";
                        Assert.Equal(0, grid.RowCount);
                        search.Clear();
                        Assert.Equal(before, grid.RowCount);
                        pause.PerformClick();
                        Assert.Equal("Pause", pause.Text);
                        foreach (var selector in controls.OfType<ComboBox>())
                        {
                            var first = selector.SelectedIndex;
                            for (int i = selector.Items.Count - 1; i >= 0; --i) selector.SelectedIndex = i;
                            selector.SelectedIndex = first;
                        }
                        await CheckFullDashboard(form,controls);
                        CheckRestart();
                        var diagnostics=typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.ConnectionDiagnostics")!;
                        foreach(bool route in new[]{false,true})
                        {
                            using var probe=(Form)Activator.CreateInstance(diagnostics,System.Net.IPAddress.Loopback,route)!;
                            probe.ShowInTaskbar=false;
                            probe.StartPosition=FormStartPosition.Manual;
                            probe.Location=new(-15000,-15000);
                            probe.Show();
                            var results=Tree(probe).OfType<DataGridView>().Single();
                            for(int i=0;i<30 && results.RowCount==0;i++) await Task.Delay(50);
                            Assert.Equal(1,results.RowCount);
                            Assert.Equal("Success",results[3,0].Value);
                            Assert.Equal("127.0.0.1",results[1,0].Value);
                            Assert.NotEqual("—",results[2,0].Value);
                            probe.Close();
                        }
                        form.Size = form.MinimumSize;
                        Assert.True(grid.Width > 0 && grid.Height > 0);
                        form.Scale(new SizeF(1.5f, 1.5f));
                        form.PerformLayout();
                        Assert.True(grid.Width >= 600 && grid.Height > 100);
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { form.Close(); }
                };
                Application.Run(form);
                done.TrySetResult();
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void CheckRestart()
    {
        string path=Path.GetTempFileName();
        File.Delete(path);
        try
        {
            for(int pass=0;pass<2;pass++)
            {
                using var app=new Dashboard(new WindowsCollector(),layoutFile:path)
                { ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new(-15000,-15000),ClientSize=new(1900,990) };
                app.Show();
                app.OpenFullDashboard();
                var controls=Tree(app).ToArray();
                var button=controls.OfType<Button>().Single(b=>b.AccessibleName=="Map projection");
                var options=controls.OfType<Button>().Single(b=>b.AccessibleName=="Rotation options");
                var items=options.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().ToArray();
                var view=controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="Dashboard layout");
                var split=controls.OfType<SplitContainer>().Single();
                if(pass==0)
                {
                    view.SelectedIndex=1;
                    split.SplitterDistance=910;
                    button.PerformClick();
                    items.Single(i=>i.Text!.Contains("80 seconds")).PerformClick();
                    items.Single(i=>i.Text=="Westward").PerformClick();
                    items.Single(i=>i.Text=="Rotate when entering full screen").PerformClick();
                    controls.OfType<Button>().Single(b=>b.Visible && b.AccessibleName=="Zoom in").PerformClick();
                }
                else
                {
                    Assert.Equal(1,view.SelectedIndex);
                    Assert.Equal(910,split.SplitterDistance);
                    Assert.Equal("2D map",button.Text);
                    Assert.True(items.Single(i=>i.Text!.Contains("80 seconds")).Checked);
                    Assert.True(items.Single(i=>i.Text=="Westward").Checked);
                    Assert.True(items.Single(i=>i.Text=="Rotate when entering full screen").Checked);
                    Assert.Contains(controls.OfType<Label>(),l=>l.Visible && l.Text=="125%");
                }
                app.Close();
                Assert.True(File.Exists(path));
            }
        }
        finally { File.Delete(path); }
    }

    private static async Task CheckFullDashboard(Dashboard form, Control[] controls)
    {
        var toggle = controls.OfType<Button>().Single(b => b.Text == "Full dashboard");
        form.ClientSize = new(1840,990);
        toggle.PerformClick();
        await Task.Delay(350);
        var widgets = Tree(form).ToArray();
        var view = widgets.OfType<ComboBox>().Single(c => c.AccessibleName == "Dashboard layout");
        var split = widgets.OfType<SplitContainer>().Single();
        Assert.Equal(Orientation.Vertical,split.Orientation);
        Assert.Equal(9,widgets.OfType<DataGridView>().Count(g => g.Visible));
        Assert.Contains(widgets.OfType<Label>(), l => l.Visible && l.Text.Contains("process/IP pairs"));
        Assert.Empty(form.OwnedForms);
        void Capture(string name)
        {
            if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is not string file) return;
            using var shot = new Bitmap(form.ClientSize.Width,form.ClientSize.Height);
            form.Controls[0].DrawToBitmap(shot, form.Controls[0].Bounds);
            shot.Save(Path.Combine(Path.GetDirectoryName(file)!, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Capture("dashboard");
        var globe = widgets.OfType<Button>().Single(b=>b.Visible && b.AccessibleName=="Map projection");
        globe.PerformClick();
        Assert.Equal("2D map",globe.Text);
        var full=widgets.OfType<Button>().Single(b=>b.Text=="Full screen" && b.Visible);
        var rotate=widgets.OfType<Button>().Single(b=>b.Text=="Auto rotate" && b.Visible);
        var canvas=widgets.Single(w=>w.GetType().Name=="MapCanvas" && w.Visible);
        var theme=widgets.OfType<ComboBox>().Single(c=>c.AccessibleName=="Color theme");
        theme.SelectedIndex=3;
        full.PerformClick();
        var presentation=Assert.Single(form.OwnedForms);
        Assert.Equal(FormBorderStyle.None,presentation.FormBorderStyle);
        Assert.True(presentation.Contains(canvas));
        rotate.PerformClick();
        Assert.Equal("Stop rotation",rotate.Text);
        var center=canvas.GetType().GetField("center",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var before=(PointF)center.GetValue(canvas)!;
        await Task.Delay(350);
        Assert.NotEqual(before,(PointF)center.GetValue(canvas)!);
        Assert.False(Tree(presentation).OfType<DataGridView>().Single().Visible);
        if(Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string output)
        {
            using var image=new Bitmap(presentation.Width,presentation.Height);
            presentation.DrawToBitmap(image,presentation.ClientRectangle);
            image.Save(Path.Combine(Path.GetDirectoryName(output)!,"fullscreen.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        rotate.PerformClick();
        full.PerformClick();
        Assert.Empty(form.OwnedForms);
        Assert.True(split.Panel2.Contains(canvas));
        for(int i=1;i<=3;i++)
        {
            theme.SelectedIndex=i;
            Capture(i==3?"globe":"theme-"+i);
        }
        theme.SelectedIndex=0;
        var grip=widgets.OfType<Label>().Single(l=>l.Visible && l.Text.Contains("⠿ World"));
        var drop=grip.PointToClient(split.Panel1.PointToScreen(new(80,80)));
        void Drop() => typeof(Control).GetMethod("OnMouseUp", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(grip,[new MouseEventArgs(MouseButtons.Left,1,drop.X,drop.Y,0)]);
        Drop();
        Assert.True(split.Panel1.Contains(grip));
        drop=grip.PointToClient(split.Panel2.PointToScreen(new(80,80)));
        Drop();
        Assert.True(split.Panel2.Contains(grip));
        view.SelectedIndex = 4;
        Assert.True(split.Panel1Collapsed);
        view.SelectedIndex = 3;
        Assert.True(split.Panel2Collapsed);
        view.SelectedIndex = 2;
        Assert.Equal(Orientation.Horizontal,split.Orientation);
        view.SelectedIndex = 1;
        Assert.Equal(Orientation.Vertical,split.Orientation);
        view.SelectedIndex = 0;
        form.ClientSize = new(1280,700);
        Assert.Equal(Orientation.Horizontal, split.Orientation);
        Assert.True(split.Panel1.Height > 500 && split.Panel2.Height > 500);
        Capture("dashboard-narrow");
        toggle.PerformClick();
        Assert.False(split.Visible);
        toggle.PerformClick();
        Assert.True(split.Visible);
        toggle.PerformClick();
    }

    private static async Task CheckReplay(Snapshot live)
    {
        var folder = Directory.CreateTempSubdirectory("ReplayTest");
        try
        {
            using var archive = new MapArchive(folder.FullName);
            var end = DateTimeOffset.UtcNow;
            archive.Record(MapHistoryTests.Frame(end.AddSeconds(-26), 100));
            archive.Record(MapHistoryTests.Frame(end.AddSeconds(-3), 200));
            var mapType = typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.TrafficMap")!;
            using var map = (Form)Activator.CreateInstance(mapType,archive)!;
            map.StartPosition = FormStartPosition.Manual;
            map.ShowInTaskbar = false;
            map.Location = new(-15000,-15000);
            map.Show();
            mapType.GetMethod("Present")!.Invoke(map,[live]);
            var controls = Tree(map).ToArray();
            var period = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Map period");
            var group = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Group history");
            var table = controls.OfType<DataGridView>().Single();
            Button FindButton(string title) => controls.OfType<Button>().Single(b => b.Text == title);
            foreach (int index in new[] {3,2,1})
            {
                period.SelectedIndex = index;
                for (int i = 0; i < 100 && !group.Enabled; i++) await Task.Delay(30);
                Assert.True(group.Enabled);
                group.SelectedIndex = 1;
                Assert.Equal(1,table.RowCount);
                Assert.Equal("422 B",table[5,0].Value);
                Assert.Equal("44 B",table[6,0].Value);
                group.SelectedIndex = 2;
                Assert.Equal(2,table.RowCount);
                group.SelectedIndex = 3;
                Assert.Equal(3,table.RowCount);
                group.SelectedIndex = 4;
                Assert.Equal(3,table.RowCount);
                Assert.Contains("Shared",table[4,1].Value?.ToString() ?? "");
                group.SelectedIndex = 0;
            }
            FindButton("Replay").PerformClick();
            Assert.Equal("110 B",table[5,0].Value);
            FindButton("Pause").PerformClick();
            var timeline = controls.OfType<TrackBar>().Single();
            timeline.Value = timeline.Maximum;
            typeof(TrackBar).GetMethod("OnScroll",System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(timeline,[EventArgs.Empty]);
            Assert.Equal("210 B",table[5,0].Value);
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Replay speed").SelectedIndex = 3;
            FindButton("Replay").PerformClick();
            for (int i = 0; i < 40 && timeline.Value != timeline.Maximum; i++) await Task.Delay(50);
            Assert.Equal(timeline.Maximum,timeline.Value);
            Assert.Equal("210 B",table[5,0].Value);
            FindButton("Totals").PerformClick();
            Assert.Equal("320 B",table[5,0].Value);
            if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string file)
            {
                using var shot = new Bitmap(map.ClientSize.Width,map.ClientSize.Height);
                map.Controls[0].DrawToBitmap(shot,map.Controls[0].Bounds);
                shot.Save(Path.Combine(Path.GetDirectoryName(file)!, "replay.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            period.SelectedIndex = 0;
            Assert.Equal("175 B/s",table[5,0].Value);
        }
        finally
        {
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }

    private static async Task CheckLatency(Form world,DataGridView grid,Snapshot frame)
    {
        var latency=typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.LiveLatency")!;
        var service=latency.GetProperty("Shared",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var local=frame with { Network=[frame.Network[0] with { Peers=[frame.Network[0].Peers.Last()] }] };
        var toggle=Tree(world).OfType<CheckBox>().Single(c=>c.AccessibleName=="Live ping");
        var canvas=Tree(world).Single(c=>c.GetType().Name=="MapCanvas");
        var trace=(System.Collections.IList)canvas.GetType().GetField("trace",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(canvas)!;
        world.GetType().GetMethod("TraceGlobe",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .Invoke(world,[System.Net.IPAddress.Loopback]);
        for(int i=0;i<30 && trace.Count==0;i++) await Task.Delay(40);
        Assert.Single(trace.Cast<object>());
        var visibility=Tree(world).OfType<Button>().Single(b=>b.AccessibleName=="Toggle trace overlay");
        visibility.PerformClick();
        Assert.Equal("Show traces",visibility.Text);
        Assert.Single(trace.Cast<object>());
        visibility.PerformClick();
        Assert.Equal("Hide traces",visibility.Text);
        Assert.True(Tree(world).OfType<Button>().Single(c=>c.Text=="Clear route").Visible);
        service.GetType().GetMethod("Observe")!.Invoke(service,[local]);
        world.GetType().GetMethod("Present")!.Invoke(world,[local]);
        toggle.Checked=true;
        try
        {
            // The dashboard can replace the loopback fixture while awaiting a ping.
            for(int i=0;i<30;i++)
            {
                await Task.Delay(30);
                world.GetType().GetMethod("Present")!.Invoke(world,[local]);
                if(grid[3,0].Value!.ToString()!.Contains(" ms")) break;
            }
            Assert.Contains("127.0.0.1",grid[3,0].Value!.ToString());
            Assert.Contains(" ms",grid[3,0].Value!.ToString());
            using var image=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(image,canvas.ClientRectangle);
            // Replay a fixture without sending test packets outside loopback.
            var hopType=trace[0]!.GetType();
            var geography=canvas.GetType().GetField("World")!.GetValue(canvas)!;
            var location=geography.GetType().GetMethod("Locate")!.Invoke(geography,["8.8.8.8"]);
            Assert.NotNull(location);
            trace.Add(Activator.CreateInstance(hopType,2,"No reply","",null));
            trace.Add(Activator.CreateInstance(hopType,3,"8.8.8.8","12 ms",location));
            var phase=canvas.GetType().GetField("phaseStart",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            phase.SetValue(canvas,Environment.TickCount64-2550);
            using var next=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(next,canvas.ClientRectangle);
            using var firstBytes=new MemoryStream();
            using var nextBytes=new MemoryStream();
            image.Save(firstBytes,System.Drawing.Imaging.ImageFormat.Png);
            next.Save(nextBytes,System.Drawing.Imaging.ImageFormat.Png);
            Assert.False(firstBytes.ToArray().SequenceEqual(nextBytes.ToArray()));
            var projection=Tree(world).OfType<Button>().Single(b=>b.AccessibleName=="Map projection");
            projection.PerformClick();
            Assert.Equal(3,trace.Count);
            projection.PerformClick();
            Assert.Equal(3,trace.Count);
        }
        finally { toggle.Checked=false; }
        Assert.Equal("127.0.0.1",grid[3,0].Value);
        Tree(world).OfType<Button>().Single(c=>c.Text=="Clear route").PerformClick();
        Assert.Empty(trace);
    }

    private static async Task CheckAutoRoutes(Snapshot frame)
    {
        // Isolate this map from the dashboard sampler. Only loopback is probed.
        var type=typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.TrafficMap")!;
        using var map=(Form)Activator.CreateInstance(type,new object?[]{null})!;
        map.StartPosition=FormStartPosition.Manual;
        map.ShowInTaskbar=false;
        map.Location=new(-15000,-15000);
        map.Show();
        var controls=Tree(map).ToArray();
        var toggle=controls.OfType<CheckBox>().Single(c=>c.AccessibleName=="Auto trace all active connections");
        Assert.False(toggle.Checked);
        Assert.Equal("Trace off",controls.OfType<Button>().Single(b=>b.AccessibleName=="Toggle trace overlay").Text);
        var globe=controls.OfType<Button>().Single(b=>b.AccessibleName=="Map projection");
        var canvas=controls.Single(c=>c.GetType().Name=="MapCanvas");
        Array? Paths()=>(Array?)canvas.GetType().GetProperty("Paths")!.GetValue(canvas);
        var peer=frame.Network[0].Peers.Last();
        Assert.Equal("127.0.0.1",peer.Ip);
        var a=frame.Network[0] with { Peers=[peer] };
        var b=a with { Info=new(new(501,50),"second.exe",null),Peers=[peer,peer with { Ip="127.0.0.2" }] };
        var present=type.GetMethod("Present")!;
        present.Invoke(map,[frame with {Network=[a,b]}]);
        Assert.False(toggle.Checked);
        globe.PerformClick();
        var spin=controls.OfType<Button>().Single(b=>b.Text=="Auto rotate");
        spin.PerformClick();
        toggle.Checked=true;
        Assert.Equal("Stop rotation",spin.Text);
        globe.PerformClick();
        Assert.Equal("3D globe",globe.Text);
        globe.PerformClick();
        Assert.Equal("Stop rotation",spin.Text);
        spin.PerformClick();
        globe.PerformClick();
        for(int i=0;i<40;i++)
        {
            if(Paths() is {Length:3} paths && paths.Cast<object>().All(p=>
                (string?)p.GetType().GetProperty("State")!.GetValue(p)=="Reached")) break;
            await Task.Delay(60);
        }
        var active=Paths()!.Cast<object>().ToArray();
        Assert.Equal(3,active.Length);
        Assert.Equal(2,active.Select(p=>p.GetType().GetProperty("Color")!.GetValue(p)).Distinct().Count());
        Assert.Equal(2,active.Select(p=>p.GetType().GetProperty("Hops")!.GetValue(p)).Distinct().Count());
        controls.OfType<Button>().Single(b=>b.Text=="Hop details").PerformClick();
        var details=Tree(Assert.Single(map.OwnedForms)).OfType<DataGridView>().Single();
        Assert.Equal(3,details.RowCount);
        Assert.Contains("ms",details[5,0].Value!.ToString());
        map.OwnedForms.Single().Close();
        present.Invoke(map,[frame with {Network=[]}]);
        foreach(string view in new[]{"3D globe","2D map"})
        {
            Assert.Equal(view,globe.Text);
            Assert.Equal(3,Paths()!.Length);
            using var shot=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(shot,canvas.ClientRectangle);
            var visibility=controls.OfType<Button>().Single(b=>b.AccessibleName=="Toggle trace overlay");
            visibility.PerformClick();
            Assert.Equal("Show traces",visibility.Text);
            Assert.True(toggle.Checked);
            Assert.Equal(3,Paths()!.Length);
            using var hidden=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(hidden,canvas.ClientRectangle);
            Assert.True(Enumerable.Range(0,canvas.Width).Any(x=>shot.GetPixel(x,12)!=hidden.GetPixel(x,12)));
            visibility.PerformClick();
            Assert.Equal("Hide traces",visibility.Text);
            Assert.Equal(3,Paths()!.Length);
            globe.PerformClick();
        }
        toggle.Checked=false;
        Assert.Null(Paths());
        map.Close();
    }

    private static void CheckCountry(Form world, DataGridView grid, Snapshot frame)
    {
        var first = frame.Network[0];
        var sample = frame with { Network = [
            first with { Peers = first.Peers.Add(new("TCP","8.8.4.4",443,"dns.google",null,null,70,3)) },
            first with { Info = new(new(501,50),"second.exe",null), Peers = [
                new("UDP","8.8.8.8",53,"dns.google",null,null,30,8)] }
        ] };
        var present = world.GetType().GetMethod("Present")!;
        present.Invoke(world,[sample]);
        var controls = Tree(world).ToArray();
        var canvas = controls.Single(c => c.GetType().Name == "MapCanvas");
        Point inside = new((int)(canvas.Width/2f-105*Math.Min(canvas.Width-20,(canvas.Height-48)*2.6)/360),
            (int)(8+(88-37)*(canvas.Height-48)/148d));
        void Mouse(string action,Point at,int delta=0)
        {
            typeof(Control).GetMethod("OnMouse"+action, System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(canvas,
                [new MouseEventArgs(MouseButtons.Left,1,at.X,at.Y,delta)]);
        }
        Mouse("Wheel",inside,600);
        Mouse("Down",inside);
        Mouse("Up",inside);
        Assert.Equal(3,grid.RowCount);
        Assert.True(grid.Columns[7].Visible);
        Assert.Equal("245 B/s",grid[7,0].Value);
        Assert.Equal("10 B/s",grid[8,0].Value);
        Assert.Equal("175 B/s",grid[5,0].Value);
        Assert.Equal("30 B/s",grid[7,2].Value);
        Mouse("Down",inside);
        Mouse("Move",new(inside.X+80,inside.Y+30));
        Mouse("Up",new(inside.X+80,inside.Y+30));
        present.Invoke(world,[sample]);
        Assert.Equal(3,grid.RowCount);
        if (Environment.GetEnvironmentVariable("GPU_UI_CAPTURE") is string file)
        {
            using var shot = new Bitmap(world.ClientSize.Width,world.ClientSize.Height);
            world.Controls[0].DrawToBitmap(shot, world.Controls[0].Bounds);
            shot.Save(Path.Combine(Path.GetDirectoryName(file)!, "country.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        controls.OfType<Button>().Single(b => b.AccessibleName == "Zoom out").PerformClick();
        controls.OfType<Button>().Single(b => b.Text == "Fit map").PerformClick();
        Assert.Contains(controls.OfType<Label>(),l => l.Text == "100%");
        controls.OfType<Button>().Single(b => b.Text.Contains("United States")).PerformClick();
        Assert.Equal(4,grid.RowCount);
        Assert.False(grid.Columns[7].Visible);
        var projection=controls.OfType<Button>().Single(b=>b.AccessibleName=="Map projection");
        projection.PerformClick();
        var screen=controls.OfType<Button>().Single(b=>b.Text=="Full screen");
        screen.PerformClick();
        var auto=controls.OfType<Button>().Single(b=>b.Text=="Auto rotate");
        auto.PerformClick();
        Assert.Equal("Stop rotation",auto.Text);
        Assert.False(grid.Visible);
        Point middle=new(canvas.Width/2,8+(canvas.Height-48)/2);
        double radius=.49*Math.Min(canvas.Width-20,canvas.Height-48);
        Point turn=new(middle.X+(int)(radius*105*Math.PI/180),middle.Y+(int)(radius*37*Math.PI/180));
        Mouse("Down",middle);
        Mouse("Move",turn);
        Mouse("Up",turn);
        Mouse("Wheel",middle,120);
        Mouse("Down",middle);
        Mouse("Up",middle);
        Assert.True(grid.Columns[7].Visible);
        Assert.Equal(3,grid.RowCount);
        Assert.Equal("245 B/s",grid[7,0].Value);
        Assert.True(grid.Visible);
        Assert.Equal("Auto rotate",auto.Text);
        auto.PerformClick();
        Assert.Equal("Stop rotation",auto.Text);
        Assert.False(grid.Visible);
        var usa=new Point(middle.X,middle.Y-(int)(radius*.602));
        Mouse("Down",usa);
        Mouse("Up",usa);
        Assert.Equal("Auto rotate",auto.Text);
        Assert.True(grid.Visible);
        Assert.Equal(3,grid.RowCount);
        present.Invoke(world,[frame]);
        Assert.Equal(1,grid.RowCount);
        Assert.Equal("example.exe",grid[0,0].Value);
        Assert.Equal("8.8.8.8",grid[3,0].Value);
        Assert.Equal("dns.google",grid[4,0].Value);
        Assert.Equal("175 B/s",grid[5,0].Value);
        Assert.Equal("7 B/s",grid[6,0].Value);
        Assert.Equal("175 B/s",grid[7,0].Value);
        Assert.Equal("Auto rotate",auto.Text);
        screen.PerformClick();
        Assert.True(world.Contains(canvas));
        byte[] FramePixels()
        {
            using var shot=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(shot,canvas.ClientRectangle);
            using var stream=new MemoryStream();
            shot.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
            return stream.ToArray();
        }
        var moving=FramePixels();
        Thread.Sleep(120);
        Assert.False(moving.SequenceEqual(FramePixels()));
        var pause=controls.OfType<Button>().Single(b=>b.Text=="Pause motion");
        pause.PerformClick();
        var still=FramePixels();
        Thread.Sleep(80);
        Assert.True(still.SequenceEqual(FramePixels()));
        pause.PerformClick();
        projection.PerformClick();
    }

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

    private static IEnumerable<Control> Tree(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            yield return c;
            foreach (var child in Tree(c)) yield return child;
        }
    }
}



