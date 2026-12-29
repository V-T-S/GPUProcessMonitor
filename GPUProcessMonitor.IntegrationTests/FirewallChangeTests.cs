using System.Security.Cryptography;
using System.Text.Json;
using GPUProcessMonitor.App;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

/// <summary>Firewall and task scheduler in memory, storing rules in the same text form as Windows.</summary>
internal sealed class FakeFirewall : IFirewall
{
    public Dictionary<string, string> Stored { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, NewRule> Tasks { get; } = [];
    public List<string> Log { get; } = [];
    public string? Fail { get; set; }

    private void Step(string name) { Log.Add(name); if (Fail == name) throw new IOException("Refused: " + name); }
    public Dictionary<string, string> Rules() => new(Stored, StringComparer.OrdinalIgnoreCase);
    public void Add(NewRule r)
    {
        Step("add");
        Stored[r.Id] = $"v2.33|Action={(r.Block ? "Block" : "Allow")}|Active=TRUE|Dir=Out|" + (r.Address != null ? $"RA4={r.Address}|" : "") + (r.Program != null ? $"App={r.Program}|" : "") +
            $"Name={r.Title}|Desc={r.Note}|EmbedCtxt=GPU Process Monitor|";
    }
    public void Edit(string id, RuleEdit e) { Step("edit"); if (e.Action != null) Stored[id] = Stored[id].Replace("Action=Allow", "Action=" + e.Action).Replace("Action=Block", "Action=" + e.Action); }
    public void Switch(string id, bool on) { Step("switch"); Stored[id] = Stored[id].Replace(on ? "Active=FALSE" : "Active=TRUE", on ? "Active=TRUE" : "Active=FALSE"); }
    public void Remove(params string[] ids) { Step("remove"); foreach (string id in ids) Stored.Remove(id); }
    public void Recreate(IReadOnlyDictionary<string, string> rules) { Step("recreate"); foreach (var (id, raw) in rules) Stored[id] = raw; }
    public void Schedule(NewRule r) { Step("schedule"); Tasks[r.Id] = r; }
    public void Unschedule(string id) { Step("unschedule"); Tasks.Remove(id); }
    public void Export(string file) { Step("export"); File.WriteAllText(file, JsonSerializer.Serialize(Stored)); }
}

public sealed class FirewallChangeTests : IDisposable
{
    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
    private const string Other = @"v2.33|Action=Allow|Active=TRUE|Dir=Out|App=C:\Fixture\a.exe|Name=Foreign|EmbedCtxt=Windows Firewall Control|";
    private readonly string folder = Path.Combine(Path.GetTempPath(), "gpm-" + Guid.NewGuid().ToString("N"));
    private readonly FakeFirewall fake = new();
    private readonly FirewallBackups backups;
    private readonly AdminWork work;

    public FirewallChangeTests() { backups = new(folder); work = new(fake, backups); fake.Stored["foreign"] = Other; }
    public void Dispose() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    [Fact]
    public void TimedBlockPlansItsEndFirstAndDeletingItRemovesThePlan()
    {
        var rule = NewRule.Create(true, Ping, null, TimeSpan.FromMinutes(10));
        Assert.True(work.Change(new(AdminAction.Add, [rule])).Done);
        Assert.Equal(["schedule", "add"], fake.Log);
        var read = FirewallRule.Parse(rule.Id, fake.Stored[rule.Id]);
        Assert.Equal((RuleOwner.Monitor, "Block"), (read.Owner, read.Action));
        Assert.InRange((read.Until!.Value - rule.Until!.Value).Duration().TotalSeconds, 0, 1);
        Assert.Empty(backups.List());
        Assert.True(work.Change(new(AdminAction.Delete, Id: rule.Id, Raw: read.Raw)).Done);
        Assert.Empty(fake.Tasks);
        Assert.Equal(["foreign"], fake.Stored.Keys);
    }

    [Fact]
    public void FailedAddLeavesNothingBehind()
    {
        fake.Fail = "add";
        Assert.False(work.Change(new(AdminAction.Add, [NewRule.Create(true, Ping, null, TimeSpan.FromHours(1))])).Done);
        Assert.Empty(fake.Tasks);
        Assert.Equal(Other, Assert.Single(fake.Stored).Value);
    }

