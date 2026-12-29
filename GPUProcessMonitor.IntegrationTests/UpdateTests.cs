using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

/// <summary>A pretend releases page. Nothing leaves this PC, and the key exists only during a test.</summary>
public sealed class Release : HttpMessageHandler
{
    public const string Password = "only for this test";
    private static readonly (string Private, string Public) pair = UpdateSigning.NewKey(Password), other = UpdateSigning.NewKey(Password);
    public byte[] Package, Manifest;
    public string Signature, Fault = "";
    public string Key => pair.Public;
    public int Asked;

    public Release(string version, bool complete = true)
    {
        Package = Build(complete);
        (Manifest, Signature) = UpdateSigning.Sign(new(version), new MemoryStream(Package), pair.Private, Password);
    }

    public static byte[] Build(bool complete = true)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            void Add(string name, byte[] content) { using var to = zip.CreateEntry("./" + name).Open(); to.Write(content); }
            foreach (string name in new[] { "GPUProcessMonitor.App.exe", "GPUProcessMonitor.App.dll", "GPUProcessMonitor.App.runtimeconfig.json", "GPUProcessMonitor.Core.dll", "coreclr.dll", "docs/new.md" })
                if (complete || name != "coreclr.dll") Add(name, Encoding.ASCII.GetBytes("new " + name));
            Add("GPUProcessMonitor.App.deps.json", """{"targets":{"net":{"runtime/1":{"native":{"coreclr.dll":{}}}}}}"""u8.ToArray());
            Add("GPUProcessMonitor.Infrastructure.dll", File.ReadAllBytes(typeof(UpdateInstall).Assembly.Location));
        }
        return data.ToArray();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        Asked++;
        if (Fault == "offline") throw new HttpRequestException("No connection");
        string path = request.RequestUri!.AbsolutePath;
        HttpResponseMessage Say(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        if (request.RequestUri.Host == "github.com")
        {
            if (Fault == "none") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var move = new HttpResponseMessage(HttpStatusCode.Found);
            move.Headers.Location = new((Fault == "foreign" ? "https://example.com" : "https://release-assets.githubusercontent.com") + path);
            return Task.FromResult(move);
        }
        Assert.Equal("release-assets.githubusercontent.com", request.RequestUri.Host);
        if (path.EndsWith(UpdateManifest.FileName)) return Task.FromResult(Say(Manifest));
        if (path.EndsWith(UpdateManifest.SignatureName))
            return Task.FromResult(Say(Encoding.ASCII.GetBytes(Fault == "unsigned" ? UpdateSigning.Sign(new("1.0.7"), new MemoryStream(Package), other.Private, Password).Signature : Signature)));
        byte[] package = [.. Package];
        if (Fault == "altered") package[^30] ^= 1;
        if (Fault == "short") package = package[..^100];
        return Task.FromResult(Say(package));
    }
}

public sealed class UpdateTests : IDisposable
{
    private static readonly Version Old = new(0, 9, 0), Now = UpdateInstall.Current;
    private readonly string folder = Directory.CreateTempSubdirectory("gpm-").FullName;
    private string Target => Path.Combine(folder, "App");
    public void Dispose() => Directory.Delete(folder, true);

    private UpdateInstall Installer(Release release, Version? current = null)
    {
        if (!Directory.Exists(Target))
        {
            Directory.CreateDirectory(Target);
            File.WriteAllText(Path.Combine(Target, "GPUProcessMonitor.App.exe"), "old");
        }
        return new(Target, release.Key, current ?? Old);
    }

    private string Program => File.ReadAllText(Path.Combine(Target, "GPUProcessMonitor.App.exe"));
    private string[] Beside => [.. Directory.GetFileSystemEntries(folder).Select(f => Path.GetFileName(f)!).Order()];

