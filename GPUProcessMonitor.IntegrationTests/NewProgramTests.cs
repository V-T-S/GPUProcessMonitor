using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

public sealed class NewProgramTests : IDisposable
{
    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
    private readonly string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData(NewProgramMode.Off, true, "P", NewProgramStep.Nothing)]
    [InlineData(NewProgramMode.Notify, true, "P", NewProgramStep.Notify)]
    [InlineData(NewProgramMode.Learn, true, "P", NewProgramStep.Allow)]
    [InlineData(NewProgramMode.Learn, true, null, NewProgramStep.Notify)]
    [InlineData(NewProgramMode.Learn, false, "P", NewProgramStep.Notify)]
    public void OnlySignedProgramsWithAdministratorAccessAreAllowed(NewProgramMode mode, bool admin, string? publisher, NewProgramStep step)
    {
        Assert.Equal(step, NewPrograms.Decide(mode, admin, publisher, @"C:\Fixture\a.exe"));
        // A script host is signed by Microsoft, but runs anything.
        Assert.NotEqual(NewProgramStep.Allow, NewPrograms.Decide(mode, admin, publisher, @"C:\Windows\System32\cmd.exe"));
    }

    [Fact]
    public void AnyOutgoingRuleThatIsOnDecides()
    {
        FirewallRule R(string text) => FirewallRule.Parse("x", @"v2.33|App=C:\Fixture\a.exe|" + text);
        Assert.True(NewPrograms.Covered(@"c:\fixture\A.exe", [R("Action=Block|Active=TRUE|Dir=Out|")]));
        Assert.False(NewPrograms.Covered(@"C:\Fixture\a.exe", [R("Action=Allow|Active=FALSE|Dir=Out|"), R("Action=Allow|Active=TRUE|Dir=In|")]));
    }

    [Fact]
    public void AutomaticRuleIsMarkedAndItsSignatureCheckedAgain()
    {
        var fake = new FakeFirewall();
        var work = new AdminWork(fake, new(folder), _ => "Example | Publisher");
        var rule = NewRule.Create(false, Ping, null, null) with { Publisher = "Example | Publisher" };
        Assert.True(work.Change(new(AdminAction.Add, [rule])).Done);
        var read = FirewallRule.Parse(rule.Id, Assert.Single(fake.Stored).Value);
        Assert.True(read is { Learned: true, Action: "Allow", Owner: RuleOwner.Monitor });
        Assert.EndsWith("Signed by Example  Publisher.", read.Description);
        Assert.False(work.Change(new(AdminAction.Add, [NewRule.Create(false, Ping, null, null) with { Publisher = "Other" }])).Done);
        Assert.NotNull(RuleGuard.Check(rule with { Block = true }));
        Assert.NotNull(RuleGuard.Check(rule with { Address = "192.0.2.1" }));
        Assert.NotNull(RuleGuard.Check(rule with { Program = Path.Combine(Environment.SystemDirectory, "cmd.exe") }));
    }

    [Fact]
    public void SignatureIsReadFromCatalogAndUnsignedFilesHaveNone()
    {
        Assert.Contains("Microsoft", Signatures.Publisher(Ping));
        string file = Path.Combine(folder, "it's [new] $(x).exe");
        File.WriteAllText(file, "not a program");
        Assert.Null(Signatures.Publisher(file));
        // One changed byte makes a signed file untrusted.
        byte[] data = File.ReadAllBytes(Ping);
        data[^1] ^= 1;
        data[data.Length / 2] ^= 1;
        File.WriteAllBytes(file, data);
        Assert.Null(Signatures.Publisher(file));
    }

    [Fact]
    public unsafe void WindowsEventIsReadAndOthersAreIgnored()
    {
        byte[] name = Encoding.Unicode.GetBytes("\\device\\harddiskvolume3\\a.exe\0"), sid = new byte[28];
        var user = WindowsIdentity.GetCurrent().User!;
        user.GetBinaryForm(sid, 0);
        byte* e = (byte*)NativeMemory.AllocZeroed(256), d = (byte*)NativeMemory.AllocZeroed(64);
        try
        {
            fixed (byte* n = name, s = sid)
            {
                *(long*)e = DateTime.UtcNow.ToFileTimeUtc();
                *(uint*)(e + 8) = 0x1 | 0x4 | 0x10 | 0x20 | 0x40;
                e[16] = 6;
                *(uint*)(e + 36) = 0xC0000201;
                *(ushort*)(e + 54) = 443;
                *(int*)(e + 64) = name.Length;
                *(byte**)(e + 72) = n;
                *(byte**)(e + 80) = s;
                *(int*)(e + 104) = 3;
                *(byte**)(e + 112) = d;
                *(ushort*)(d + 8) = 48;
                var read = BlockedWatch.Read(e)!;
                Assert.Equal((@"\device\harddiskvolume3\a.exe", "192.0.2.1", 443, "TCP", user.Value), (read.Connection.Program, read.Connection.Address, read.Connection.Port, read.Connection.Protocol, read.User));
                *(ushort*)(d + 8) = 44;
                Assert.Null(BlockedWatch.Read(e));
                *(ushort*)(d + 8) = 48;
                *(int*)(e + 104) = 6;
                Assert.Null(BlockedWatch.Read(e));
            }
        }
        finally { NativeMemory.Free(e); NativeMemory.Free(d); }
    }

    [Fact]
    public async Task HelperTellsOnlyTheRightUserAndClientTrustsOnlyTheService()
    {
        string pipe = "gpm-test-" + Guid.NewGuid().ToString("N"), me = WindowsIdentity.GetCurrent().User!.Value;
        using var stop = new CancellationTokenSource();
        var server = new HelperServer(pipe);
        var run = server.Run(stop.Token);
        List<string> got = [], fooled = [];
        using var client = new HelperClient(pipe, () => (uint)Environment.ProcessId, c => { lock (got) got.Add(c.Program); }).Start();
        using var careful = new HelperClient(pipe, () => 4, c => { lock (fooled) fooled.Add(c.Program); }).Start();
        for (int i = 0; i < 100 && !client.Connected; i++) await Task.Delay(50);
        await Task.Delay(300);
        void Send(string program, string? user) => server.Send(new(new(DateTimeOffset.Now, program, "192.0.2.1", 443, "TCP"), user));
        Send("other", "S-1-5-21-1-2-3-1001");
        Send("mine", me);
        Send("mine", me);
        Send("service", "S-1-5-18");
        for (int i = 0; i < 100 && got.Count < 2; i++) await Task.Delay(50);
        await Task.Delay(300);
        lock (got) Assert.Equal(["mine", "service"], got);
        Assert.Empty(fooled);
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void HelperSwitchDoesNothingOutsideTheService() => Assert.Equal(2, Helper.Run());
}