    [Fact]
    public void ForeignChangeNeedsABackupAndTheRuleTheUserSaw()
    {
        Assert.False(work.Change(new(AdminAction.TurnOff, Id: "foreign", Raw: Other + "x")).Done);
        fake.Fail = "export";
        Assert.False(work.Change(new(AdminAction.Delete, Id: "foreign", Raw: Other)).Done);
        Assert.Equal(Other, fake.Stored["foreign"]);
        fake.Fail = null;
        Assert.True(work.Change(new(AdminAction.TurnOff, Id: "foreign", Raw: Other)).Done);
        Assert.Contains("Active=FALSE", fake.Stored["foreign"]);
        Assert.Equal(Other, Assert.Single(backups.List()).Rules["foreign"]);
    }

    [Fact]
    public void RuleThatCannotComeBackIsOnlyTurnedOff()
    {
        string rare = Other + "Mystery=1|";
        fake.Stored["rare"] = rare;
        Assert.False(work.Change(new(AdminAction.Delete, Id: "rare", Raw: rare)).Done);
        Assert.False(work.Change(new(AdminAction.Edit, Id: "rare", Raw: rare, Edit: new("Block"))).Done);
        Assert.Equal(rare, fake.Stored["rare"]);
        Assert.True(work.Change(new(AdminAction.TurnOff, Id: "rare", Raw: rare)).Done);
        // A restore only has to switch it, which works for every rule.
        string name = backups.List()[0].Name;
        Assert.Null(work.Change(new(AdminAction.Restore, Backup: name)).Problem);
        Assert.Equal(rare, fake.Stored["rare"]);
    }

    [Fact]
    public void RestoreBringsRulesBackWithTheEndOfTimedOnes()
    {
        var lasting = NewRule.Create(true, Ping, null, TimeSpan.FromHours(1));
        var over = NewRule.Create(true, Ping, "192.0.2.1", null) with { Until = DateTimeOffset.UtcNow.AddMinutes(-5) };
        work.Change(new(AdminAction.Add, [lasting]));
        fake.Add(over);
        Assert.True(work.Change(new(AdminAction.Backup)).Done);
        string name = backups.List()[0].Name;
        fake.Stored.Clear();
        fake.Tasks.Clear();
        fake.Stored["newer"] = Other;
        Assert.Equal((3, 1, 0), backups.List()[0].Against(fake.Rules()));
        // Rules made since the backup stay unless the user wants them removed.
        fake.Fail = "remove";
        Assert.True(work.Change(new(AdminAction.Restore, Backup: name)).Done);
        Assert.True(fake.Stored.ContainsKey("newer"));
        fake.Fail = null;
        fake.Stored.Remove(lasting.Id);
        fake.Stored["foreign"] = Other.Replace("TRUE", "FALSE");
        var result = work.Change(new(AdminAction.Restore, Backup: name, RemoveRules: true));
        Assert.True(result.Done, result.Problem);
        Assert.StartsWith("1 timed rule ", result.Problem);
        Assert.Equal(new[] { "foreign", lasting.Id }.Order(), fake.Stored.Keys.Order());
        Assert.Equal(lasting.Id, Assert.Single(fake.Tasks).Key);
        Assert.Contains(backups.List(), b => b.Reason == "Before: restore" && b.Rules.ContainsKey("newer"));
        Assert.False(work.Change(new(AdminAction.Restore, Backup: @"..\x")).Done);
    }

