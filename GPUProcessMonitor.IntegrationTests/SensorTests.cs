using GPUProcessMonitor.Sensors;
using Xunit.Abstractions;

namespace GPUProcessMonitor.IntegrationTests;

public class SensorTests(ITestOutputHelper output)
{
    private sealed class Missing : ISensorSource
    {
        public SensorReport Read() => throw new UnauthorizedAccessException("denied");
        public void Dispose() { }
    }
    [Fact]
    public async Task NoSensorsIsRecoverable()
    {
        var worker = new SensorWorker(() => new Missing()) { Enabled = true };
        using var stop = new CancellationTokenSource(5000);
        var task = worker.RunAsync(stop.Token);
        while (worker.Latest == null) await Task.Delay(20, stop.Token);
        Assert.Empty(worker.Latest.Values);
        Assert.Equal("denied", worker.Latest.Error);
        stop.Cancel();
        await task;
    }

    [LiveSensor]
    public async Task OptionalGpuProbe()
    {

        var worker = new SensorWorker(() => new HardwareSensors()) { Enabled = true };
        using var stop = new CancellationTokenSource(30000);
        var task = worker.RunAsync(stop.Token);
        while (worker.Latest == null) await Task.Delay(50, stop.Token);
        output.WriteLine($"Sensors = {worker.Latest.Values.Length} {worker.Latest.Error}");
        Assert.True(worker.Latest.Values.Length > 0 || worker.Latest.Error != null);
        stop.Cancel();
        await task;
    }
}

internal sealed class LiveSensorAttribute : FactAttribute
{
    public LiveSensorAttribute()
    {
        if (Environment.GetEnvironmentVariable("GPU_PROBE_SENSORS") != "1")
            Skip = "Set GPU_PROBE_SENSORS to opt into the actual hardware probe.";
    }
}
