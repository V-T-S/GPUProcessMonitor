using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed unsafe class WindowsCollector : ICollector
{
    [DllImport("pdh", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, nuint user, out nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint user, out nint counter);
    [DllImport("pdh")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh")] private static extern uint PdhCloseQuery(nint query);
    [DllImport("pdh")] private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format,
        ref uint bytes, out uint count, byte* data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Item { public char* Name; public uint Status; public double Value; }
    private const uint MoreData = 0x800007D2, FormatDouble = 0x200;
    private sealed class Counter(string path, Metric metric, bool process)
    {
        public readonly string Path = path;
        public readonly Metric Metric = metric;
        public readonly bool Process = process;
        public nint Handle;
        public uint Error;
    }

    private readonly Counter[] counters = [
        new(@"\GPU Engine(*)\Utilization Percentage", Metric.Utilization, true),
        new(@"\GPU Process Memory(*)\Dedicated Usage", Metric.Dedicated, true),
        new(@"\GPU Process Memory(*)\Shared Usage", Metric.Shared, true),
        new(@"\GPU Adapter Memory(*)\Dedicated Usage", Metric.Dedicated, false),
        new(@"\GPU Adapter Memory(*)\Shared Usage", Metric.Shared, false)
    ];
    private readonly RamReader ram = new();
    private nint reads, writes;
    [StructLayout(LayoutKind.Sequential)]
    private struct Cooked { public uint Status; public double Value; }
    [DllImport("pdh")]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out Cooked value);
    private double? Rate(nint handle) => samples > 1 && handle != 0 &&
        PdhGetFormattedCounterValue(handle, FormatDouble, 0, out var value) == 0 &&
        value.Status <= 1 && double.IsFinite(value.Value) && value.Value >= 0 ? value.Value : null;

    private readonly NetworkMonitor network = new();
    public BehaviorMonitor? Behavior { set => network.Behavior = value; }
    private nint query;
    private long retryAt, discoverAt, lastRead, nextUnknownCheck;
    private int samples;
    private Device[] devices = [];
    private string? discoveryError;
    private byte[] buffer = new byte[65536];
    private readonly List<Reading> readings = [];
    private readonly ProcessCatalog processes = new();
    private Dictionary<string, Instance?> previous = new(StringComparer.Ordinal), current = new(StringComparer.Ordinal);

    private void Open()
    {
        Close();
        uint error = PdhOpenQueryW(null, 0, out query);
        if (error != 0) throw new InvalidOperationException($"PDH open 0x{error:X8}");
        foreach (var c in counters)
            c.Error = PdhAddEnglishCounterW(query, c.Path, 0, out c.Handle);
        PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", 0, out reads);
        PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", 0, out writes);
        retryAt = Environment.TickCount64 + 30000;
        samples = 0;
    }

    public Snapshot Sample(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long now = Environment.TickCount64;
        if (query == 0 || (now >= retryAt && counters.Any(c => c.Error != 0))) Open();
        List<string> errors = [];
        readings.Clear();
        (current, previous) = (previous, current);
        current.Clear();
        var timestamp = DateTimeOffset.UtcNow;
        uint status = PdhCollectQueryData(query);
        if (status != 0)
        {
            errors.Add($"GPU counters unavailable · PDH 0x{status:X8}");
            foreach (var c in counters.Where(c => c.Error != 0)) errors.Add($"{c.Path} · 0x{c.Error:X8}");
            Close();
            discoverAt = 0;
        }
        else
        {
            samples++;
            foreach (var c in counters)
            {
                token.ThrowIfCancellationRequested();
                if (c.Metric == Metric.Utilization && (samples == 1 || now - lastRead > 35000) && c.Error == 0)
                {
                    errors.Add("Warming up GPU Engine");
                    continue;
                }
                if (c.Handle != 0) c.Error = ReadArray(c);
                if (c.Error != 0) errors.Add($"{c.Path} · 0x{c.Error:X8}");
            }
        }
        lastRead = now;
        if (now >= discoverAt || (now >= nextUnknownCheck && UnknownDevice()))
        {
            try
            {
                devices = Adapters.Discover();
                discoveryError = devices.Length == 0 ? "D3DKMT found no hardware adapters" : null;
            }
            catch (Exception ex) { devices = []; discoveryError = ex.Message; }
            nextUnknownCheck = now + 30000;
            discoverAt = now + (discoveryError == null ? 300000 : 30000);
        }
        if (discoveryError != null) errors.Add(discoveryError);
        if (readings.Count == 0) errors.Add("No GPU instances reported. Check WDDM driver and counter access.");
        processes.Begin();
        var snapshot = Aggregation.Build(timestamp, devices, readings,
            pid => processes.Resolve(pid, timestamp.ToFileTime()), errors);
        if (status == 0) snapshot = snapshot with { DiskRead = Rate(reads), DiskWrite = Rate(writes) };
        try { snapshot = snapshot with { Ram = ram.Read(processes), Cpu = ram.Cpu }; }
        catch (Exception e) { snapshot = snapshot with { Diagnostics = snapshot.Diagnostics.Add("RAM: " + e.Message) }; }
        try { return network.Attach(snapshot, pid => processes.Resolve(pid, timestamp.ToFileTime())); }
        catch (Exception e) { return snapshot with { NetworkStatus = e.Message }; }
    }

    private bool UnknownDevice()
    {
        foreach (var reading in readings)
        {
            bool known = false;
            foreach (var device in devices)
                if (device.Id == reading.Instance.Adapter) { known = true; break; }
            if (!known) return true;
        }
        return false;
    }

    private uint ReadArray(Counter c)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint size = (uint)buffer.Length;
            fixed (byte* memory = buffer)
            {
                var status = PdhGetFormattedCounterArrayW(c.Handle, FormatDouble, ref size, out uint count, memory);
                if (status == MoreData)
                {
                    // With a nonzero undersized buffer PDH need not return a usable size.
                    if (buffer.Length >= 32 * 1024 * 1024) return status;
                    uint needed = 0;
                    PdhGetFormattedCounterArrayW(c.Handle, FormatDouble, ref needed, out _, null);
                    buffer = new byte[Math.Clamp(needed, (uint)buffer.Length * 2, 32u * 1024 * 1024)];
                    continue;
                }
                if (status != 0) return status;
                if (count > buffer.Length / sizeof(Item)) return 0xC0000BC6;
                int start = readings.Count;
                var items = (Item*)memory;
                var prior = previous.GetAlternateLookup<ReadOnlySpan<char>>();
                var active = current.GetAlternateLookup<ReadOnlySpan<char>>();
                for (int i = 0; i < count; i++)
                {
                    ref var item = ref items[i];
                    if (item.Status > 1 || item.Name == null || !double.IsFinite(item.Value) || item.Value < 0) continue;
                    var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(item.Name);
                    if (!prior.TryGetValue(name, out string? saved, out var instance) &&
                        !active.TryGetValue(name, out saved, out instance))
                    {
                        saved = name.ToString();
                        instance = Instance.Parse(saved);
                    }
                    current[saved] = instance;
                    if (instance is { } key && key.Pid.HasValue == c.Process &&
                        key.Engine.HasValue == (c.Metric == Metric.Utilization))
                        readings.Add(new(key, c.Metric, item.Value));
                }
                return start == readings.Count ? 0x800007D5 : 0;
            }
        }
        return MoreData;
    }

    private void Close()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
    }
    public void ResetRates() { samples = 0; network.Reset(); ram.Reset(); }
    public void Dispose() { Close(); network.Dispose(); }
}