    [Fact]
    public void OnlyTheRightKeySignsAndEveryChangeIsNoticed()
    {
        using var release = new Release("1.2.3");
        Assert.Equal(new(1, 2, 3), UpdateManifest.Read(release.Manifest, release.Signature, release.Key).Number);
        void Refused(byte[] data, string signature, string key) => Assert.Throws<InvalidDataException>(() => UpdateManifest.Read(data, signature, key));
        for (int i = 0; i < release.Manifest.Length; i++)
        {
            byte[] changed = [.. release.Manifest];
            changed[i] ^= 1;
            Refused(changed, release.Signature, release.Key);
        }
        Refused(release.Manifest, "", release.Key);
        Refused(release.Manifest, "not base64!", release.Key);
        Refused(release.Manifest, release.Signature, UpdateSigning.NewKey(Release.Password).Public);
        Refused(release.Manifest, release.Signature, "");
        Assert.Throws<ArgumentException>(() => UpdateSigning.NewKey("short"));
    }

    [Fact]
    public async Task GoodUpdateReplacesTheCopyAndCanGoBack()
    {
        using var release = new Release(Now.ToString(3));
        var install = Installer(release);
        await install.Stage(release.Manifest, release.Signature, new MemoryStream(release.Package), default);
        Assert.Equal("old", Program);
        List<string> calls = [];
        var result = install.Apply(false, () => true, () => { calls.Add("stop"); return true; }, () => calls.Add("start"));
        Assert.Equal(new UpdateResult(true, Now.ToString(3)), result);
        Assert.Equal(["stop", "start"], calls);
        Assert.Equal("new GPUProcessMonitor.App.exe", Program);
        Assert.True(File.Exists(Path.Combine(Target, "docs", "new.md")));
        Assert.True(install.CanGoBack);
        Assert.Equal(["App", "App.previous", "App.update"], Beside);
        Assert.Equal(result, JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(Path.Combine(install.Staged, UpdateInstall.ResultName))));

