using System.Net;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Core.Tests;

public sealed class RuleTests
{
    private const string Full = @"v2.33|Action=Block|Active=TRUE|Dir=Out|Protocol=6|Profile=Private|Profile=Public|RPort=443|RPort2_10=8000-8010|RA4=192.0.2.1|RA42=IntErnet|RA6=2001:db8::1|App=C:\Fixture\a.exe|Name=Rule = A|Desc=Text|EmbedCtxt=Windows Firewall Control|TTK2_22=x|";

    [Fact]
    public void FirewallRuleKeepsEveryCondition()
    {
        var r = FirewallRule.Parse("{1}", Full);
        Assert.True(r is { Readable: true, On: true, Incoming: false, Action: "Block", Protocol: "TCP", Name: "Rule = A", Program: @"C:\Fixture\a.exe", Limited: true });
        Assert.Equal(["443", "8000-8010"], r.RemotePorts.ToArray());
        Assert.Equal(["192.0.2.1", "IntErnet", "2001:db8::1"], r.RemoteAddresses.ToArray());
        Assert.Equal(["Private", "Public"], r.Profiles.ToArray());
        Assert.Equal(["TTK2_22=x"], r.Other.ToArray());
        Assert.Equal(RuleOwner.FirewallControl, r.Owner);
        Assert.Equal(RuleOwner.Policy, FirewallRule.Parse("{1}", Full, RuleSource.Policy).Owner);
        Assert.Equal(RuleOwner.Monitor, FirewallRule.Parse("x", "v2|Dir=In|Action=Allow|Active=FALSE|EmbedCtxt=GPU Process Monitor|").Owner);
        Assert.False(FirewallRule.Parse("x", "v2|Dir=In|Action=Allow|Active=FALSE|").Limited);
        // Still listed, so the count stays right.
        Assert.True(FirewallRule.Parse("odd", "nonsense") is { Readable: false, Name: "odd" });
    }

    [Fact]
    public void OnlyRulesWithTheSameEffectAreDuplicates()
    {
        FirewallRule R(string id, string raw) => FirewallRule.Parse(id, raw);
        var marked = FirewallRule.MarkDuplicates([R("1", Full), R("2", Full.Replace("Name=Rule = A", "Name=Other").Replace("C:", "c:")),
            R("3", Full.Replace("443", "80")), R("4", Full.Replace("TRUE", "FALSE")), R("5", Full.Replace("Dir=Out", "Dir=In")), R("6", "odd"), R("7", "odd")]);
        Assert.Equal(["1", "2"], marked.Where(r => r.Duplicate).Select(r => r.Id));
    }

    [Theory]
    [InlineData(AlertKind.Address, "192.0.2.5", "192.0.2.5")]
    [InlineData(AlertKind.Address, "::ffff:192.0.2.5", "192.0.2.5")]
    [InlineData(AlertKind.Address, "192.0.2.0/24", "192.0.2.0/24")]
    [InlineData(AlertKind.Address, "5", null)]
    [InlineData(AlertKind.Address, "0.0.0.0/0", null)]
    [InlineData(AlertKind.Address, "example.com", null)]
    [InlineData(AlertKind.Connects, " \"C:\\Fixture\\a.exe\" ", @"C:\Fixture\a.exe")]
    [InlineData(AlertKind.Starts, "a.exe", "a.exe")]
    [InlineData(AlertKind.Starts, @"folder\a.exe", null)]
    [InlineData(AlertKind.Starts, "*.exe", null)]
    [InlineData(AlertKind.Resource, @"C:\Fixture\", @"C:\Fixture\")]
    [InlineData(AlertKind.Resource, @"HKEY_CURRENT_USER\Software\Fixture", @"HKEY_CURRENT_USER\Software\Fixture")]
    [InlineData(AlertKind.Resource, @"C:\", null)]
    [InlineData(AlertKind.Resource, "HKLM", null)]
    [InlineData(AlertKind.Resource, "notes.txt", null)]
    public void AlertRulesAreChecked(AlertKind kind, string typed, string? kept)
    {
        var rule = AlertRule.Create(kind, typed, null, out var problem);
        Assert.Equal(kept, rule?.Target);
        Assert.Equal(kept == null, problem != null);
    }

    private static AlertRule Rule(AlertKind kind, string target, string? program = null) => AlertRule.Create(kind, target, program, out _)!;

    [Fact]
    public void AlertRulesMatchOnlyWhatTheyName()
    {
        var one = Rule(AlertKind.Address, "192.0.2.0/24", @"C:\Fixture\a.exe");
        var any = Rule(AlertKind.Address, "2001:db8::1");
        var net = Rule(AlertKind.Connects, "a.exe");
        var watch = new AlertWatch([one, any, net, Rule(AlertKind.Address, "192.0.2.9") with { On = false }]);
        AlertRule[] Hit(string ip, string? name, string? path) => [.. watch.Connection(IPAddress.Parse(ip), name, path)];
        Assert.Equal([one, net], Hit("192.0.2.9", "a.exe", @"c:\fixture\A.EXE"));
        Assert.Equal([net], Hit("192.0.2.9", "a.exe", @"C:\Elsewhere\a.exe"));
        Assert.Equal([any], Hit("2001:db8::1", "b.exe", null));
        Assert.Equal([one, net], Hit("::ffff:192.0.2.9", "a.exe", null));
        Assert.Empty(Hit("127.0.0.1", "a.exe", null));
        Assert.Empty(Hit("198.51.100.1", "aa.exe", null));
        Assert.Contains("192.0.2.0/24", one.Reason);
        Assert.NotEqual(net.Reason, Rule(AlertKind.Starts, "a.exe").Reason);
    }

    [Fact]
    public void PathsMatchInEverySpelling()
    {
        const string sid = "S-1-5-21-1";
        var file = Rule(AlertKind.Resource, @"C:\Fixture\Private\");
        var key = Rule(AlertKind.Resource, @"HKCU\Software\Fixture");
        var watch = new AlertWatch([file, key], sid);
        AlertRule[] Hit(string path) => [.. watch.Resource(AlertRule.Normalize(path, sid))];
        Assert.Equal([file], Hit(@"c:\fixture\private\a.txt"));
        Assert.Equal([file], Hit(@"\??\C:\Fixture\Private"));
        Assert.Empty(Hit(@"C:\Fixture\Private2\a.txt"));
        Assert.Equal([key], Hit($@"\REGISTRY\USER\{sid}\Software\Fixture\Run"));
        Assert.Equal([key], Hit($@"HKU\{sid}\Software\Fixture"));
        Assert.Empty(Hit(@"HKU\S-1-5-18\Software\Fixture"));
    }

    [Fact]
    public void OldRestrictedListsBecomeRules()
    {
        var rules = AlertRule.From(new(RestrictedIps: "192.0.2.5, bad;2001:db8::1", RestrictedResources: "C:\\Fixture\\Private\r\nHKLM\\Software\\Fixture"));
        Assert.Equal(["192.0.2.5", "2001:db8::1", @"C:\Fixture\Private", @"HKLM\Software\Fixture"], rules.Select(r => r.Target));
        Assert.Empty(AlertRule.From(new()));
    }
}
