using GPUProcessMonitor.Infrastructure;
using Xunit.Abstractions;

namespace GPUProcessMonitor.IntegrationTests;

// Optional observer. Run during an external workload, with the process name including .exe.
public sealed class WorkloadTests(ITestOutputHelper output)
{
    [Workload]
    public async Task ObserveWorkload()
    {
        var target = Environment.GetEnvironmentVariable("GPU_OBSERVE_PROCESS");
        Assert.False(string.IsNullOrWhiteSpace(target));
        using var source = new WindowsCollector();
        var peaks = new Dictionary<string, double>();
        source.Sample(default);
        for (int i = 0; i < 10; ++i)
        {
            await Task.Delay(400);
            var data = source.Sample(default);
            foreach (var a in data.Adapters)
                foreach (var p in a.Processes.Where(p => p.Info.Name.Equals(target, StringComparison.OrdinalIgnoreCase)))
                    foreach (var engine in p.Engines)
                    {
                        string key = $"{a.Device.Name} / {target} {p.Info.Key.Pid} / {engine.Engine}";
                        peaks[key] = Math.Max(engine.Percent, peaks.GetValueOrDefault(key));
                    }
        }
        foreach (var (key, value) in peaks.Where(pair => pair.Value > 0))
            output.WriteLine($"Peak {key} = {value:0.000}%");
        Assert.Contains(peaks.Values, p => p > 0);
    }
}

internal sealed class WorkloadAttribute : FactAttribute
{
    public WorkloadAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GPU_OBSERVE_PROCESS")))
            Skip = "Set GPU_OBSERVE_PROCESS while running an external GPU workload.";
    }
}