    [Fact]
    public void StoredRulesBecomeWindowsOptions()
    {
        var o = RuleCopy.Options("x", @"v2.33|Action=Allow|Active=FALSE|Dir=In|Protocol=6|Profile=Private|Profile=Public|LPort=80|LPort2_10=5000-5020|RPort=RPC-EPMap|LA6=fe80::/64|RA4=LocalSubnet|RA6=LocalSubnet|RA42=Ply2Renders|RA62=Ply2Renders|App=System|Svc=svc|Name=N|Desc=D|EmbedCtxt=G|Platform=2:6:2|Platform2=GTEQ|Edge=TRUE|Defer=User|")!;
        Assert.Equal(("False", "Inbound", "6.2+", "DeferToUser", "svc", "System"), ((string)o["Enabled"], (string)o["Direction"], (string)o["Platform"], (string)o["EdgeTraversalPolicy"], (string)o["Service"], (string)o["Program"]));
        Assert.Equal(["80", "5000-5020"], (string[])o["LocalPort"]);
        Assert.Equal(["RPCEPMap"], (string[])o["RemotePort"]);
        Assert.Equal(["PlayToDevice", "LocalSubnet"], (string[])o["RemoteAddress"]);
        Assert.Null(RuleCopy.Options("x", "v2.33|Action=Allow|Active=TRUE|Dir=In|Name=N|Mystery=1|"));
        Assert.True(RuleCopy.Same("v2.10|A=1|B=2|", "v2.33|B=2|A=1|"));
        Assert.True(RuleCopy.OnlySwitched("v2|Active=TRUE|A=1|", "v2|Active=FALSE|A=1|") && !RuleCopy.OnlySwitched("v2|Active=TRUE|A=1|", "v2|Active=TRUE|A=2|"));
        // Lets a script compare the options of the rules on this PC with what Windows reports.
        if (Environment.GetEnvironmentVariable("GPU_RULE_OPTIONS") is { } file)
            File.WriteAllText(file, JsonSerializer.Serialize(new WindowsFirewall().Rules().Select(r => new { Id = r.Key, Options = RuleCopy.Options(r.Key, r.Value) })));
    }

    [Fact]
    public void GuardRefusesHarmfulOrInvalidRules()
    {
        string? Block(string? program, string? address = null) => RuleGuard.Check(NewRule.Create(true, program, address, null));
        Assert.Null(Block(Ping));
        Assert.Null(Block(null, "192.0.2.1"));
        foreach (string critical in new[] { "svchost.exe", "lsass.exe", "services.exe" }) Assert.NotNull(Block(Path.Combine(Environment.SystemDirectory, critical)));
        foreach (string bad in new[] { "ping.exe", @"C:\missing\x.exe", Ping + "\"", @"\\server\x.exe", "%windir%\\system32\\ping.exe" }) Assert.NotNull(Block(bad));
        foreach (string bad in new[] { "127.0.0.1", "0.0.0.0/0", "10.0.0.0/4", "text" }) Assert.NotNull(Block(null, bad));
        Assert.NotNull(Block(null));
        Assert.NotNull(RuleGuard.Check(NewRule.Create(true, Ping, null, null) with { Id = "other" }));
        Assert.NotNull(RuleGuard.Check(NewRule.Create(true, Ping, null, TimeSpan.FromSeconds(-1))));
        // The file name of the program ends up in a command, so nothing in it can break out.
        Assert.DoesNotContain(NewRule.Create(true, @"C:\a & b"" 'c'.exe", null, null).Title, c => c is '"' or '&' or '\'' or '%');
        Assert.True(RuleGuard.OwnNetwork("192.168.1.1") && RuleGuard.OwnNetwork("fe80::1") && !RuleGuard.OwnNetwork("8.8.8.8"));
        var rule = FirewallRule.Parse("foreign", Other);
        Assert.NotNull(RuleGuard.Check(new RuleEdit(), rule));
        Assert.NotNull(RuleGuard.Check(new RuleEdit(Addresses: ["nonsense"]), rule));
        Assert.Null(RuleGuard.Check(new RuleEdit(Addresses: ["192.0.2.1", "LocalSubnet", "192.0.2.4-192.0.2.9"]), rule));
        Assert.NotNull(RuleGuard.Check(new RuleEdit("Block"), FirewallRule.Parse("s", "v2.33|Action=Allow|Active=TRUE|Dir=Out|Svc=dnscache|Name=S|")));
    }