        // Give the kept copy the parts of a real build, then use it.
        foreach (string file in Directory.GetFiles(Target)) if (!File.Exists(Path.Combine(install.Previous, Path.GetFileName(file)))) File.Copy(file, Path.Combine(install.Previous, Path.GetFileName(file)));
        install.StageBack();
        Assert.True(install.Apply(true, () => true, () => false, () => { }).Done);
        Assert.Equal("old", Program);
        Assert.False(install.CanGoBack);
    }

    [Theory]
    [InlineData("altered")]
    [InlineData("short")]
    [InlineData("older")]
    [InlineData("same")]
    [InlineData("other version")]
    [InlineData("part of a build")]
    public async Task BadPackageChangesNothing(string fault)
    {
        using var release = new Release(fault == "other version" ? "7.0.0" : Now.ToString(3), fault != "part of a build");
        var install = Installer(release, fault switch { "older" => new(99, 0, 0), "same" => Now, _ => Old });
        byte[] package = fault == "short" ? release.Package[..^1] : [.. release.Package];
        if (fault == "altered") package[^30] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => install.Stage(release.Manifest, release.Signature, new MemoryStream(package), default));
        Assert.Equal("old", Program);
        Assert.Equal(["App"], Beside);
    }

    [Fact]
    public async Task ProblemWhileInstallingBringsTheOldCopyBack()
    {
        using var release = new Release(Now.ToString(3));
        var install = Installer(release);
        Task Stage() => install.Stage(release.Manifest, release.Signature, new MemoryStream(release.Package), default);
        await Stage();
        Assert.False(install.Apply(false, () => false, () => throw new InvalidOperationException("must not stop"), () => { }).Done);
        int starts = 0;
        var result = install.Apply(false, () => true, () => true, () => { if (starts++ == 0) throw new IOException("did not start"); });
        Assert.Contains("did not start", result.Problem);
        Assert.Equal((2, "old"), (starts, Program));
        // A file in use stops the exchange before anything is replaced.
        using (File.OpenRead(Path.Combine(Target, "GPUProcessMonitor.App.exe"))) Assert.False(install.Apply(false, () => true, () => false, () => { }).Done);
        Assert.Equal("old", Program);
    }

    [Fact]
    public async Task HelperInstallsOnlySignedUpdatesAndNeverGetsAPath()
    {
        using var release = new Release(Now.ToString(3));
        var install = Installer(release);
        string pipe = "gpm-test-" + Guid.NewGuid().ToString("N"), file = Path.Combine(folder, UpdateManifest.Package);
        File.WriteAllBytes(file, release.Package);
        using var stop = new CancellationTokenSource();
        var run = new HelperServer(pipe, install: async (data, signature, package, cancel) => await install.Stage(data, signature, package, cancel)).Run(stop.Token);
        Task<AdminResult> Send(byte[] data, string signature, string package, uint? id = null) => HelperClient.Update(pipe, () => id ?? (uint)Environment.ProcessId, data, signature, package);
        Assert.False((await Send(release.Manifest, release.Signature, file, 4)).Done);
        Assert.Contains("signature", (await Send(release.Manifest, "AAAA", file)).Problem);
        string cut = Path.Combine(folder, "cut.zip");
        File.WriteAllBytes(cut, [.. release.Package.Select((b, i) => i == 50 ? (byte)(b ^ 1) : b)]);
        Assert.Contains("checksum", (await Send(release.Manifest, release.Signature, cut)).Problem);
        Assert.False(Directory.Exists(install.Staged));
        Assert.Equal(new AdminResult(true), await Send(release.Manifest, release.Signature, file));
        Assert.True(Directory.Exists(install.Staged));
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ZipIsCheckedCompletelyBeforeTheUserIsAsked()
    {
        using var release = new Release("1.0.7");
        File.WriteAllBytes(Path.Combine(folder, UpdateManifest.Package), release.Package);
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateInstall.Check(folder, release.Key, Now));
        File.WriteAllBytes(Path.Combine(folder, UpdateManifest.FileName), release.Manifest);
        File.WriteAllText(Path.Combine(folder, UpdateManifest.SignatureName), release.Signature + "\r\n");
        Assert.Equal("1.0.7", (await UpdateInstall.Check(folder, release.Key, Now)).Version);
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateInstall.Check(folder, release.Key, new(1, 0, 7)));
        File.AppendAllText(Path.Combine(folder, UpdateManifest.Package), "x");
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateInstall.Check(folder, release.Key, Now));
    }

    [Fact]
    public void InstalledCopyIsComplete()
    {
        string from = Path.Combine(folder, "from"), to = Path.Combine(folder, "to");
        Directory.CreateDirectory(from);
        using (var zip = new ZipArchive(new MemoryStream(Release.Build()))) zip.ExtractToDirectory(from);
        void Add(string name) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(from, name))!); File.WriteAllText(Path.Combine(from, name), name); }
        string[] ours = [@"amd64\KernelTraceControl.dll", @"amd64\msdia140.dll", @"de\coreclr.resources.dll"], foreign = ["other.dll", @"amd64\other.dll", @"de\other.resources.dll", @"de\coreclr.dll.exe", @"x86\KernelTraceControl.dll", @"Data\log.txt", "pocket.mode"];
        foreach (string name in ours.Concat(foreign)) Add(name);
        Installation.CopyProgram(from, to);
        Assert.All(ours, name => Assert.True(File.Exists(Path.Combine(to, name)), name));
        Assert.All(foreign, name => Assert.False(File.Exists(Path.Combine(to, name)), name));

        // Compares a real build, when one is named.
        if (Environment.GetEnvironmentVariable("GPU_TEST_BUILD") is not { Length: > 0 } build) return;
        Installation.CopyProgram(build, to);
        static string[] Files(string root) => [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Order()];
        Assert.Equal(Files(build), Files(to));
    }

    [Fact]
    public void SwitchesDoNothingOutsideTheUpdateFolder() => Assert.Equal(2, UpdateInstall.ApplyReal(false));
}
