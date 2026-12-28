using System.Collections.Immutable;

namespace GPUProcessMonitor.Core;

public static class Aggregation
{
    private class Usage
    {
        internal long? Dedicated, Shared;
        internal readonly Dictionary<Engine, double> Engines = [];
        internal void Add(Reading reading)
        {
            switch (reading.Metric)
            {
                case Metric.Utilization when reading.Instance.Engine is { } engine:
                    Engines[engine] = Math.Min(100, Engines.GetValueOrDefault(engine) + reading.Value);
                    break;
                case Metric.Dedicated: Dedicated = (long)reading.Value; break;
                case Metric.Shared: Shared = (long)reading.Value; break;
            }
        }
        public ImmutableArray<Load> Loads() => Engines.Select(x => new Load(x.Key, x.Value))
            .OrderByDescending(x => x.Percent).ThenBy(x => x.Engine.Index).ToImmutableArray();
    }

    private sealed class Board(Device device) : Usage
    {
        public readonly Device Device = device;
        public readonly Dictionary<int, Usage> Clients = [];
    }

    public static Snapshot Build(DateTimeOffset time, IEnumerable<Device> devices, IEnumerable<Reading> values,
        Func<int, ProcessInfo?> resolve, IEnumerable<string> errors)
    {
        var boards = new Dictionary<AdapterId, Board>();
        foreach (var d in devices) boards[d.Id] = new(d);
        var identities = new Dictionary<int, ProcessInfo?>();
        foreach (var r in values)
        {
            if (!double.IsFinite(r.Value) || r.Value < 0 || r.Value >= long.MaxValue) continue;
            var id = r.Instance.Adapter;
            if (!boards.TryGetValue(id, out var board))
                boards[id] = board = new(new(id, $"Adapter {id}", null, null));
            // Adapter memory has its own counters. Shared allocations can appear in multiple processes.
            if (r.Instance.Pid is not int pid) { board.Add(r); continue; }
            if (r.Metric == Metric.Utilization) board.Add(r);
            if (!board.Clients.TryGetValue(pid, out var usage)) board.Clients[pid] = usage = new();
            usage.Add(r);
        }
        var adapters = ImmutableArray.CreateBuilder<Adapter>();
        foreach (var b in boards.Values)
        {
            var clients = ImmutableArray.CreateBuilder<GpuProcess>();
            foreach (var (pid, u) in b.Clients)
            {
                if (!identities.TryGetValue(pid, out var info)) identities[pid] = info = resolve(pid);
                if (info != null)
                    clients.Add(new(info, u.Dedicated, u.Shared, u.Loads()));
            }
            adapters.Add(new(b.Device, b.Dedicated, b.Shared, b.Loads(), clients.ToImmutable()));
        }
        return new(time, adapters.ToImmutable(), errors.ToImmutableArray());
    }
}
