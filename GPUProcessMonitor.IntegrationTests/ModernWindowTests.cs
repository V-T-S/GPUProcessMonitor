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

    private static Dashboard Window(Func<Snapshot> data, bool modern = true, SettingsFile? settings = null)
    {
        var form = new Dashboard(new Replay(data), settings, modern: modern)
            { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-15000, -15000) };
        // The rules of this PC must not decide a test.
        typeof(Dashboard).GetField("readFirewall", Hidden)!.SetValue(form, (Func<FirewallState>)Firewall);
        // No test window can ever reach the real firewall.
        Use(form, new FakeFirewall());
        return form;
    }

    private static void Use(Dashboard form, FakeFirewall fake, FirewallBackups? backups = null)
    {
        typeof(Dashboard).GetField("storedRules", Hidden)!.SetValue(form, (Func<Dictionary<string, string>>)fake.Rules);
        typeof(Dashboard).GetField("sendAdmin", Hidden)!.SetValue(form, (Func<AdminRequest, Task<AdminResult>>)(request =>
            Task.FromResult(backups == null || request.Action is AdminAction.Install or AdminAction.Uninstall ? new AdminResult(false, "Not in tests") : new AdminWork(fake, backups).Change(request))));
        if (backups == null) return;
        typeof(Dashboard).GetField("backups", Hidden)!.SetValue(form, backups);
        typeof(Dashboard).GetField("readFirewall", Hidden)!.SetValue(form, (Func<FirewallState>)(() =>
            new(FirewallRule.MarkDuplicates([.. fake.Stored.Select(r => FirewallReader.Describe(r.Key, r.Value))]), DateTimeOffset.Now, true, true)));
    }

    private static FirewallState Firewall()
    {
        FirewallRule R(string id, string text, RuleSource source = RuleSource.Local) => FirewallRule.Parse(id, "v2.33|" + text, source);
        const string twin = @"Action=Allow|Active=TRUE|Dir=Out|App=C:\Fixture\twin.exe|EmbedCtxt=Windows Firewall Control|";
        FirewallRule[] few = [R("1", $"Action=Block|Active=TRUE|Dir=Out|Protocol=6|RPort=443|App={Notepad}|Name=Stop notes|EmbedCtxt=Windows Firewall Control|") with { File = Notepad },
            R("2", twin + "Name=Twin one|"), R("3", twin + "Name=Twin two|"),
            R("4", @"Action=Allow|Active=TRUE|Dir=In|App=C:\Fixture\gone.exe|Name=Gone|") with { Missing = true },
            R("5", "Action=Allow|Active=FALSE|Dir=In|Name=Core networking|Svc=example|"),
            R("6", @"Action=Block|Active=TRUE|Dir=Out|App=C:\Fixture\company.exe|Name=Company|", RuleSource.Policy)];
        return new(FirewallRule.MarkDuplicates([.. few, .. Enumerable.Range(0, 60).Select(i => R("n" + i, $@"Action=Allow|Active=TRUE|Dir=Out|App=C:\Fixture\zz{i:00}.exe|Name=Usual|"))]),
            DateTimeOffset.Now, true, true);
    }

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
        await done.Task.WaitAsync(TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE") == null ? 45 : 90));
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

    // Not started: no Windows subscriptions, no Defender scans and nothing written to disk.
    private static BehaviorMonitor Record(Dashboard form, params OperationEvent[] events)
    {
        var monitor = new BehaviorMonitor(new BehaviorOptions(AutomaticProtection: false), persistent: false);
        typeof(Dashboard).GetField("behavior", Hidden)!.SetValue(form, monitor);
        foreach (var e in events) typeof(BehaviorMonitor).GetMethod("Publish", Hidden)!.Invoke(monitor, [e]);
        return monitor;
    }
    private static Control Screen(Control form) => Tree(form).Single(c => c.Visible && Screens.Contains(c.AccessibleName));
    private static readonly string[] Screens = ["Monitor", "Activity & evidence", "Connections", "Compare", "Scan & update", "Rules", "Settings"];
    private static DataGridView Named(Control form, string name) => Tree(form).OfType<DataGridView>().Single(g => g.AccessibleName == name);
    private static string[] Column(DataGridView grid, int column) => [.. grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells[column].Value?.ToString() ?? "")];
    private static OperationEvent Seen(int pid, long created, string name, int age, string operation, string evidence, string? reason = null, string? path = null) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(-age), pid, created, name, OperationCategory.Network, "Test provider", operation, evidence,
            Severity: reason == null ? "Info" : "High", Reason: reason, Path: path);

    [Fact]
    public async Task DoubleClickOpensActivityOrConnections() => await Run(() => Window(Usual), async form =>
    {
        Record(form, Seen(500, 42, "editor.exe", 5, "Connect", "Remote=192.0.2.1"), Seen(700, 44, "xmrig.exe", 4, "Connect", "Remote=192.0.2.2"));
        var grid = Grid(form);
        Select(grid, "editor.exe");
        DoubleClick(grid, 0);
        Assert.Equal("Activity & evidence", Screen(form).AccessibleName);
        Assert.Equal(["500"], Column(Named(form, "Events"), 2));
        Assert.True(Tree(form).Single(c => c.AccessibleName == "Process summary").Visible);
        Press(form, "Its connections").PerformClick();
        Assert.Equal("Connections", Screen(form).AccessibleName);
        Assert.Equal(["500"], Column(Named(form, "Connections list"), 1));
        Press(form, "Its activity").PerformClick();
        Assert.Equal(["500"], Column(Named(form, "Events"), 2));
        Press(form, "Show all processes").PerformClick();
        Assert.Equal(["700", "500"], Column(Named(form, "Events"), 2));
        Press(form, "Monitor").PerformClick();
        foreach (int column in new[] { 7, 8 })
        {
            Select(grid, "xmrig.exe");
            DoubleClick(grid, column);
            Assert.Equal("Connections", Screen(form).AccessibleName);
            Assert.Contains(Tree(form), c => c.Visible && c.Text == "Showing only xmrig.exe (PID 700)");
            Assert.Equal(["700"], Column(Named(form, "Connections list"), 1));
            Press(form, "Back to Monitor").PerformClick();
        }
        Assert.Empty(form.OwnedForms);
        await Task.CompletedTask;
    });

    [Fact]
    public async Task RepeatsAreGroupedAndAlertsCanBeReviewedOrIgnored()
    {
        string program = Path.Combine(Path.GetTempPath(), "gpu-monitor-test-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(program, "first version");
        try
        {
            const string reason = "Restricted destination used";
            OperationEvent Alert(int age) => Seen(700, 44, "xmrig.exe", age, "Restricted destination", "Remote=192.0.2.9", reason, program);
            await Run(() => Window(Usual), async form =>
            {
                var monitor = Record(form, Alert(30), Alert(20), Alert(10), Seen(700, 44, "xmrig.exe", 5, "Connect", "Remote=192.0.2.2"));
                void Publish(OperationEvent e) => typeof(BehaviorMonitor).GetMethod("Publish", Hidden)!.Invoke(monitor, [e]);
                bool Suggested() => Tree(form).Any(c => c.Text == reason + ". A lead, not proof.");
                await Until(Suggested, "suggestion for the alert");
                Press(form, "Activity & evidence").PerformClick();
                var events = Named(form, "Events");
                Assert.Equal(["", "▸ ×3"], Column(events, 4));
                Assert.Equal("Restricted destination · 192.0.2.9", events[3, 1].Value);
                // The alert waiting for a review is shown first.
                Assert.Equal(1, events.CurrentCell!.RowIndex);
                Assert.Contains("192.0.2.9", Tree(form).Single(c => c.AccessibleName == "Evidence details").Text);
                typeof(DataGridView).GetMethod("OnCellClick", Hidden)!.Invoke(events, [new DataGridViewCellEventArgs(4, 1)]);
                Assert.Equal(["", "▾ ×3", "", "", ""], Column(events, 4));
                var repeats = Tree(form).OfType<CheckBox>().Single(c => c.Text == "Group repeats");
                repeats.Checked = false;
                Assert.Equal(4, events.RowCount);
                repeats.Checked = true;

                Press(form, "Mark reviewed").PerformClick();
                Assert.Equal("Reviewed", events[6, 1].Value);
                await Until(() => !Suggested(), "suggestion gone after review");
                Press(form, "Undo").PerformClick();
                Assert.Equal("To review", events[6, 1].Value);
                Press(form, "Mark reviewed").PerformClick();
                Publish(Alert(0));
                await Until(() => Suggested(), "a new alert after the review");

                await Until(() => events[6, 0].Value?.ToString() == "To review", "new alert in the list");
                Press(form, "Ignore from now on").PerformClick();
                await Until(() => events[6, 0].Value?.ToString() == "Ignored", "ignored");
                await Until(() => !Suggested(), "suggestion gone after ignoring");
                int before = monitor.SnapshotEvents().Length;
                Publish(Alert(0));
                Assert.Equal(before + 1, monitor.SnapshotEvents().Length);
                await Task.Delay(1200);
                Assert.False(Suggested());
                Press(form, "Ignored alerts (1)").PerformClick();
                Assert.Contains(Tree(form), c => c.Visible && c.Text == "Alert me again");
                File.WriteAllText(program, "another version of the file");
                await Until(() => Suggested(), "alerts return when the program file changes");
                await Until(() => Tree(form).Any(c => c.Text.StartsWith("Ended because the program file changed")), "note about the ended ignore");
                Assert.Empty(form.OwnedForms);
            });
        }
        finally { File.Delete(program); }
    }

    [Fact]
    public async Task ActivityFiltersKeepTheChosenEvent() => await Run(() => Window(Usual), async form =>
    {
        var monitor = Record(form, Seen(500, 42, "editor.exe", 9, "Connect", "Remote=192.0.2.1"), Seen(500, 41, "editor.exe", 8, "Accept", "Remote=192.0.2.3"),
            Seen(700, 44, "xmrig.exe", 7, "Lookup", "QueryName=example.test", "Check this"));
        Press(form, "Activity & evidence").PerformClick();
        var events = Named(form, "Events");
        var search = (TextBox)Tree(form).Single(c => c.AccessibleName == "Search events");
        search.Text = "example.test";
        Assert.Equal(["xmrig.exe"], Column(events, 1));
        search.Text = "500";
        Assert.Equal(2, events.RowCount);
        search.Text = "";
        events.CurrentCell = events[0, 2];
        Press(form, "Only this process").PerformClick();
        // Another process that had the same number earlier is not mixed in.
        Assert.Equal(["Connect · 192.0.2.1"], Column(events, 3));
        Press(form, "Show all processes").PerformClick();
        events.CurrentCell = events[0, 2];
        typeof(BehaviorMonitor).GetMethod("Publish", Hidden)!.Invoke(monitor, [Seen(600, 43, "plain.exe", 0, "Connect", "Remote=192.0.2.8")]);
        await Until(() => events.RowCount == 4, "new event");
        Assert.Equal("Connect · 192.0.2.1", events.CurrentRow!.Cells[3].Value);
        var category = (ComboBox)Tree(form).Single(c => c.AccessibleName == "Category");
        category.SelectedItem = "Registry operations";
        Assert.Equal(0, events.RowCount);
        Assert.Contains(Tree(form), c => c.Visible && c.Text.StartsWith("No matching events"));
    });

    [Fact]
    public async Task OldWindowToolsOpenInsideTheWindow() => await Run(() => Window(Usual), async form =>
    {
        using var self = Process.GetCurrentProcess();
        var monitor = Record(form, Seen(self.Id, self.StartTime.ToFileTime(), "self.exe", 3, "Connect", "Remote=192.0.2.1"));
        async Task Opens(string screen, string button, string page, string text)
        {
            Press(form, screen).PerformClick();
            Press(form, button).PerformClick();
            await Until(() => Tree(form).Any(c => c.Visible && c.AccessibleName == page), page);
            var content = Tree(form).Single(c => c.AccessibleName == page);
            Assert.Contains(Tree(content), c => c.Visible && c.Text.Contains(text));
            Assert.DoesNotContain(Tree(form), c => c.Visible && Screens.Contains(c.AccessibleName));
            Assert.Empty(form.OwnedForms);
            Press(form, "Back to " + screen).PerformClick();
            Assert.Equal(screen, Screen(form).AccessibleName);
        }
        await Opens("Activity & evidence", "Coverage / losses", "Telemetry coverage", "Kernel ETW");
        Select(Grid(form), "editor.exe");
        await Opens("Monitor", "All details", "Process details", "editor.exe");
        await Opens("Settings", "Counter diagnostics", "Counter diagnostics", "Test GPU");
        // Settings changed on the page reach the running monitor.
        Press(form, "Activity & evidence").PerformClick();
        Press(form, "Monitoring settings").PerformClick();
        Assert.Equal("Rules", Screen(form).AccessibleName);
        Assert.DoesNotContain(Tree(form), c => c.AccessibleName == "Restricted destination IPs");
        var kinds = Tree(form).OfType<CheckedListBox>().Single(c => c.Visible);
        Assert.Equal(12, kinds.CheckedItems.Count);
        kinds.SetItemChecked(0, false);
        Press(form, "Save changes").PerformClick();
        Assert.Equal(OperationCategory.All & ~OperationCategory.ProcessThread, monitor.Options.Categories);
        Assert.Contains(Tree(form), c => c.Visible && c.Text == "Saved");
        Press(form, "Usage limits").PerformClick();
        Tree(form).OfType<NumericUpDown>().Single(c => c.Visible && c.AccessibleName == "GPU use (%)").Value = 90;
        Press(form, "Save").PerformClick();
        Press(form, "Rules").PerformClick();
        Press(form, "Usage limits").PerformClick();
        Assert.Equal(90, Tree(form).OfType<NumericUpDown>().Single(c => c.Visible && c.AccessibleName == "GPU use (%)").Value);
        // The menu closes a page as well.
        Press(form, "Activity & evidence").PerformClick();
        Press(form, "Coverage / losses").PerformClick();
        Press(form, "Connections").PerformClick();
        Assert.Equal("Connections", Screen(form).AccessibleName);
    });

    [Fact]
    public async Task ConnectionsKeepTheChoiceAndOfferPingInTheWindow()
    {
        var local = Row(500, 42, "editor.exe", Notepad, 30, 2048);
        local = local with { Peers = [local.Peers[0] with { Ip = "127.0.0.1" }, local.Peers[0] with { Ip = "127.0.0.2", Port = 80 }] };
        await Run(() => Window(() => Frame(local, Row(700, 44, "xmrig.exe", null, 5, 4096))), async form =>
        {
            Press(form, "Connections").PerformClick();
            var list = Named(form, "Connections list");
            Assert.Equal(12, list.Columns.Count);
            Assert.Equal(3, list.RowCount);
            list.CurrentCell = list.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[3].Value, "127.0.0.2")).Cells[0];
            await Task.Delay(2300);
            Assert.Equal("127.0.0.2", list.CurrentRow!.Cells[3].Value);
            Press(form, "Ping").PerformClick();
            Assert.Contains(Tree(form), c => c.Visible && c.Text == "127.0.0.2");
            await Until(() => Tree(form).OfType<DataGridView>().Any(g => g.Visible && g.ColumnCount == 4 && g.RowCount > 0), "ping reply");
            Press(form, "Back to Connections").PerformClick();
            Assert.Empty(form.OwnedForms);
            Assert.True(Press(form, "Block this IP…").Enabled);
        });
    }

    private static Control Find(Control form, string name) => Tree(form).Single(c => c.Visible && c.AccessibleName == name);

    [Fact]
    public async Task RulesAreListedAndFiltered() => await Run(() => Window(Usual), async form =>
    {
        Press(form, "Rules").PerformClick();
        var list = Named(form, "Rules list");
        await Until(() => list.RowCount == 66, "rules");
        Assert.Contains(Tree(form), c => c.Visible && c.Text.Contains("66 rules") && c.Text.Contains("found, manages 3") && c.Text.Contains("without a rule: blocked"));
        void Pick(string name, int column = 0) => list.CurrentCell = list.Rows.Cast<DataGridViewRow>().First(r => Equals(r.Cells[column].Value, name)).Cells[0];
        Pick("notepad.exe");
        Assert.Equal("Stops this program from connecting out. Only under the conditions below.", Tree(Find(form, "Selected rule")).OfType<Label>().ElementAt(1).Text);
        Assert.Contains("Ports on the other side: 443", Find(form, "Rule details").Text);
        foreach (string name in new[] { "Edit…", "Turn off", "Delete", "Back up and restore…", "Import…" }) Assert.True(Press(form, name).Enabled, name);
        Assert.True(Press(form, "Open location").Enabled);

        Press(form, "Invalid or duplicate (3)").PerformClick();
        Assert.Equal(["Duplicate", "Duplicate", "Invalid"], Column(list, 4).Order());
        Press(form, "Invalid or duplicate (3)").PerformClick();
        var search = Find(form, "Search rules");
        search.Text = "fixture !zz !twin";
        Assert.Equal(["company.exe", "gone.exe"], Column(list, 0).Order());
        ((ComboBox)Find(form, "Managed by")).SelectedItem = "Organization policy";
        Assert.Equal(["company.exe"], Column(list, 0));
        // A rule of the organization is view-only.
        foreach (string name in new[] { "Edit…", "Turn off", "Delete" }) Assert.False(Press(form, name).Enabled, name);
        search.Text = "";
        ((ComboBox)Find(form, "Managed by")).SelectedIndex = 0;
        ((ComboBox)Find(form, "Rule type")).SelectedItem = "Block";
        Assert.Equal(["company.exe", "notepad.exe"], Column(list, 0));
        ((ComboBox)Find(form, "Rule type")).SelectedItem = "Turned off";
        Assert.Equal(["Core networking"], Column(list, 0));
        Assert.Equal("Off", list[4, 0].Value);
        search.Text = "nothing like this";
        Assert.Contains(Tree(form), c => c.Visible && c.Text == "No rules match these filters.");
        Assert.False(Find(form, "Rules").Controls.Count == 0 || Press(form, "Export…").Enabled);
    });

    [Fact]
    public async Task AlertRulesCanBeAddedChangedAndReviewed() => await Run(() => Window(Usual), async form =>
    {
        var monitor = Record(form);
        var file = (AlertRuleFile)typeof(Dashboard).GetField("alertRules", Hidden)!.GetValue(form)!;
        file.Changed += () => monitor.Use(file.Rules);
        await Until(() => Tree(form).Any(c => c.Text == "Suggested actions (1)"), "suggestion");
        // One click on a suggestion.
        Press(form, "Alert only").PerformClick();
        await Until(() => Tree(form).Any(c => c.Visible && c.Text == "Alert is on"), "alert is on");
        Assert.Equal(@"C:\missing\xmrig.exe", Assert.Single(file.Rules).Target);

        // The other buttons only fill in the form.
        Select(Grid(form), "editor.exe");
        Press(form, "Alert me…").PerformClick();
        Assert.Equal("Rules", Screen(form).AccessibleName);
        Assert.Equal(Notepad, Find(form, "Applies to").Text);
        Assert.Single(file.Rules);
        Press(form, "Cancel").PerformClick();
        Press(form, "Connections").PerformClick();
        await Until(() => Press(form, "Alert on this IP").Enabled, "chosen connection");
        Press(form, "Alert on this IP").PerformClick();
        Assert.Equal("8.8.8.8", Find(form, "Applies to").Text);
        Assert.NotEqual("", Find(form, "Only for this program").Text);
        Find(form, "Only for this program").Text = Notepad;
        Assert.True(Press(form, "Block…").Enabled);
        Press(form, "Add alert").PerformClick();
        Assert.Equal((AlertKind.Address, "8.8.8.8", Notepad), (file.Rules[1].Kind, file.Rules[1].Target, file.Rules[1].Program));
        var list = Named(form, "Rules list");
        await Until(() => list.RowCount == 68, "rules");
        Assert.Equal("8.8.8.8 (notepad.exe)", list.CurrentRow!.Cells[0].Value);

        // The connection of the running program raises the alert.
        await Until(() => Tree(form).Any(c => c.Visible && c.Text == "Review 1 new"), "new alert");
        Assert.Equal("1 new", list.CurrentRow.Cells[4].Value);
        Press(form, "Review 1 new").PerformClick();
        Assert.Equal("Activity & evidence", Screen(form).AccessibleName);
        Assert.Equal(["editor.exe"], Column(Named(form, "Events"), 1));
        Press(form, "Mark reviewed").PerformClick();
        Press(form, "Rules").PerformClick();
        await Until(() => Equals(list.CurrentRow!.Cells[4].Value, "On"), "reviewed");

        Press(form, "Turn off").PerformClick();
        Assert.False(file.Rules[1].On);
        Assert.Equal("Off", list.CurrentRow!.Cells[4].Value);
        Press(form, "Edit…").PerformClick();
        Find(form, "Applies to").Text = "not an address";
        Assert.False(Press(form, "Save alert").Enabled);
        Find(form, "Applies to").Text = "192.0.2.0/24";
        Press(form, "Save alert").PerformClick();
        Assert.True(file.Rules.Length == 2 && file.Rules[1] is { Target: "192.0.2.0/24", On: false });
        Press(form, "Delete").PerformClick();
        Assert.Single(file.Rules);
        Press(form, "Undo delete").PerformClick();
        Assert.Equal(2, file.Rules.Length);
        Assert.False(file.Rules[1].On);

        // File and registry use cannot be seen without administrator access, and the rule says so.
        Press(form, "New rule").PerformClick();
        ((ComboBox)Find(form, "Rule for")).SelectedItem = "File or registry path";
        Find(form, "Applies to").Text = @"C:\Fixture\Private";
        Press(form, "Add alert").PerformClick();
        Assert.Equal("Needs administrator", list.CurrentRow!.Cells[4].Value);
    });

    [Fact]
    public async Task CompareIsAScreenWithDetailsInTheWindow() => await Run(() => Window(Usual), async form =>
    {
        Press(form, "Compare").PerformClick();
        var tables = Tree(form).OfType<DataGridView>().Where(g => g.GetType().Name == "Ranking" && g.Visible).ToArray();
        Assert.Equal(4, tables.Length);
        await Until(() => tables.All(t => t.RowCount > 0) || tables.Count(t => t.RowCount > 0) >= 3, "compare rows");
        var choices = Tree(form).OfType<ComboBox>().Where(c => c.Visible).ToArray();
        choices.Single(c => c.AccessibleName == "Panels").SelectedIndex = 3;
        Assert.Equal(8, Tree(form).OfType<DataGridView>().Count(g => g.GetType().Name == "Ranking" && g.Visible));
        Press(form, "One table").PerformClick();
        var one = Tree(form).OfType<DataGridView>().Single(g => g.GetType().Name == "Ranking" && g.Visible);
        Assert.Equal(3, one.RowCount);
        Assert.Empty(form.OwnedForms);
        await Task.CompletedTask;
    });

    [Fact]
    public async Task SuggestionsOfferBlockingOnlyWithAKnownFile() => await Run(() => Window(Usual), async form =>
    {
        await Until(() => Tree(form).Any(c => c.Text == "Suggested actions (1)"), "suggestion");
        Assert.Contains(Tree(form), c => c.Text.Contains("Miner-like executable name"));
        Select(Grid(form), "editor.exe");
        var planned = Tree(form).OfType<Button>().Where(b => b.Visible && b.Text is "Block network…").ToArray();
        Assert.Equal(2, planned.Length);
        Assert.All(planned, b => Assert.True(b.Enabled));
        Assert.True(Press(form, "Copy path").Enabled);
        Select(Grid(form), "plain.exe");
        await Until(() => !Press(form, "Copy path").Enabled, "no path");
        Assert.Contains(Tree(form).OfType<Button>(), b => b.Visible && b.Text == "Block network…" && !b.Enabled);
    });

    private static Task Confirm(Dashboard form, Action<Form> act)
    {
        var finished = new TaskCompletionSource();
        form.BeginInvoke(async () =>
        {
            try
            {
                await Until(() => form.OwnedForms.Any(f => f.Text == "Confirm"), "confirmation");
                var dialog = form.OwnedForms.Single(f => f.Text == "Confirm");
                try { act(dialog); }
                finally { if (dialog.Visible) dialog.Close(); }
                finished.SetResult();
            }
            catch (Exception e) { finished.SetException(e); }
        });
        return finished.Task;
    }

    private static void Tick(Form dialog) => Tree(dialog).OfType<CheckBox>().Single(c => c.Text.StartsWith("I understand")).Checked = true;

    [Fact]
    public async Task BlockingAsksForTheTimeAndCanBeUndone()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gpm-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Run(() => Window(Usual), async form =>
            {
                var fake = new FakeFirewall();
                fake.Stored["foreign"] = @"v2.33|Action=Allow|Active=TRUE|Dir=Out|App=C:\Fixture\a.exe|Name=Foreign|EmbedCtxt=Windows Firewall Control|";
                Use(form, fake, new(folder));
                Select(Grid(form), "editor.exe");
                Button Block() => Tree(form).OfType<Button>().Last(b => b.Visible && b.Enabled && b.Text == "Block network…");
                var asked = Confirm(form, dialog => Press(dialog, "Cancel").PerformClick());
                Block().PerformClick();
                await asked;
                Assert.Single(fake.Stored);

                asked = Confirm(form, dialog =>
                {
                    var go = Press(dialog, "Block network");
                    var time = (ComboBox)Find(dialog, "Duration");
                    Assert.Equal(0, time.SelectedIndex);
                    Tick(dialog);
                    Assert.False(go.Enabled);
                    time.SelectedItem = "10 minutes";
                    Assert.True(go.Enabled);
                    if (Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE") is { } shots)
                    {
                        using var image = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(image, new(Point.Empty, dialog.Size));
                        image.Save(Path.Combine(shots, "block-dialog.png"));
                    }
                    go.PerformClick();
                });
                Block().PerformClick();
                await asked;
                var list = Named(form, "Rules list");
                await Until(() => fake.Stored.Count == 2 && list.CurrentRow != null && Equals(list.CurrentRow.Cells[1].Value, "Block"), "blocked");
                Assert.Equal("Rules", Screen(form).AccessibleName);
                Assert.Equal("10 min left", list.CurrentRow!.Cells[3].Value);
                Assert.Single(fake.Tasks);

                // An own rule is undone with one click.
                Press(form, "Unblock").PerformClick();
                await Until(() => fake.Stored.Count == 1 && fake.Tasks.Count == 0, "unblocked");

                // A rule of another program asks first and leaves a backup.
                await Until(() => list.Rows.Cast<DataGridViewRow>().Any(r => Equals(r.Cells[0].Value, "a.exe")), "foreign rule");
                list.CurrentCell = list.Rows.Cast<DataGridViewRow>().First(r => Equals(r.Cells[0].Value, "a.exe")).Cells[0];
                asked = Confirm(form, dialog => { Assert.Contains(Tree(dialog), c => c.Text.Contains("may change it back")); Tick(dialog); Press(dialog, "Turn off").PerformClick(); });
                Press(form, "Turn off").PerformClick();
                await asked;
                await Until(() => fake.Stored["foreign"].Contains("Active=FALSE"), "turned off");
                Assert.Single(new FirewallBackups(folder).List());

                Press(form, "Back up and restore…").PerformClick();
                await Until(() => Tree(form).OfType<Button>().Any(b => b.Visible && b.Enabled && b.Text == "Restore…"), "backups");
                Assert.Equal("0 come back, 1 change back, 0 newer", Named(form, "Backups")[3, 0].Value);
                asked = Confirm(form, dialog => { Tick(dialog); Press(dialog, "Restore").PerformClick(); });
                Press(form, "Restore…").PerformClick();
                await asked;
                await Until(() => fake.Stored["foreign"].Contains("Active=TRUE"), "restored");
            });
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task BlockingAnAddressDefaultsToThatProgram() => await Run(() => Window(Usual), async form =>
    {
        Press(form, "Connections").PerformClick();
        await Until(() => Press(form, "Block this IP…").Enabled, "chosen connection");
        var asked = Confirm(form, dialog =>
        {
            Assert.Equal("Only notepad.exe", ((ComboBox)Find(dialog, "Applies to")).Text);
            Assert.False(Press(dialog, "Block IP").Enabled);
            Press(dialog, "Cancel").PerformClick();
        });
        Press(form, "Block this IP…").PerformClick();
        await asked;
    });

    private static Action<BlockedConnection> Listen(Dashboard form, NewProgramMode mode, bool administrator, Func<string, string?> publisher)
    {
        Action<BlockedConnection>? send = null;
        void Set(string name, object value) => typeof(Dashboard).GetField(name, Hidden)!.SetValue(form, value);
        Set("administrator", (Func<bool>)(() => administrator));
        Set("publisherOf", publisher);
        Set("helperProcess", (Func<uint?>)(() => administrator ? null : 1u));
        Set("listen", (Func<Action<BlockedConnection>, bool, IDisposable>)((found, _) => { send = found; return new MemoryStream(); }));
        Set("blockedDelay", 0);
        typeof(Dashboard).GetMethod("SetMode", Hidden)!.Invoke(form, [mode]);
        return send!;
    }

    private static Form? Notice(Dashboard form) => (Form?)typeof(Dashboard).GetField("notice", Hidden)!.GetValue(form);
    private static BlockedConnection Try(string program) => new(DateTimeOffset.Now, program, "192.0.2.1", 443, "TCP");
    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "ping.exe"), Where = Path.Combine(Environment.SystemDirectory, "where.exe");

    [Fact]
    public async Task LearningModeAllowsSignedAndAsksAboutUnsignedPrograms() => await Run(() => Window(Usual), async form =>
    {
        string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
        try
        {
            var fake = new FakeFirewall();
            Use(form, fake, new(folder));
            typeof(Dashboard).GetField("sendAdmin", Hidden)!.SetValue(form, (Func<AdminRequest, Task<AdminResult>>)(r => Task.FromResult(new AdminWork(fake, new(folder), _ => "Example").Change(r))));
            var send = Listen(form, NewProgramMode.Learn, true, p => p == Ping ? "Example" : null);
            Press(form, "Rules").PerformClick();
            send(Try(Ping));
            await Until(() => fake.Stored.Count == 1, "automatic rule");
            Assert.True(FirewallRule.Parse("x", fake.Stored.Values.Single()).Learned);
            Assert.Null(Notice(form));
            send(Try(Where));
            await Until(() => Notice(form) != null, "notice");
            Assert.Contains(Tree(Notice(form)!), c => c.Text.Contains("not signed by a publisher"));
            if (Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE") is { } shots)
            {
                using var image = new Bitmap(Notice(form)!.Width, Notice(form)!.Height);
                Notice(form)!.DrawToBitmap(image, new(Point.Empty, image.Size));
                image.Save(Path.Combine(shots, "notice.png"));
            }
            Assert.Single(fake.Stored);
            Press(form, "New programs").PerformClick();
            Press(form, "Show rules made by learning mode (1)").PerformClick();
            Assert.Equal(1, Named(form, "Rules list").RowCount);

            // The buttons of the notice lead to the same question as everywhere else.
            var asked = Confirm(form, dialog => { Assert.Contains(Tree(dialog), c => c.Text.StartsWith("Block where.exe")); Press(dialog, "Cancel").PerformClick(); });
            Press(Notice(form)!, "Block…").PerformClick();
            await asked;
            Assert.Single(fake.Stored);
            // It is not shown twice.
            send(Try(Where));
            await Task.Delay(1500);
            Assert.Null(Notice(form));
        }
        finally { Directory.Delete(folder, true); }
    });

    [Fact]
    public async Task StandardAccessAlwaysNotifiesAndCoveredProgramsStayQuiet() => await Run(() => Window(Usual), async form =>
    {
        var fake = new FakeFirewall();
        Use(form, fake);
        var send = Listen(form, NewProgramMode.Learn, false, _ => "Example");
        // A block rule for it already exists, so nothing is said.
        send(Try(Notepad));
        send(Try(Ping));
        await Until(() => Notice(form) != null, "notice");
        Assert.Contains(Tree(Notice(form)!), c => c.Text.Contains("standard access"));
        Assert.Empty(fake.Stored);
        Press(form, "Rules").PerformClick();
        Press(form, "New programs").PerformClick();
        Assert.Contains(Tree(form), c => c.Visible && c.Text == "Blocked since the monitor started (1)");
        Press(Notice(form)!, "Not now").PerformClick();
        await Until(() => Notice(form) == null, "closed notice");
        Tree(form).OfType<RadioButton>().Single(r => r.AccessibleName == "Do not notify me").Checked = true;
        await Until(() => Tree(form).Any(c => c.Visible && c.Text.EndsWith("no notifications are shown.")), "mode off");
    });

    [Fact]
    public async Task LearningModeIsOffUntilChosen() => await Run(() => Window(Usual), form =>
    {
        Press(form, "Rules").PerformClick();
        Press(form, "New programs").PerformClick();
        Assert.Equal("Do not notify me", Tree(form).OfType<RadioButton>().Single(r => r.Checked && r.Visible).AccessibleName);
        Assert.Null(typeof(Dashboard).GetField("blockedSource", Hidden)!.GetValue(form));
        return Task.CompletedTask;
    });

    [Fact]
    public async Task ScanShowsWhereAFlagComesFromAndSendsNothingUnasked() => await Run(() => Window(Usual), async form =>
    {
        List<string> opened = [];
        void Set(string name, object value) => typeof(Dashboard).GetField(name, Hidden)!.SetValue(form, value);
        Set("openLink", (Action<string>)opened.Add);
        var scan = typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.LightScan")!;
        var flag = scan.GetNestedType("Flagged", Hidden)!;
        var result = scan.GetNestedType("Result", Hidden)!;
        object[] flags = [Activator.CreateInstance(flag, "tool.exe", 5, Notepad, "Unidentified - signature status NotSigned")!, Activator.CreateInstance(flag, "ethminer.exe", 6, null, "Suspicious - miner-like executable name")!];
        var list = Array.CreateInstance(flag, 2);
        flags.CopyTo(list, 0);
        var done = Activator.CreateInstance(result, DateTime.Now, 9, list)!;
        Set("scanPrograms", System.Linq.Expressions.Expression.Lambda(System.Linq.Expressions.Expression.Constant(typeof(Task).GetMethod("FromResult")!.MakeGenericMethod(result).Invoke(null, [done]))).Compile());
        Press(form, "Scan & update").PerformClick();
        Press(form, "Light scan").PerformClick();
        var grid = Named(form, "Scan results");
        DataGridViewRow? Line(string name) => grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => name.Equals(r.Cells[0].Value));
        await Until(() => Line("tool.exe") != null, "results");
        // The live checks already know the miner that runs.
        Assert.Equal("Suspicious", Line("xmrig.exe")!.Cells[1].Value);
        Assert.Equal(("Not signed", "Windows signature check"), ((string)Line("tool.exe")!.Cells[2].Value!, (string)Line("tool.exe")!.Cells[3].Value!));
        Assert.Equal("", Line("ethminer.exe")!.Cells[5].Value);
        Assert.Empty(opened);
        void Click(string row, int column) => typeof(DataGridView).GetMethod("OnCellClick", Hidden)!.Invoke(grid, [new DataGridViewCellEventArgs(column, Line(row)!.Index)]);
        Click("ethminer.exe", 4);
        Click("ethminer.exe", 5);
        Click("tool.exe", 5);
        await Until(() => opened.Count == 2, "links");
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Notepad))).ToLowerInvariant();
        Assert.Equal(["https://attack.mitre.org/techniques/T1496/", "https://www.virustotal.com/gui/file/" + hash], opened);
    });

    private static UpdateFeed Release(Release release) => new(release, release.Key);

    private static void Updates(Dashboard form, Release release, string folder, List<(string, bool)> installed, uint? helper = 1)
    {
        void Set(string name, object value) => typeof(Dashboard).GetField(name, Hidden)!.SetValue(form, value);
        Set("feed", Release(release));
        Set("updateKey", release.Key);
        Set("updateFolder", folder);
        Set("installedCopy", (Func<bool>)(() => true));
        Set("helperProcess", (Func<uint?>)(() => helper));
        Set("afterUpdate", (Action)(() => { }));
        Set("installUpdate", (Func<string, bool, Task<AdminResult>>)((from, quiet) => { installed.Add((from, quiet)); return Task.FromResult(new AdminResult(false, "Refused in a test.")); }));
        typeof(Dashboard).GetMethod("SyncSettings", Hidden)!.Invoke(form, null);
    }

    private static Task Call(Dashboard form, string name, params object?[] values) => (Task)typeof(Dashboard).GetMethod(name, Hidden)!.Invoke(form, values)!;
    private static string Status(Dashboard form) => Tree(form).Single(c => c.AccessibleName == "Update status").Text;

    [Fact]
    public async Task UpdateIsDownloadedVerifiedAndWaitsForTheUser() => await Run(() => Window(Usual), async form =>
    {
        string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
        try
        {
            using var release = new Release("1.0.7");
            List<(string, bool)> installed = [];
            Updates(form, release, folder, installed);
            Press(form, "Settings").PerformClick();
            Press(form, "Check now").PerformClick();
            await Until(() => Status(form).Contains("1.0.7 is ready to install"), "download");
            Assert.True(Press(form, "Update ready").Visible);
            Assert.Equal(release.Package, File.ReadAllBytes(Path.Combine(folder, UpdateManifest.Package)));
            // A tick installs nothing, because the user is asked first.
            typeof(Dashboard).GetField("idle", Hidden)!.SetValue(form, (Func<TimeSpan>)(() => TimeSpan.FromHours(1)));
            await Call(form, "UpdateTick");
            Assert.Empty(installed);
            if (Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE") is { } shots)
            {
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new(Point.Empty, image.Size));
                image.Save(Path.Combine(shots, "update-ready.png"));
            }
            Press(form, "Restart and update").PerformClick();
            await Until(() => Status(form).Contains("The update was not installed"), "answer");
            Assert.Equal((folder, true), Assert.Single(installed));
        }
        finally { Directory.Delete(folder, true); }
    });

    [Theory]
    [InlineData("altered")]
    [InlineData("short")]
    [InlineData("unsigned")]
    [InlineData("foreign")]
    [InlineData("offline")]
    [InlineData("older")]
    [InlineData("none")]
    public async Task BadUpdatesAreNotOffered(string fault) => await Run(() => Window(Usual), async form =>
    {
        string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
        try
        {
            using var release = new Release(fault == "older" ? "0.9.0" : "1.0.7") { Fault = fault };
            Updates(form, release, folder, []);
            Press(form, "Settings").PerformClick();
            await Call(form, "CheckUpdate", true);
            Assert.Contains(fault switch { "offline" => "could not be reached", "older" => "Version 1.0.0", "none" => "No version is published", _ => "was not installed" }, Status(form));
            Assert.False(File.Exists(Path.Combine(folder, UpdateManifest.Package)));
            Assert.DoesNotContain(Tree(form).OfType<Button>(), b => b.Visible && b.Text is "Restart and update" or "Update ready" && b.Visible);
        }
        finally { Directory.Delete(folder, true); }
    });

    [Fact]
    public async Task UpdateModesDecideWhatHappensAlone() => await Run(() => Window(Usual), async form =>
    {
        string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
        try
        {
            using var release = new Release("1.0.7");
            List<(string, bool)> installed = [];
            Updates(form, release, folder, installed);
            Press(form, "Settings").PerformClick();
            RadioButton Mode(string name) => Tree(form).OfType<RadioButton>().Single(r => r.AccessibleName == name);
            var away = TimeSpan.FromHours(1);
            typeof(Dashboard).GetField("idle", Hidden)!.SetValue(form, (Func<TimeSpan>)(() => away));
            Assert.True(Mode("Download, then ask").Checked);
            Mode("Off").Checked = true;
            await Call(form, "UpdateTick");
            Assert.Equal(0, release.Asked);
            Mode("Only tell me").Checked = true;
            await Call(form, "UpdateTick");
            Assert.Contains("1.0.7 is available", Status(form));
            Assert.False(File.Exists(Path.Combine(folder, UpdateManifest.Package)));
            Press(form, "Later").PerformClick();
            int before = release.Asked;
            // Checked today, so the next automatic check is tomorrow.
            await Call(form, "UpdateTick");
            Assert.Equal(before, release.Asked);
            Mode("Fully automatic").Checked = true;
            await Call(form, "CheckUpdate", false);
            away = TimeSpan.FromMinutes(1);
            await Call(form, "UpdateTick");
            Assert.Empty(installed);
            away = TimeSpan.FromHours(1);
            if (!Busy()) { await Call(form, "UpdateTick"); Assert.Single(installed); }
            static bool Busy() => (bool)typeof(Dashboard).Assembly.GetType("GPUProcessMonitor.App.NewProgramNotice")!.GetProperty("ScreenBusy", Hidden)!.GetValue(null)!;
        }
        finally { Directory.Delete(folder, true); }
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
                                Tree(dialog).OfType<CheckBox>().Single(c => c.Text.StartsWith("I understand")).Checked = true;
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

    private static Control Map(Control form) => Tree(form).Single(c => c.GetType().Name == "TrafficMap");
    private static async Task<Control> OpenMap(Control form)
    {
        Press(form, "▸ World map").PerformClick();
        var canvas = Tree(form).Single(c => c.GetType().Name == "MapCanvas");
        await Until(() => canvas.GetType().GetField("World", Hidden)!.GetValue(canvas) != null, "map data");
        return Map(form);
    }
    private static object Canvas(Control map) => map.GetType().GetField("canvas", Hidden)!.GetValue(map)!;
    private static void ClickMap(Control map, Point at)
    {
        foreach (string action in new[] { "OnMouseDown", "OnMouseUp" })
            typeof(Control).GetMethod(action, Hidden)!.Invoke(Canvas(map), [new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0)]);
    }
    private static string Shown(Control map) => Tree(map).OfType<Label>().First(l => l.Text.StartsWith("Showing ")).Text;

    [Fact]
    public async Task MapFoldsOutBelowEveryScreenAndFollowsItsProcess() => await Run(() => Window(Usual), async form =>
    {
        Select(Grid(form), "editor.exe");
        var map = await OpenMap(form);
        var list = Named(form, "Connections on the map");
        await Until(() => list.RowCount == 1, "followed process");
        Assert.Equal("Showing editor.exe (PID 500)", Shown(map));
        Assert.StartsWith("editor.exe, PID 500, 8.8.8.8, port 443, United States", list[0, 0].Value?.ToString());
        Select(Grid(form), "xmrig.exe");
        Assert.Equal("Showing xmrig.exe (PID 700)", Shown(map));
        Assert.Contains("PID 700", list[0, 0].Value?.ToString());
        Press(map, "Show all processes").PerformClick();
        Assert.Equal(2, list.RowCount);
        Press(map, "Follow this screen").PerformClick();
        Assert.Equal(1, list.RowCount);
        foreach (string name in Screens)
        {
            Press(form, name).PerformClick();
            Assert.True(map.Visible && map.Top >= Screen(form).Parent!.Bottom, name);
            // Screens that are not about one process show all of them.
            Assert.Equal(name == "Monitor" ? "Showing xmrig.exe (PID 700)" : "Showing all processes", Shown(map));
        }
        Press(form, "Monitor").PerformClick();
        Select(Grid(form), "editor.exe");
        DoubleClick(Grid(form), 0);
        Assert.Equal("Showing editor.exe (PID 500)", Shown(map));
        Press(form, "Its connections").PerformClick();
        Assert.Equal("Connections", Screen(form).AccessibleName);
        Assert.Equal("Showing editor.exe (PID 500)", Shown(map));
        Press(form, "Show all processes").PerformClick();
        Assert.Equal("Showing all processes", Shown(map));
        Press(map, "▾ World map").PerformClick();
        Assert.False(map.Visible);
        // Opening it from a process shows that process.
        Press(form, "Monitor").PerformClick();
        Select(Grid(form), "xmrig.exe");
        Press(form, "Show on map").PerformClick();
        Assert.True(map.Visible);
        Assert.Equal("Showing xmrig.exe (PID 700)", Shown(map));
        Assert.Empty(form.OwnedForms);
    });

    [Fact]
    public async Task MapCountryOrLineListsItsConnectionsWithActions() => await Run(() => Window(() =>
    {
        var usual = Usual();
        var other = usual.Network[1] with { Peers = [new("TCP", "1.1.1.1", 443, "one.one", 1, 1, 100, 50), new("TCP", "1.1.1.1", 80, "one.one", 1, 1, 100, 50)] };
        return usual with { Network = [usual.Network[0], other] };
    }), async form =>
    {
        Record(form, Seen(500, 42, "editor.exe", 3, "Restricted destination", "Remote=8.8.8.8; Port=443", "Check this"));
        Press(form, "Compare").PerformClick();
        var map = await OpenMap(form);
        var canvas = Canvas(map);
        var list = Named(form, "Connections on the map");
        await Until(() => list.RowCount == 2, "all connections");
        Assert.Contains("alert to review", list[0, 0].Value?.ToString());
        Assert.Contains("1.1.1.1, ports 80 443, Australia", list[0, 1].Value?.ToString());
        using (var picture = new Bitmap(((Control)canvas).Width, ((Control)canvas).Height))
            ((Control)canvas).DrawToBitmap(picture, new(Point.Empty, picture.Size));
        // A point in the middle of the line to Australia, away from its pin.
        var lines = ((System.Collections.IEnumerable)canvas.GetType().GetField("lines", Hidden)!.GetValue(canvas)!).Cast<System.Runtime.CompilerServices.ITuple>();
        var line = lines.First(l => l[1]!.ToString()!.Contains("Australia"));
        ClickMap(map, Point.Round(((PointF[])line[0]!)[8]));
        Assert.Contains(Tree(map).OfType<Label>(), l => l.Visible && l.Text == "Australia");
        Assert.Equal(1, list.RowCount);
        Assert.Contains("1.1.1.1", list[0, 0].Value?.ToString());
        Press(map, "All countries").PerformClick();
        Assert.Equal(2, list.RowCount);
        list.CurrentCell = list[0, 1];
        await Task.Delay(1300);
        Assert.Equal(1, list.CurrentCell!.RowIndex);
        Assert.Contains(Tree(map), c => c.Text == "Possible DNS name: one.one");
        Assert.True(Press(map, "Block this IP…").Enabled);
        foreach (string name in new[] { "Trace route", "Ping", "Copy IP", "Alert on this IP" }) Assert.True(Press(map, name).Enabled);
        Press(map, "Activity").PerformClick();
        Assert.Equal("Activity & evidence", Screen(form).AccessibleName);
        Assert.Equal("Showing xmrig.exe (PID 700)", Shown(map));
        var search = Tree(map).Single(c => c.AccessibleName == "Search the map");
        search.Text = "nothing like this";
        Assert.Equal(0, list.RowCount);
        Assert.Contains(Tree(map), c => c.Visible && c.Text == "No matching connections.");
    });

    [Fact]
    public async Task MapReplaysHistoryAndGoesBackToLive()
    {
        var folder = Directory.CreateTempSubdirectory("gpu-monitor-map-");
        using (var archive = new MapArchive(folder.FullName))
        {
            var usual = Usual() with { NetworkSeconds = 1 };
            archive.Record(usual with { Timestamp = DateTimeOffset.UtcNow.AddMinutes(-6) });
            archive.Record(usual with { Timestamp = DateTimeOffset.UtcNow.AddMinutes(-5) });
            await Run(() => Window(Usual), async form =>
            {
                typeof(Dashboard).GetField("archive", Hidden)!.SetValue(form, archive);
                Press(form, "Compare").PerformClick();
                var map = await OpenMap(form);
                Press(map, "History").PerformClick();
                var period = (ComboBox)Tree(map).Single(c => c.AccessibleName == "Map period");
                var past = Named(form, "Map history");
                Assert.Contains(Tree(map), c => c.Visible && c.Text.StartsWith("Choose a period"));
                period.SelectedIndex = 1;
                await Until(() => past.RowCount == 2, "history");
                Assert.Equal("editor.exe (PID 500)\n8.8.8.8 · dns.google", past[0, 0].Value);
                Assert.EndsWith("B", past[1, 0].Value?.ToString());
                var group = (ComboBox)Tree(map).Single(c => c.AccessibleName == "Group history");
                group.SelectedIndex = 2;
                Assert.Equal("United States of America\nxmrig.exe (PID 700)", past[0, 1].Value);
                ((ComboBox)Tree(map).Single(c => c.AccessibleName == "Replay speed")).SelectedIndex = 3;
                Press(map, "Replay").PerformClick();
                Assert.NotNull(Press(map, "Pause"));
                await Until(() => Tree(map).Any(c => c.Visible && c.Text == "Replay"), "end of replay");
                Press(map, "Totals").PerformClick();
                Press(map, "Connections").PerformClick();
                Assert.Contains(Tree(map), c => c.Visible && c.Text.StartsWith("The map shows recorded history"));
                Press(map, "Back to live").PerformClick();
                await Until(() => Named(form, "Connections on the map").RowCount == 2, "live again");
                Assert.DoesNotContain(Tree(map), c => c.Visible && c.Text == "Back to live");
            });
        }
        folder.Delete(true);
    }

    [Fact]
    public async Task MapTracesRotatesAndFillsTheScreen()
    {
        var local = Row(500, 42, "editor.exe", Notepad, 30, 2048);
        local = local with { Peers = [local.Peers[0] with { Ip = "127.0.0.1" }] };
        await Run(() => Window(() => Frame(local)), async form =>
        {
            var map = await OpenMap(form);
            var canvas = Canvas(map);
            bool Globe() => (bool)canvas.GetType().GetProperty("Globe")!.GetValue(canvas)!;
            await Until(() => Press(map, "Trace route").Enabled, "connection");
            Press(map, "Trace route").PerformClick();
            var steps = Named(form, "Route steps");
            await Until(() => steps.RowCount == 2 && steps[1, 0].Value?.ToString() == "Route to 127.0.0.1 · reached", "route");
            Assert.Equal("127.0.0.1", steps[1, 1].Value);
            Assert.False(Globe());
            Press(map, "Hide traces").PerformClick();
            Press(map, "Show traces").PerformClick();
            Press(map, "Clear route").PerformClick();
            Assert.Equal(0, steps.RowCount);
            var auto = Tree(map).OfType<CheckBox>().Single(c => c.AccessibleName == "Auto trace all active connections");
            auto.Checked = true;
            await Until(() => steps.RowCount == 2 && steps[1, 0].Value?.ToString() == "editor.exe to 127.0.0.1 · reached", "automatic route");
            Assert.Equal("Showing editor.exe (PID 500)", Shown(map));
            auto.Checked = false;
            Assert.Equal(0, steps.RowCount);

            Press(map, "3D globe").PerformClick();
            Assert.True(Globe());
            float Middle() => ((PointF)canvas.GetType().GetField("center", Hidden)!.GetValue(canvas)!).X;
            float before = Middle();
            Press(map, "Turn right").PerformClick();
            Assert.Equal(before + 30, Middle(), 3);
            Press(map, "Auto rotate").PerformClick();
            before = Middle();
            await Until(() => Math.Abs(Middle() - before) > .5f, "rotation");
            Press(map, "Full screen").PerformClick();
            var full = Assert.Single(form.OwnedForms);
            Assert.Contains(Tree(full), c => ReferenceEquals(c, canvas));
            Press(full, "Hide details").PerformClick();
            Assert.False(Tree(full).Single(c => c.AccessibleName == "Map details").Visible);
            Press(full, "Show details").PerformClick();
            Press(full, "Exit full").PerformClick();
            Assert.Empty(form.OwnedForms);
            Press(map, "Stop rotation").PerformClick();
            Press(map, "Flat map").PerformClick();
            Assert.False(Globe());
            // Actions that open a screen or page leave full screen first.
            Press(map, "Full screen").PerformClick();
            full = Assert.Single(form.OwnedForms);
            Press(full, "Connections").PerformClick();
            Press(full, "Ping").PerformClick();
            Assert.Empty(form.OwnedForms);
            Assert.Contains(Tree(form), c => c.Visible && c.AccessibleName == "Ping");
            Press(form, "Connections").PerformClick();
            await Until(() => Press(form, "Trace on 3D globe").Enabled, "chosen connection");
            Press(form, "Trace on 3D globe").PerformClick();
            Assert.True(Globe());
            await Until(() => steps.RowCount == 2, "route from the Connections screen");
        });
    }

    [Fact]
    public async Task MapThemesAndSizesAreReadable() => await Run(() => Window(Usual), async form =>
    {
        string? folder = Environment.GetEnvironmentVariable("GPU_MODERN_CAPTURE");
        var palette = (ComboBox)typeof(Dashboard).GetField("palette", Hidden)!.GetValue(form)!;
        var map = await OpenMap(form);
        var canvas = (Control)Canvas(map);
        var body = Tree(form).Single(c => c.GetType().Name == "Stage").Controls[0];
        try
        {
            for (int style = 0; style < 4; style++)
            {
                palette.SelectedIndex = style;
                foreach (var size in new[] { form.MinimumSize, new Size(1340, 930), new Size(1900, 1040) })
                {
                    form.Size = size;
                    foreach (string look in new[] { "Connections", "History", "Routes", "Globe" })
                    {
                        if (look == "Globe") Press(map, "3D globe").PerformClick();
                        else Press(map, look).PerformClick();
                        if (look == "History") ((ComboBox)Tree(map).Single(c => c.AccessibleName == "Map period")).SelectedIndex = 1;
                        await Task.Delay(50);
                        string at = $"{style} {size} {look}";
                        foreach (var button in Tree(map).OfType<Button>().Where(b => b.Visible))
                        {
                            Assert.True(button.Width >= button.GetPreferredSize(Size.Empty).Width - 14, $"{at}: {button.Text} is cut off");
                            Assert.True(button.Left >= 0 && button.Right <= button.Parent!.ClientSize.Width + 1 && button.Bottom <= button.Parent.ClientSize.Height + 1, $"{at}: {button.Text} is outside");
                        }
                        Assert.True(canvas.Width >= 380 && canvas.Height >= 220, $"{at}: map is {canvas.Size}");
                        // The whole map is on screen and the screen above keeps its lowest working height.
                        Assert.Equal(body.Height, map.Bottom);
                        Assert.True(body.Bottom <= body.Parent!.ClientSize.Height, $"{at}: map ends at {body.Bottom} of {body.Parent.ClientSize.Height}");
                        Assert.False(((ScrollableControl)body.Parent).HorizontalScroll.Visible, at);
                        Assert.True(map.Height <= form.ClientSize.Height && Screen(form).Height >= 528, at);
                        if (folder != null)
                        {
                            await Task.Delay(300);
                            using var shot = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                            form.Controls[0].DrawToBitmap(shot, form.Controls[0].Bounds);
                            shot.Save(Path.Combine(folder, $"m{style}-{look}-{size.Width}.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        if (look == "History") Press(map, "Back to live").PerformClick();
                        if (look == "Globe") Press(map, "Flat map").PerformClick();
                    }
                }
            }
        }
        finally { palette.SelectedIndex = 0; }
    });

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
        Record(form, [.. Enumerable.Range(0, 40).Select(i => Seen(700, 44, "xmrig.exe", 60 + i, i % 3 == 0 ? "Restricted destination" : "Connect " + i % 7,
            $"Protocol=TCP; Remote=192.0.2.{i % 3}; Port=443", i % 3 == 0 ? "Observed endpoint matches restricted-IP policy. This is not proof of malicious transfer." : null, Notepad))]);
        typeof(Dashboard).GetMethod("OpenBehavior", Hidden)!.Invoke(form, [new ProcessKey(700, 44)]);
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
                    foreach (string screen in new[] { "Monitor", "Activity & evidence", "Connections", "Compare", "Scan & update", "Rules", "Settings" })
                    {
                        Press(form, screen).PerformClick();
                        await Task.Delay(60);
                        foreach (var button in Tree(form).OfType<Button>().Where(b => b.Visible))
                        {
                            Assert.True(button.Width >= button.GetPreferredSize(Size.Empty).Width - 14, $"{screen} {size}: {button.Text} is cut off");
                            // Wrapped buttons can scroll, but nothing may start outside its container.
                            Assert.True(button.Left >= 0 && button.Right <= button.Parent!.ClientSize.Width + 1, $"{screen} {size}: {button.Text} is outside");
                        }
                        if (screen is "Activity & evidence" or "Connections")
                        {
                            var list = Named(form, screen == "Connections" ? "Connections list" : "Events");
                            Assert.True(list.Height >= 150, $"{screen} {size}: list is {list.Height} high");
                            Assert.Equal(Tone("Panel"), list.Rows[^1].Cells[0].InheritedStyle.BackColor);
                        }
                        if (screen == "Rules")
                        {
                            await Until(() => Named(form, "Rules list").RowCount == 66, "rules");
                            foreach (string tab in new[] { "New programs", "Usage limits", "Monitoring & response", "Rules" })
                            {
                                Tree(form).OfType<Button>().Single(b => b.AccessibleName == tab + " tab").PerformClick();
                                if (tab == "Rules") Press(form, "New rule").PerformClick();
                                foreach (var button in Tree(form).OfType<Button>().Where(b => b.Visible))
                                    Assert.True(button.Width >= button.GetPreferredSize(Size.Empty).Width - 14 && button.Right <= button.Parent!.ClientSize.Width + 1 &&
                                        (button.Bottom <= button.Parent.ClientSize.Height + 1 || button.Parent is ScrollableControl { AutoScroll: true }), $"{tab} {size}: {button.Text} is cut off");
                                if (folder == null) continue;
                                using var part = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                                form.Controls[0].DrawToBitmap(part, form.Controls[0].Bounds);
                                part.Save(Path.Combine(folder, $"{style}-Rules-{tab}-{size.Width}.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }
                            Assert.True(Named(form, "Rules list").Height >= 100, $"{size}: rules under the form are {Named(form, "Rules list").Height} high");
                            Press(form, "Cancel").PerformClick();
                            Assert.True(Named(form, "Rules list").Height >= 220, $"{size}: rules are {Named(form, "Rules list").Height} high");
                            Assert.Equal(Tone("Panel"), Named(form, "Rules list").Rows[^1].Cells[0].InheritedStyle.BackColor);
                        }
                        if (screen == "Compare") Assert.All(Tree(form).OfType<DataGridView>().Where(g => g.Visible), g => Assert.True(g.Height >= 90, $"{size}: compare table is {g.Height} high"));
                        if (screen == "Monitor")
                        {
                            var grid = Grid(form);
                            Assert.True(grid.Height >= 170, $"{size}: list is {grid.Height} high");
                            Assert.True(grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) == grid.DisplayRectangle.Width, $"{themes[style]} {size}: grid {grid.Width}, shown {grid.DisplayRectangle}, columns " + string.Join(",", grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Select(c => $"{c.Width}/{c.MinimumWidth}")));
                            if (size.Width >= 1340) Assert.True(grid.Columns[0].Width >= 230, $"{style} {size}: names get {grid.Columns[0].Width}, shares " + string.Join(",", grid.Columns.Cast<DataGridViewColumn>().Select(c => c.FillWeight)));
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