    [Fact]
    public void ExchangeFileHoldsOnlyOwnRulesAndIsChecked()
    {
        var own = NewRule.Create(true, Ping, "192.0.2.7", null);
        fake.Add(own);
        fake.Add(NewRule.Create(true, Ping, null, TimeSpan.FromHours(1)));
        var alert = AlertRule.Create(AlertKind.Starts, "ping.exe", null, out _)!;
        string text = RuleExchange.Write([alert], fake.Stored.Select(r => FirewallRule.Parse(r.Key, r.Value)));
        Assert.DoesNotContain("Fixture", text);
        var read = RuleExchange.Read(text);
        Assert.Equal((Ping, "192.0.2.7", true), (Assert.Single(read.Rules).Program, read.Rules[0].Address, read.Rules[0].Block));
        Assert.NotEqual(own.Id, read.Rules[0].Id);
        Assert.Equal("ping.exe", Assert.Single(read.Alerts).Target);
        Assert.Equal((0, 1), (RuleExchange.Read(text, _ => false).Rules.Length, RuleExchange.Read(text, _ => false).Skipped));
        Assert.Throws<InvalidDataException>(() => RuleExchange.Read("{}"));
        Assert.Throws<InvalidDataException>(() => RuleExchange.Read("no json"));
    }

    [Fact]
    public async Task AdministratorSideRunsOnlyTheApprovedRequest()
    {
        async Task<(int Code, AdminResult Result, int Runs)> Ask(bool same)
        {
            string name = "gpm-test-" + Guid.NewGuid().ToString("N");
            using var pipe = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new AdminRequest(AdminAction.Backup));
            int runs = 0;
            var serve = Task.Run(() => AdminClient.Serve(name, same ? Convert.ToHexString(SHA256.HashData(data)) : new string('0', 64), _ => { runs++; return new(true); }));
            await pipe.WaitForConnectionAsync(new CancellationTokenSource(10000).Token);
            await pipe.WriteAsync(BitConverter.GetBytes(data.Length));
            await pipe.WriteAsync(data);
            var size = new byte[4];
            await pipe.ReadExactlyAsync(size);
            var answer = new byte[BitConverter.ToInt32(size)];
            await pipe.ReadExactlyAsync(answer);
            return (await serve, JsonSerializer.Deserialize<AdminResult>(answer)!, runs);
        }
        var good = await Ask(true);
        Assert.Equal((0, true, 1), (good.Code, good.Result.Done, good.Runs));
        var changed = await Ask(false);
        Assert.Equal((1, false, 0), (changed.Code, changed.Result.Done, changed.Runs));
    }

    [Fact]
    public void WindowsCommandScriptRunsAndRefusesUnknownWork()
    {
        // Reaches Windows PowerShell with the fixed script, but no operation that changes anything.
        var run = typeof(WindowsFirewall).GetMethod("Run", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => run.Invoke(null, [new { Op = "none", Id = "x" }, 60]));
        Assert.Contains("Unknown operation", Assert.IsType<IOException>(error.InnerException).Message);
    }

    [Fact]
    public void InstallCopiesOnlyProgramFilesAndReplacesCompletely()
    {
        string from = Path.Combine(folder, "from"), to = Path.Combine(folder, "to");
        void Put(string name, string text) { string file = Path.Combine(from, name); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
        Assert.Throws<InvalidOperationException>(() => Installation.CopyProgram(from, to));
        Put("GPUProcessMonitor.App.exe", "one"); Put("coreclr.dll", "x"); Put("planted.dll", "bad"); Put("pocket.mode", ""); Put(@"Data\settings.json", "mine"); Put(@"licenses\a.txt", "l");
        Put("GPUProcessMonitor.App.deps.json", """{"targets":{"t":{"lib/1":{"runtime":{"lib/net10.0/Known.dll":{}},"native":{"coreclr.dll":{}}}}}}""");
        Put("Known.dll", "k");
        Assert.Equal(5, Installation.CopyProgram(from, to));
        Assert.False(File.Exists(Path.Combine(to, "planted.dll")) || File.Exists(Path.Combine(to, "pocket.mode")) || Directory.Exists(Path.Combine(to, "Data")));
        File.WriteAllText(Path.Combine(to, "left.txt"), "old");
        Put("GPUProcessMonitor.App.exe", "two");
        Installation.CopyProgram(from, to);
        Assert.Equal("two", File.ReadAllText(Path.Combine(to, "GPUProcessMonitor.App.exe")));
        Assert.False(File.Exists(Path.Combine(to, "left.txt")) || Directory.Exists(to + ".old") || Directory.Exists(to + ".new"));
    }
}
