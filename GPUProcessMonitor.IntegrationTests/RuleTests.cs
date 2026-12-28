using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using Microsoft.Win32;

namespace GPUProcessMonitor.IntegrationTests;

public sealed class RuleTests
{
    private static string Stored()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules")!;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', key.GetValueNames().Order(StringComparer.Ordinal).Select(n => n + "=" + key.GetValue(n))))));
    }

    [Fact]
    public async Task FirewallRulesMatchWindowsAndStayUnchanged()
    {
        // Other programs can change a rule in between, so a difference is checked once more.
        for (int attempt = 0; ; attempt++)
        {
            string before = Stored();
            var state = FirewallReader.Read();
            using var windows = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-CimInstance -Namespace root/StandardCimv2 -ClassName MSFT_NetFirewallRule).InstanceID\"")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            string[] ids = (await windows.StandardOutput.ReadToEndAsync()).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            await windows.WaitForExitAsync();
            var local = state.Rules.Where(r => r.Source == RuleSource.Local).ToArray();
            if ((before != Stored() || local.Length != ids.Length) && attempt == 0) continue;
            Assert.Equal(before, Stored());
            Assert.Equal(ids.Order(StringComparer.OrdinalIgnoreCase), local.Select(r => r.Id).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            Assert.All(local, r => Assert.True(r.Readable, r.Id));
            Assert.DoesNotContain(local, r => r.Name.StartsWith("@{"));
            return;
        }
    }

    [Fact]
    public void AlertRulesAreSavedAndAnUnreadableFileIsKept()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gpu-rules-test-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "alert-rules.json");
        try
        {
            var first = new AlertRuleFile(file);
            var rule = first.Add(AlertRule.Create(AlertKind.Address, "192.0.2.5", null, out _)!);
            first.Replace(rule with { On = false });
            Assert.Equal(first.Rules, new AlertRuleFile(file).Rules);
            // Adding the same rule turns it on and does not make a second one.
            Assert.True(first.Add(AlertRule.Create(AlertKind.Address, "192.0.2.5", null, out _)!).On);
            Assert.Equal(rule.Id, Assert.Single(first.Rules).Id);
            first.Import(AlertRule.From(new(RestrictedIps: "192.0.2.5 192.0.2.6")));
            Assert.Equal(2, new AlertRuleFile(file).Rules.Length);
            first.Remove(rule.Id);
            Assert.Equal("192.0.2.6", Assert.Single(new AlertRuleFile(file).Rules).Target);
            File.WriteAllText(file, "{ not json");
            var broken = new AlertRuleFile(file);
            Assert.Empty(broken.Rules);
            Assert.NotNull(broken.Problem);
            Assert.Equal("{ not json", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "*.unreadable-*"))));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static readonly long Old = DateTime.UtcNow.AddHours(-1).ToFileTimeUtc();
    private static Snapshot Frame(string ip, params ProcessInfo[] running) => new(DateTimeOffset.UtcNow, [], [])
    {
        Ram = new(1, 1, [.. running.Select(p => new RamProcess(p.Key, p.Name, 1, p.Path))]),
        Network = [.. running.Take(1).Select(p => new GpuProcess(p, null, null, []) { Peers = [new("TCP", ip, 443, null, 0, 0, 0, 0), new("TCP", ip, 444, null, 0, 0, 0, 0)] })]
    };
    private static AlertRule Rule(AlertKind kind, string target, string? program = null) => AlertRule.Create(kind, target, program, out _)!;

    [Fact]
    public void AlertRulesFireOncePerProgramAndOnlyWhenOn()
    {
        var app = new ProcessInfo(new(4321, Old), "fixture.exe", @"C:\Fixture\fixture.exe");
        using var monitor = new BehaviorMonitor(new(), persistent: false);
        var net = Rule(AlertKind.Connects, app.Path!);
        var address = Rule(AlertKind.Address, "192.0.2.0/24", app.Path);
        monitor.Use([net, address, Rule(AlertKind.Address, "192.0.2.5", @"C:\Other\fixture.exe"), Rule(AlertKind.Connects, app.Path!) with { On = false }]);
        for (int i = 0; i < 3; i++) monitor.ObserveSnapshot(Frame("192.0.2.5", app));
        var alerts = monitor.SnapshotEvents().Where(e => e.Alert).ToArray();
        Assert.Equal(new[] { net.Reason, address.Reason }.Order(), alerts.Select(e => e.Reason!).Order());
        Assert.Equal("High", alerts.Single(e => e.Reason == address.Reason).Severity);
        Assert.Equal("Review", alerts.Single(e => e.Reason == net.Reason).Severity);
        Assert.All(alerts, e => Assert.Equal((app.Key, app.Path), (e.Key, e.Path)));
        // Another address in the range is news, another connection of the same program is not.
        monitor.ObserveSnapshot(Frame("192.0.2.6", app));
        Assert.Equal(3, monitor.AlertCount);
        // Turned off, or not monitored: nothing.
        monitor.Use([]);
        monitor.ObserveSnapshot(Frame("192.0.2.7", app));
        monitor.Use([address]);
        monitor.Configure(new(OperationCategory.File));
        monitor.ObserveSnapshot(Frame("192.0.2.8", app));
        Assert.Equal(3, monitor.AlertCount);
    }

    [Fact]
    public void AStartIsReportedOnceAndNotForProgramsThatAlreadyRun()
    {
        var before = new ProcessInfo(new(10, Old), "fixture.exe", @"C:\Fixture\fixture.exe");
        using var monitor = new BehaviorMonitor(new(), persistent: false);
        monitor.Use([Rule(AlertKind.Starts, "fixture.exe")]);
        monitor.ObserveSnapshot(Frame("127.0.0.1", before));
        monitor.ObserveSnapshot(Frame("127.0.0.1", before));
        Assert.Equal(0, monitor.AlertCount);
        ProcessInfo Now(int pid, string name) => new(new(pid, DateTime.UtcNow.AddSeconds(1).ToFileTimeUtc()), name, null);
        var next = new[] { before, Now(11, "fixture.exe"), Now(12, "other.exe") };
        for (int i = 0; i < 3; i++) monitor.ObserveSnapshot(Frame("127.0.0.1", next));
        var alert = Assert.Single(monitor.SnapshotEvents(), e => e.Alert);
        Assert.Equal((11, "Program started"), (alert.Pid, alert.Operation));
    }

    [Fact]
    public void ABusyRuleCannotFloodTheAlerts()
    {
        var app = new ProcessInfo(new(4321, Old), "fixture.exe", null);
        using var monitor = new BehaviorMonitor(new(), persistent: false);
        monitor.Use([Rule(AlertKind.Address, "192.0.2.0/24")]);
        for (int i = 1; i < 200; i++) monitor.ObserveSnapshot(Frame("192.0.2." + i, app));
        Assert.Equal(20, monitor.AlertCount);
        Assert.True(monitor.Dropped > 0);
    }

    [Fact]
    public void NotifiesOncePerRuleAndProgramUntilReviewed()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gpu-rules-test-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "alert-review.json");
        try
        {
            var start = DateTimeOffset.UtcNow;
            OperationEvent E(int second, string program, string reason) => new(Guid.NewGuid(), start.AddSeconds(second), 1, 1, program, OperationCategory.Network,
                "Test", "Connect", "", Severity: "Review", Reason: reason, Path: @"C:\Fixture\" + program);
            var reviews = new AlertReviews(file);
            Assert.Equal(3, reviews.Announce([E(0, "a.exe", "x"), E(1, "a.exe", "x"), E(1, "a.exe", "y"), E(1, "b.exe", "x")]).Length);
            Assert.Empty(reviews.Announce([E(2, "a.exe", "x")]));
            // Also after a restart.
            reviews = new(file);
            Assert.Empty(reviews.Announce([E(3, "a.exe", "x")]));
            reviews.Review(E(3, "a.exe", "x"), start.AddSeconds(3));
            Assert.Empty(reviews.Announce([E(3, "a.exe", "x"), E(4, "b.exe", "x")]));
            Assert.Single(reviews.Announce([E(5, "a.exe", "x"), E(6, "a.exe", "x")]));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
