using GPUProcessMonitor.Infrastructure;
using Xunit.Abstractions;

namespace GPUProcessMonitor.IntegrationTests;

public class LiveTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PdhAndKmt()
    {
        using var source = new WindowsCollector();
        var first = source.Sample(default);
        Assert.All(first.Adapters, a => Assert.Null(a.Utilization));
        await Task.Delay(1050);
        var second = source.Sample(default);
        source.ResetRates();
        Assert.All(source.Sample(default).Adapters, adapter => Assert.Null(adapter.Utilization));
        output.WriteLine(string.Join(" | ", second.Diagnostics));
        Assert.True(second.Adapters.Length > 0 || second.Diagnostics.Length > 0);
        foreach (var a in second.Adapters)
        {
            output.WriteLine($"{a.Device} dedicated={a.Dedicated} shared={a.Shared} active={a.Utilization}% processes={a.Processes.Length} engines={a.Engines.Length} verified={a.Processes.Count(p => p.Info.Key.Verified)}");
            Assert.All(a.Engines, load => Assert.InRange(load.Percent, 0, 100));
        }
        if (Environment.GetEnvironmentVariable("GPU_REQUIRE_COUNTERS") == "1")
        {
            Assert.Empty(second.Diagnostics);
            Assert.Contains(second.Adapters, a => a.Utilization.HasValue && a.Dedicated.HasValue &&
                a.Shared.HasValue && a.Processes.Any(p => p.Shared.HasValue && p.Dedicated.HasValue));
        }
    }

    [Fact]
    public async Task CounterReadsSurviveProcessChurn()
    {
        using var source = new WindowsCollector();
        source.Sample(default);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // Only launch short-lived, built-in processes without touching the user's running programs.
        for (int i = 0; i < 12; i++)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0") {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                })!;
            var snapshot = source.Sample(stop.Token);
            await process.WaitForExitAsync(stop.Token);
            Assert.True(snapshot.Adapters.Length > 0 || snapshot.Diagnostics.Length > 0);
        }
    }
}
