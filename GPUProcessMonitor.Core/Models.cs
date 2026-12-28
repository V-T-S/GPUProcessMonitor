using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GPUProcessMonitor.Core;

public readonly record struct AdapterId(ulong Luid, int Physical)
{
    public override string ToString() => $"{Luid:X16}/{Physical}";
}

public readonly record struct Engine(int Index, string Type)
{
    public override string ToString() => $"{Type} · {Index}";
}

public readonly partial record struct Instance(AdapterId Adapter, int? Pid, Engine? Engine)
{
    [GeneratedRegex(@"^(?:pid_([0-9]+)_)?luid_0x([\da-f]{1,8})_0x([\da-f]{1,8})_phys_([0-9]+)(?:_eng_([0-9]+)_engtype_([^#]+))?(?:#[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static Instance? Parse(string name)
    {
        var match = Pattern().Match(name);
        var g = match.Groups;
        if (!match.Success || !int.TryParse(g[4].ValueSpan, out int physical) ||
            !uint.TryParse(g[2].ValueSpan, NumberStyles.HexNumber, null, out var high) ||
            !uint.TryParse(g[3].ValueSpan, NumberStyles.HexNumber, null, out var low)) return null;
        int? pid = null;
        if (g[1].Success)
        {
            if (!int.TryParse(g[1].ValueSpan, out int id)) return null;
            pid = id;
        }
        Engine? engine = null;
        if (g[5].Success)
        {
            if (pid is null || !int.TryParse(g[5].ValueSpan, out int index)) return null;
            engine = new(index, g[6].Value);
        }
        return new(new(((ulong)high << 32) | low, physical), pid, engine);
    }
}

public readonly record struct ProcessKey(int Pid, long? CreatedFileTime)
{
    public bool Verified => CreatedFileTime is > 0;
}

public sealed record ProcessInfo(ProcessKey Key, string Name, string? Path);
public sealed record Device(AdapterId Id, string Name, long? DedicatedCapacity, long? SharedCapacity);
public readonly record struct Load(Engine Engine, double Percent);
public sealed record Peer(string Protocol, string Ip, int Port, string? DnsCandidates,
    long? ReceivedBytes, long? SentBytes, double? DownloadBps, double? UploadBps);
public sealed record GpuProcess(ProcessInfo Info, long? Dedicated, long? Shared, ImmutableArray<Load> Engines)
{
    public ImmutableArray<Peer> Peers { get; init; } = [];
    public int? TcpConnections { get; init; }
    public double? DownloadBps { get; init; }
    public double? UploadBps { get; init; }
    public double? Utilization => Engines.IsEmpty ? null : Engines[0].Percent;
}
public sealed record Adapter(Device Device, long? Dedicated, long? Shared,
    ImmutableArray<Load> Engines, ImmutableArray<GpuProcess> Processes)
{
    public double? Utilization => Engines.IsEmpty ? null : Engines[0].Percent;
}

public sealed record RamProcess(ProcessKey Key, string Name, long WorkingSet, string? Path = null)
{
    public double? Cpu { get; init; }
    public double? KernelCpu { get; init; }
    public double? UserCpu { get; init; }
    public int Threads { get; init; }
    public int Handles { get; init; }
    public double? ReadBps { get; init; }
    public double? WriteBps { get; init; }
}
public sealed record SystemRam(long Total, long Available, ImmutableArray<RamProcess> Processes);

public sealed record Snapshot(DateTimeOffset Timestamp, ImmutableArray<Adapter> Adapters,
    ImmutableArray<string> Diagnostics)
{
    public ImmutableArray<GpuProcess> Network { get; init; } = [];
    public double? Cpu { get; init; }
    public double? DiskRead { get; init; }
    public double? DiskWrite { get; init; }
    public bool DiskTracing { get; init; }
    public SystemRam? Ram { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public double? NetworkSeconds { get; init; }
    public string NetworkStatus { get; init; } = "Unavailable";
    public static Snapshot Failure(string error) => new(DateTimeOffset.UtcNow, [], [error]);
}

public interface ICollector : IDisposable
{
    Snapshot Sample(CancellationToken token);
    void ResetRates() { }
}

public enum Metric { Utilization, Dedicated, Shared }
public readonly record struct Reading(Instance Instance, Metric Metric, double Value);
