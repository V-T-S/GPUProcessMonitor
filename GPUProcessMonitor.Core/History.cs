namespace GPUProcessMonitor.Core;

public readonly record struct PointInTime(DateTimeOffset Timestamp, double? Utilization, double? Process,
    long? Dedicated, long? Shared, bool BreakBefore, double? Down = null, double? Up = null);

// One hour at the fastest interval, plus one point for the left boundary.
// Keep only metrics, never file names or full snapshot graphs.
public sealed class History
{
    private readonly record struct Client(int Pid, long Created, double Load);
    private readonly record struct Traffic(ProcessKey Key, double? Down, double? Up);
    private sealed record Frame(AdapterId Id, double? Rate, long? Dedicated, long? Shared, Client[] Clients);
    private readonly Queue<(DateTimeOffset Time, Frame[] Boards, bool Gap, Traffic[] Network)> frames = new(3602);
    public int Count => frames.Count;

    private DateTimeOffset? previous;
    public void Add(Snapshot data, int intervalMs = 1000)
    {
        if (data.Timestamp < previous) frames.Clear();
        bool gap = previous.HasValue && (data.Timestamp - previous.Value).TotalMilliseconds > 2.5 * intervalMs;
        previous = data.Timestamp;
        var boards = data.Adapters.Select(a => new Frame(a.Device.Id, a.Utilization, a.Dedicated, a.Shared,
            a.Processes.Where(p => p.Info.Key.Verified && p.Utilization.HasValue)
                .Select(p => new Client(p.Info.Key.Pid, p.Info.Key.CreatedFileTime!.Value, p.Utilization!.Value))
                .ToArray())).ToArray();
        var traffic = data.Network.Concat(data.Adapters.SelectMany(a => a.Processes))
            .Where(p => p.Info.Key.Verified).DistinctBy(p => p.Info.Key)
            .Select(p => new Traffic(p.Info.Key, p.DownloadBps, p.UploadBps)).ToArray();
        frames.Enqueue((data.Timestamp, boards, gap, traffic));
        while (frames.Count > 3601 || data.Timestamp - frames.Peek().Time > TimeSpan.FromHours(1))
            frames.Dequeue();
    }

    public PointInTime[] Read(AdapterId id, ProcessKey? selected, DateTimeOffset from)
    {
        var results = new List<PointInTime>(Math.Min(frames.Count, (int)Math.Clamp(((previous ?? from) - from).TotalSeconds + 1, 1, 3601)));
        foreach (var (time, boards, gap, network) in frames)
        {
            if (time < from) continue;
            Frame? board = null;
            foreach (var item in boards) if (item.Id == id) { board = item; break; }
            double? active = null;
            if (selected is { Verified: true } key && board != null)
                foreach (var p in board.Clients)
                    if (p.Pid == key.Pid && p.Created == key.CreatedFileTime) { active = p.Load; break; }
            Traffic traffic = default;
            if (selected is { Verified: true } identity)
                foreach (var row in network)
                    if (row.Key == identity) { traffic = row; break; }
            results.Add(new(time, board?.Rate, active, board?.Dedicated, board?.Shared, gap, traffic.Down, traffic.Up));
        }
        return results.ToArray();
    }
}

