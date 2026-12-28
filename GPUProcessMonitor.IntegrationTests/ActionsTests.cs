using GPUProcessMonitor.Infrastructure;
using GPUProcessMonitor.Core;
using System.Diagnostics;
using System.Text.Json;

namespace GPUProcessMonitor.IntegrationTests;

file sealed class TemporaryFolder : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("GpuMonitorTests");
    public string FullName => directory.FullName;
    public void Dispose() => directory.Delete(true);
}

public sealed class ActionsTests
{
    [Fact]
    public void SettingsAreLocalNormalizedAndRecoverFromCorruption()
    {
        using var dir = new TemporaryFolder();
        string file = Path.Combine(dir.FullName, "prefs.json");
        var settings = new SettingsFile(file);
        Assert.Equal(new Preferences(), settings.Load());
        settings.Save(new(170, 300, true, 50, 400, true));
        Assert.Equal(new Preferences(1000, 300, true, 50, 100, true), settings.Load());
        File.WriteAllText(file, "{");
        Assert.Equal(new Preferences(), settings.Load());
    }

    [Fact]
    public async Task WritesQuotedInvariantCsvAndVersionedJson()
    {
        using var dir = new TemporaryFolder();
        var name = "=a,b\"quoted";
        var client = new GpuProcess(new(new(101, 400), name, null), 0, null, [new(new(1, "Compute_0"), 4.75)]);
        var data = new Snapshot(DateTimeOffset.UtcNow, [new(new(new(10, 0), "A", null, null), 4, 0, [], [client])], []);
        var path = Path.Combine(dir.FullName, "snapshot");
        await Export.SaveAsync(path, data, false);
        string csv = await File.ReadAllTextAsync(path);
        Assert.Contains("\"'=a,b\"\"quoted\"", csv);
        Assert.Contains("\"4.75\",\"0\",\"\",\"1\",\"Compute_0\",\"4.75\"", csv);
        await Export.SaveAsync(path, data, true);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("bytes", root.GetProperty("units").GetProperty("dedicated").GetString());
        var process = root.GetProperty("adapters")[0].GetProperty("processes")[0];
        Assert.Equal(JsonValueKind.Null, process.GetProperty("shared").ValueKind);
        Assert.Equal(name, process.GetProperty("info").GetProperty("name").GetString());
        Assert.Single(Directory.GetFiles(dir.FullName));
    }

    [Fact]
    public void BlocksSelfUnknownSystemAndRealtime()
    {
        Assert.False(ProcessActions.Allowed(new(Environment.ProcessId, 100)));
        Assert.False(ProcessActions.Allowed(new(4, 100)));
        Assert.False(ProcessActions.Allowed(new(4321, null)));
        Assert.Throws<InvalidOperationException>(() => ProcessActions.Check(new(4, 100)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProcessActions.Priority(new(4, 100), ProcessPriorityClass.RealTime));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyOperatesOnOwnTemporaryChild(bool tree)
    {
        using var child = Process.Start(new ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -Command Start-Sleep -Seconds 12")
            { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            await Task.Delay(600); // Let the hidden console finish creating its host.
            var key = new ProcessKey(child.Id, child.StartTime.ToFileTime());
            ProcessActions.Check(key);
            Assert.Throws<InvalidOperationException>(() => ProcessActions.Check(new(child.Id, key.CreatedFileTime - 1)));
            Assert.False(child.HasExited);
            ProcessActions.Priority(key, ProcessPriorityClass.BelowNormal);
            child.Refresh();
            Assert.Equal(ProcessPriorityClass.BelowNormal, child.PriorityClass);
            ProcessActions.End(key, tree);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
