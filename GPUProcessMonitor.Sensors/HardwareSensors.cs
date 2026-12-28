using System.Collections.Immutable;
using LibreHardwareMonitor.Hardware;

namespace GPUProcessMonitor.Sensors;

public sealed record SensorValue(string Device, string Name, double Value, string Unit);
public sealed record SensorReport(DateTimeOffset Time, ImmutableArray<SensorValue> Values, string? Error);

public interface ISensorSource : IDisposable
{
    SensorReport Read();
}

public sealed class HardwareSensors : ISensorSource
{
    private Computer? computer;
    public SensorReport Read()
    {
        if (computer == null)
        {
            computer = new Computer { IsGpuEnabled = true };
            computer.Open();
        }
        var values = ImmutableArray.CreateBuilder<SensorValue>();
        var errors = new List<string>();
        foreach (var gpu in computer.Hardware)
        {
            try
            {
                gpu.Update();
                foreach (var s in gpu.Sensors)
                {
                    string? unit = s.SensorType switch
                    {
                        SensorType.Temperature => "°C", SensorType.Power => "W",
                        SensorType.Clock => "MHz", SensorType.Fan => "RPM", _ => null
                    };
                    if (unit != null && s.Value is float value && float.IsFinite(value))
                        values.Add(new(gpu.Name, s.Name, value, unit));
                }
            }
            catch (Exception e) { errors.Add($"{gpu.Name} · {e.Message}"); }
        }
        if (values.Count == 0 && errors.Count == 0) errors.Add("No GPU sensors available with current driver and permissions.");
        return new(DateTimeOffset.UtcNow, values.ToImmutable(), errors.Count > 0 ? string.Join("\n", errors) : null);
    }

    public void Dispose()
    {
        try { computer?.Close(); }
        catch (Exception) { /* The optional driver may already have gone away. */ }
        computer = null;
    }
}

public sealed class SensorWorker(Func<ISensorSource> create)
{
    private volatile SensorReport? latest;
    public SensorReport? Latest => latest;
    public volatile bool Enabled;

    public Task RunAsync(CancellationToken stop) => Task.Run(async () =>
    {
        ISensorSource? source = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (Enabled)
                {
                    try { source ??= create(); latest = source.Read(); }
                    catch (Exception e)
                    {
                        latest = new(DateTimeOffset.UtcNow, [], e.Message);
                        source?.Dispose();
                        source = null;
                    }
                }
                else { source?.Dispose(); source = null; latest = null; }
                for (int i = 0; i < (Enabled ? 12 : 1); i++)
                {
                    await Task.Delay(250, stop);
                    if (!Enabled) break;
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { source?.Dispose(); }
    });
}
