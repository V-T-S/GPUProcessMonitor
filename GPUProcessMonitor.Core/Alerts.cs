namespace GPUProcessMonitor.Core;

public sealed record Preferences(int Interval = 1000, int History = 60, bool Sensors = false,
    int GpuThreshold = 0, int MemoryThreshold = 0, bool TrayOnMinimize = false, bool LogNetwork = false, bool MapHistory = true, bool StartFull = true, int DashboardVersion = 1, int ColorTheme = 0, BehaviorOptions? Behavior = null,
    bool ShowIcons = true, int MonitorColumns = 0, NewProgramMode NewPrograms = NewProgramMode.Off,
    UpdateMode Updates = UpdateMode.Ask, int UpdateDays = 1)
{
    public Preferences Normalize() => this with
    {
        Interval = Interval is 1000 or 2000 or 5000 or 10000 ? Interval : 1000,
        NewPrograms = Enum.IsDefined(NewPrograms) ? NewPrograms : NewProgramMode.Off,
        Updates = Enum.IsDefined(Updates) ? Updates : UpdateMode.Ask,
        UpdateDays = UpdateDays == 7 ? 7 : 1,
        History = History is 60 or 300 or 900 or 3600 ? History : 60,
        GpuThreshold = Math.Clamp(GpuThreshold, 0, 100),
        MemoryThreshold = Math.Clamp(MemoryThreshold, 0, 100)
    };
}

public sealed class Alerts
{
    private readonly Dictionary<(AdapterId Id, string Metric), bool> state = [];
    public IEnumerable<string> Check(Snapshot data, Preferences settings)
    {
        foreach (var stale in state.Keys.Where(k => !data.Adapters.Any(a => a.Device.Id == k.Id)).ToArray())
            state.Remove(stale);
        foreach (var board in data.Adapters)
        {
            var device = board.Device;
            bool Crossed(string name, int threshold, double? value)
            {
                var key = (device.Id, name);
                if (threshold == 0) { state.Remove(key); return false; }
                if (!value.HasValue) return false;
                if (value < threshold - Math.Min(3, threshold / 2d)) state[key] = false;
                if (value < threshold || state.GetValueOrDefault(key)) return false;
                state[key] = true;
                return true;
            }
            if (Crossed("gpu", settings.GpuThreshold, board.Utilization))
                yield return $"{device.Name} · GPU {board.Utilization:N1}%";
            var memory = device.DedicatedCapacity > 0 ? board.Dedicated * 100d / device.DedicatedCapacity : null;
            if (Crossed("memory", settings.MemoryThreshold, memory))
                yield return $"{device.Name} · Dedicated memory {memory:N1}%";
        }
    }
}
