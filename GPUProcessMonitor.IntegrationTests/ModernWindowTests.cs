using System.Diagnostics;
using System.Reflection;
using GPUProcessMonitor.App;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

// Themes and icons are shared by all windows, so window tests never run side by side.
[CollectionDefinition("Windows", DisableParallelization = true)]
public class WindowCollection;

[Collection("Windows")]
public class ModernWindowTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly AdapterId Board = new(1, 0);
    private static readonly string Notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");

    private sealed class Replay(Func<Snapshot> next) : ICollector
    {
        public Snapshot Sample(CancellationToken token) => next();
        public void Dispose() { }
    }

    private static GpuProcess Row(int pid, long created, string name, string? path, double load, double? down = null) =>
        new(new(new(pid, created), name, path), pid * 1048576L, 5242880, [new(new(0, "3D"), load)])
        { DownloadBps = down, UploadBps = down / 2, TcpConnections = 2,
          Peers = down == null ? [] : [new("TCP", "8.8.8.8", 443, "dns.google", 1, 1, down, down / 2)] };

    private static Snapshot Frame(params GpuProcess[] rows) => new(DateTimeOffset.UtcNow,
        [new(new(Board, "Test GPU", 8L << 30, 16L << 30), 3L << 30, 1L << 30, [new(new(0, "3D"), 42)], [.. rows])], [])
        { Network = [.. rows.Where(r => r.DownloadBps.HasValue)], NetworkStatus = "Test" };

    private static Snapshot Usual() => Frame(Row(500, 42, "editor.exe", Notepad, 30, 2048), Row(600, 43, "plain.exe", null, 12),
        Row(700, 44, "xmrig.exe", @"C:\missing\xmrig.exe", 5, 4096));

    private static IEnumerable<Control> Tree(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Tree(c).Prepend(c));

    private static Dashboard Window(Func<Snapshot> data, bool modern = true, SettingsFile? settings = null) =>
        new(new Replay(data), settings, modern: modern)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-15000, -15000) };

    private static async Task Until(Func<bool> ready, string what)
    {
        for (int i = 0; i < 100; i++) { if (ready()) return; await Task.Delay(50); }
        Assert.Fail("Timed out: " + what);
    }

    private static async Task Run(Func<Dashboard> create, Func<Dashboard, Task> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = create();
                form.Shown += async (_, _) =>
                {
                    try { await Until(() => Grid(form).RowCount > 0, "first rows"); await check(form); }
                    catch (Exception e) { done.TrySetException(e); }
                    finally
                    {
                        foreach (var other in form.OwnedForms) other.Close();
                        form.Close();
                    }
                };
                Application.Run(form);
                done.TrySetResult();
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static DataGridView Grid(Control form) => Tree(form).OfType<DataGridView>().First(g => g.GetType().Name == "ProcessTable");
    private static Button Press(Control form, string text) => Tree(form).OfType<Button>().First(b => b.Text == text && b.Visible);
    private static void Select(DataGridView grid, string name) =>
        grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(r => r.Cells[0].Value?.ToString() == name).Cells[0];
    private static void DoubleClick(DataGridView grid, int column) => typeof(DataGridView).GetMethod("OnCellDoubleClick", Hidden)!
        .Invoke(grid, [new DataGridViewCellEventArgs(column, grid.CurrentCell!.RowIndex)]);

    [Fact]
    public async Task MenuShowsOneScreenAtATime() => await Run(() => Window(Usual), async form =>
    {
        string[] names = ["Monitor", "Activity & evidence", "Connections", "Compare", "Scan & update", "Rules", "Settings"];
        foreach (string name in names.Reverse())
        {
            Press(form, name).PerformClick();
            await Task.Delay(20);
            Assert.Equal(name, Assert.Single(Tree(form), c => c.Visible && names.Contains(c.AccessibleName)).AccessibleName);
        }
        await Until(() => form.Rendered, "chart");
    });

    [Fact]
    public async Task StartsOnTheAdapterInUseAndKeepsTheUsersChoice()
    {
        var usual = Usual();
        var idle = new Adapter(new(new(9, 0), "Virtual display", 1, 1), null, null, [], []);
        await Run(() => Window(() => usual with { Timestamp = DateTimeOffset.UtcNow, Adapters = usual.Adapters.Insert(0, idle) }), async form =>
        {
            var devices = Tree(form).OfType<ComboBox>().Single(c => c.Text.StartsWith("GPU "));
            Assert.Contains("Test GPU", devices.Text);
            devices.SelectedIndex = 0;
            Assert.Equal(0, Grid(form).RowCount);
            await Task.Delay(1500);
            Assert.Equal(0, devices.SelectedIndex);
        });
    }

    [Fact]
    public async Task ShowsTheSameReadingsAsTheClassicWindow()
    {
        var frame = Usual();
        await Run(() => Window(() => frame), async form =>
        {
            using var classic = Window(() => frame, false);
            classic.Show();
            await Until(() => Grid(classic).RowCount > 0, "classic rows");
            static string[] Cells(DataGridView g) => g.Rows.Cast<DataGridViewRow>()
                .Select(r => string.Join("|", r.Cells.Cast<DataGridViewCell>().Select(c => c.Value))).ToArray();
            Assert.Equal(3, Grid(form).RowCount);
            Assert.Equal(Cells(Grid(classic)), Cells(Grid(form)));
            string[] shown = Grid(form).Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Select(c => c.HeaderText).ToArray();
            Assert.Equal(["Name", "PID", "GPU", "Memory", "Down", "Up"], shown);
            static string[] Totals(Control root) => Tree(root).Where(c => c.GetType().Name == "MetricCard")
                .Select(c => c.AccessibleName ?? "").ToArray();
            foreach (string value in new[] { "42.0%", "3,072.0 MiB", "1,024.0 MiB" })
            {
                Assert.Contains(Totals(form), t => t.Contains(value));
                Assert.Contains(Totals(classic), t => t.Contains(value));
            }
            Assert.Contains(Totals(form), t => t.StartsWith("Network 9.0 KiB/s"));
            classic.Close();
        });
    }

    [Fact]
    public async Task DoubleClickOpensActivityOrConnections() => await Run(() => Window(Usual), async form =>
    {
        // Not started: no recording, only the real activity window.
        typeof(Dashboard).GetField("behavior", Hidden)!.SetValue(form, new BehaviorMonitor(new BehaviorOptions()));
        var grid = Grid(form);
        Select(grid, "editor.exe");
        DoubleClick(grid, 0);
        var activity = Assert.Single(form.OwnedForms);
        Assert.Equal("Process activity & evidence", activity.Text);
        var key = (ProcessKey?)activity.GetType().GetField("process", Hidden)!.GetValue(activity);
        Assert.Equal(new ProcessKey(500, 42), key);
        activity.Close();
        foreach (int column in new[] { 7, 8 })
        {
            Select(grid, "xmrig.exe");
            DoubleClick(grid, column);
            var connections = Assert.Single(form.OwnedForms);
            Assert.StartsWith("Connections", connections.Text);
            Assert.Equal("pid:700", Tree(connections).OfType<TextBox>().Single().Text);
            connections.Close();
        }
        await Task.CompletedTask;
    });

    [Fact]
    public async Task SuggestionsAndBlockingStayWithinThisStage() => await Run(() => Window(Usual), async form =>
    {
        await Until(() => Tree(form).Any(c => c.Text == "Suggested actions (1)"), "suggestion");
        Assert.Contains(Tree(form), c => c.Text.Contains("Miner-like executable name"));
        Select(Grid(form), "editor.exe");
        var planned = Tree(form).OfType<Button>().Where(b => b.Text is "Block network…" or "Alert only").ToArray();
        Assert.Equal(3, planned.Length);
        Assert.All(planned, b => Assert.False(b.Enabled));
        Assert.True(Press(form, "Copy path").Enabled);
        Select(Grid(form), "plain.exe");
        await Until(() => !Press(form, "Copy path").Enabled, "no path");
    });

    [Fact]
    public async Task EndProcessNeedsTheTickAndCancelKeepsItRunning()
    {
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1")
            { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var row = Row(child.Id, child.StartTime.ToFileTime(), "ping.exe", child.MainModule?.FileName, 1);
            await Run(() => Window(() => Frame(row)), async form =>
            {
                Task Answer(bool accept)
                {
                    var finished = new TaskCompletionSource();
                    form.BeginInvoke(async () =>
                    {
                        try
                        {
                            await Until(() => form.OwnedForms.Any(f => f.Text == "Confirm"), "confirmation");
                            var dialog = form.OwnedForms.Single(f => f.Text == "Confirm");
                            var go = Press(dialog, "End process");
                            Assert.False(go.Enabled);
                            Assert.Contains(Tree(dialog), c => c.Text.StartsWith("What can go wrong:"));
                            if (accept)
                            {
                                Tree(dialog).OfType<CheckBox>().Single().Checked = true;
                                Assert.True(go.Enabled);
                                go.PerformClick();
                            }
                            else Press(dialog, "Cancel").PerformClick();
                            finished.SetResult();
                        }
                        catch (Exception e)
                        {
                            finished.SetException(e);
                            foreach (var open in form.OwnedForms) open.Close();
                        }
                    });
                    Press(form, "End process…").PerformClick();
                    return finished.Task;
                }
                await Answer(false);
                Assert.False(child.HasExited);
                await Answer(true);
                await Until(() => child.HasExited, "process end");
            });
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    [Fact]
    public async Task IconChoiceAppliesAndIsSaved()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gpu-monitor-test-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, "settings.json");
        var theme = typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.Theme")!.GetField("ShowIcons", Hidden)!;
        Directory.CreateDirectory(folder);
        try
        {
            // Written by an earlier version: icons are on by default. No map history from a test.
            File.WriteAllText(file, """{"DashboardVersion":1,"MapHistory":false}""");
            Assert.True(new SettingsFile(file).Load().ShowIcons);
            foreach (bool expected in new[] { true, false })
                await Run(() => Window(Usual, settings: new(file)), async form =>
                {
                    Assert.Equal(expected, theme.GetValue(null));
                    int Indent() => Grid(form).Columns[0].DefaultCellStyle.Padding.Left;
                    int height = Grid(form).Rows[0].Height, indent = Indent();
                    Press(form, "Settings").PerformClick();
                    var box = Tree(form).OfType<CheckBox>().Single(c => c.Text == "Show program icons");
                    Assert.Equal(expected, box.Checked);
                    if (!expected) return;
                    box.Checked = false;
                    Assert.True(Indent() < indent);
                    Assert.Equal(height, Grid(form).Rows[0].Height);
                    Assert.False(new SettingsFile(file).Load().ShowIcons);
                    await Task.CompletedTask;
                });
        }
        finally { theme.SetValue(null, true); Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task EveryThemeAndSizeIsReadable() => await Run(() => Window(Usual), async form =>
    {
        var theme = typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.Theme")!;
        Color Tone(string name) => (Color)theme.GetField(name, Hidden)!.GetValue(null)!;
        static double Light(Color c)
        {
            static double Part(int v) => v / 255d <= .04045 ? v / 255d / 12.92 : Math.Pow((v / 255d + .055) / 1.055, 2.4);
            return .2126 * Part(c.R) + .7152 * Part(c.G) + .0722 * Part(c.B);
        }
        static double Contrast(Color a, Color b) => (Math.Max(Light(a), Light(b)) + .05) / (Math.Min(Light(a), Light(b)) + .05);
        var select = Tree(form).OfType<ComboBox>().Concat([(ComboBox)typeof(Dashboard).GetField("palette", Hidden)!.GetValue(form)!]).Last();
        string? folder = Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE");
        string[] themes = ["Midnight", "Cyberpunk", "Matrix", "Cyber Atlas"];
        try
        {
            for (int style = 0; style < themes.Length; style++)
            {
                Press(form, "Settings").PerformClick();
                Press(form, themes[style]).PerformClick();
                Assert.Equal(style, select.SelectedIndex);
                foreach (string text in new[] { "Ink", "Soft", "Mint", "Orange" })
                foreach (string back in new[] { "Background", "Panel", "Raised" })
                    Assert.True(Contrast(Tone(text), Tone(back)) >= 4.5, $"{themes[style]}: {text} on {back}");
                foreach (var size in new[] { form.MinimumSize, new Size(1340, 930), new Size(1900, 1040) })
                {
                    form.Size = size;
                    foreach (string screen in new[] { "Monitor", "Rules", "Settings" })
                    {
                        Press(form, screen).PerformClick();
                        await Task.Delay(60);
                        foreach (var button in Tree(form).OfType<Button>().Where(b => b.Visible))
                        {
                            Assert.True(button.Width >= button.GetPreferredSize(Size.Empty).Width - 14, $"{screen} {size}: {button.Text} is cut off");
                            // Wrapped buttons can scroll, but nothing may start outside its container.
                            Assert.True(button.Left >= 0 && button.Right <= button.Parent!.ClientSize.Width + 1, $"{screen} {size}: {button.Text} is outside");
                        }
                        if (screen == "Monitor")
                        {
                            var grid = Grid(form);
                            Assert.True(grid.Height >= 170, $"{size}: list is {grid.Height} high");
                            Assert.Equal(grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible), grid.DisplayRectangle.Width);
                            if (size.Width >= 1340) Assert.True(grid.Columns[0].Width >= 230, $"{size}: names get {grid.Columns[0].Width}");
                            Assert.Equal(Tone("Panel"), grid.Rows[1].Cells[0].InheritedStyle.BackColor);
                            Assert.Equal(Tone("Selected"), grid.Rows[0].Cells[0].InheritedStyle.SelectionBackColor);
                            Assert.False(((ScrollableControl)Press(form, "All details").Parent!).HorizontalScroll.Visible);
                            // Actions must be visible or reachable by scrolling.
                            Assert.True(Press(form, "All details").Parent!.Height >= 70, $"{size}: no room for process actions");
                        }
                        if (folder == null) continue;
                        await Task.Delay(500);
                        using var shot = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                        form.Controls[0].DrawToBitmap(shot, form.Controls[0].Bounds);
                        shot.Save(Path.Combine(folder, $"{style}-{screen}-{size.Width}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
        }
        finally { select.SelectedIndex = 0; }
    });
}
