using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace GPUProcessMonitor.Infrastructure;

public readonly record struct Remote(int Pid, string Protocol, string Ip, int Port);

public sealed class TrafficWindow
{
    private readonly Dictionary<int,(long Down,long Up,long First)> totals = [];
    private readonly Dictionary<Remote,(long Down,long Up)> peers = [];
    public void Add(int pid, int bytes, bool sent, long timestamp, Remote? peer = null)
    {
        if (pid <= 0 || bytes <= 0) return;
        lock (totals)
        {
            if (peer is { } key)
            {
                var value = peers.GetValueOrDefault(key);
                peers[key] = (value.Down + (sent ? 0 : bytes), value.Up + (sent ? bytes : 0));
            }
            var old = totals.GetValueOrDefault(pid);
            totals[pid] = (old.Down + (sent ? 0 : bytes), old.Up + (sent ? bytes : 0),
                old.First == 0 ? timestamp : Math.Min(old.First, timestamp));
        }
    }

    public Dictionary<int,(long Down,long Up,long First)> Drain(Dictionary<Remote,(long Down,long Up)>? endpoints = null)
    {
        lock (totals)
        {
            var result = new Dictionary<int,(long Down,long Up,long First)>(totals);
            if (endpoints != null)
                foreach (var pair in peers) endpoints[pair.Key] = pair.Value;
            peers.Clear();
            totals.Clear();
            return result;
        }
    }
}

internal sealed class NetworkMonitor : IDisposable
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(byte[]? table, ref int size, bool sort, int family, int kind, uint reserved);
    private byte[] buffer = new byte[16384];
    private readonly EndpointNames names = new();
    private readonly TrafficWindow traffic = new(), disk = new();
    private TraceEventSession? session;
    internal BehaviorMonitor? Behavior { get; set; }
    private volatile string? error;
    private readonly Dictionary<ProcessKey,long> recent = [];
    private long previous;
    private int lost;

    private void Start()
    {
        try
        {
            if (TraceEventSession.IsElevated() != true)
            {
                error = "Network rates need elevated tracing permissions";
                Behavior?.SetKernelStatus("Unavailable without elevation; event log and process snapshots remain.");
                return;
            }
            session = new TraceEventSession($"GpuMonitor-{Guid.NewGuid():N}") { StopOnDispose = true };
            AppDomain.CurrentDomain.ProcessExit += OnExit;
            var extra = Behavior == null ? KernelTraceEventParser.Keywords.None :
                KernelTraceEventParser.Keywords.ImageLoad | KernelTraceEventParser.Keywords.VirtualAlloc |
                KernelTraceEventParser.Keywords.FileIO | KernelTraceEventParser.Keywords.FileIOInit |
                KernelTraceEventParser.Keywords.Registry;
            var basic = KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.DiskIO |
                KernelTraceEventParser.Keywords.DiskIOInit | KernelTraceEventParser.Keywords.Thread | KernelTraceEventParser.Keywords.Process;
            bool expanded = extra != KernelTraceEventParser.Keywords.None;
            try { session.EnableKernelProvider(basic | extra); }
            catch when (expanded)
            {
                // Preserve the original traffic collector if optional behavior keywords are rejected.
                session.Dispose();
                session = new TraceEventSession($"GpuMonitor-{Guid.NewGuid():N}") { StopOnDispose = true };
                session.EnableKernelProvider(basic);
                expanded = false;
            }
            var source = session.Source;
            var kernel = source.Kernel;
            if (Behavior is { } behavior)
            {
                try
                {
                    kernel.All += behavior.ObserveKernel;
                    behavior.SetKernelStatus(expanded ? "Subscribed: process, thread, image, allocation, file, registry and network; CPU remains sampled." :
                        "Optional provider flags rejected; basic process/thread/network/disk tracing only.");
                }
                catch (Exception ex) { behavior.SetKernelStatus("Behavior event subscription unavailable: " + ex.GetType().Name); }
            }
            kernel.DiskIORead += e => disk.Add(e.ProcessID, e.TransferSize, false, e.TimeStamp.ToFileTimeUtc());
            kernel.DiskIOWrite += e => disk.Add(e.ProcessID, e.TransferSize, true, e.TimeStamp.ToFileTimeUtc());
            // ETW TCP events use the connection orientation in both directions.
            // UDP receive events instead use the packet source as the peer.
            kernel.TcpIpSend += e => traffic.Add(e.ProcessID, e.size, true, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "TCP", e.daddr.ToString(), e.dport));
            kernel.TcpIpRecv += e => traffic.Add(e.ProcessID, e.size, false, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "TCP", e.daddr.ToString(), e.dport));
            kernel.TcpIpSendIPV6 += e => traffic.Add(e.ProcessID, e.size, true, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "TCP", e.daddr.ToString(), e.dport));
            kernel.TcpIpRecvIPV6 += e => traffic.Add(e.ProcessID, e.size, false, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "TCP", e.daddr.ToString(), e.dport));
            kernel.UdpIpSend += e => traffic.Add(e.ProcessID, e.size, true, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "UDP", e.daddr.ToString(), e.dport));
            kernel.UdpIpRecv += e => traffic.Add(e.ProcessID, e.size, false, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "UDP", e.saddr.ToString(), e.sport));
            kernel.UdpIpSendIPV6 += e => traffic.Add(e.ProcessID, e.size, true, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "UDP", e.daddr.ToString(), e.dport));
            kernel.UdpIpRecvIPV6 += e => traffic.Add(e.ProcessID, e.size, false, e.TimeStamp.ToFileTimeUtc(), new Remote(e.ProcessID, "UDP", e.saddr.ToString(), e.sport));

            _ = Task.Run(() =>
            {
                try { source.Process(); }
                catch (Exception) { }
                finally { error = "Network event stream stopped"; Behavior?.SetKernelStatus("Event stream stopped."); }
            });
        }
        catch (Exception ex) { error = "Network rates unavailable · " + ex.Message; Behavior?.SetKernelStatus("Unavailable: " + ex.GetType().Name); Dispose(); }
    }

    private bool ReadTcp(int family, Dictionary<int,int> counts, Dictionary<Remote,(long Down,long Up)> endpoints)
    {
        int size = buffer.Length;
        uint result = GetExtendedTcpTable(buffer, ref size, false, family, 5, 0);
        if (result == 122 && size is > 0 and < 67108864)
        {
            buffer = new byte[size];
            result = GetExtendedTcpTable(buffer, ref size, false, family, 5, 0);
        }
        if (result != 0) return false;
        int stride = family == 2 ? 24 : 56;
        int n = BitConverter.ToInt32(buffer);
        if (n < 0 || n > (buffer.Length - 4) / stride) return false;
        for (int i = 0; i < n; i++)
        {
            int row = 4 + i * stride;
            if (BitConverter.ToInt32(buffer, row + (family == 2 ? 0 : 48)) != 5) continue;
            int pid = BitConverter.ToInt32(buffer, row + stride - 4);
            int addr = row + (family == 2 ? 12 : 24);
            var ip = new System.Net.IPAddress(buffer.AsSpan(addr, family == 2 ? 4 : 16));
            int port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(row + stride - (family == 2 ? 8 : 12)));
            endpoints.TryAdd(new(pid, "TCP", ip.ToString(), port), default);
            counts[pid] = counts.GetValueOrDefault(pid) + 1;
        }
        return true;
    }

    public Snapshot Attach(Snapshot sample, Func<int,ProcessInfo?> resolve)
    {
        if (session == null && error == null) Start();
        names.Refresh();
        var endpoints = new Dictionary<Remote,(long Down,long Up)>();
        var connections = new Dictionary<int,int>();
        long at = DateTime.UtcNow.ToFileTimeUtc();
        bool tcp = ReadTcp(2, connections, endpoints) & ReadTcp(23, connections, endpoints);
        var bytes = traffic.Drain(endpoints);
        var transfers = disk.Drain();
        var byPid = endpoints.ToLookup(pair => pair.Key.Pid);
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(previous, now).TotalSeconds;
        int drops = session?.EventsLost ?? 0;
        bool valid = previous != 0 && seconds > 0 && error == null && drops == lost;
        previous = now;
        lost = drops;
        if (drops > 0 && error == null) Behavior?.SetKernelStatus($"Event losses reported: {drops:N0}; coverage partial.");
        var clients = sample.Adapters.SelectMany(a => a.Processes).DistinctBy(p => p.Info.Key.Pid)
            .ToDictionary(p => p.Info.Key.Pid);
        foreach (var expired in recent.Where(pair => now > pair.Value).Select(pair => pair.Key).ToArray())
            recent.Remove(expired);
        foreach (int pid in connections.Keys.Concat(bytes.Keys).Concat(recent.Keys.Select(k => k.Pid)).Distinct())
            if (!clients.ContainsKey(pid) && resolve(pid) is { } info) clients[pid] = new(info, null, null, []);
        var rows = new Dictionary<int,GpuProcess>();
        foreach (var (pid,p) in clients)
        {
            var b = bytes.GetValueOrDefault(pid);
            bool known = p.Info.Key.CreatedFileTime is long created && created <= at &&
                (b.First == 0 || b.First >= created);
            if (valid && known && (b.Up > 0 || b.Down > 0))
                recent[p.Info.Key] = now + Stopwatch.Frequency * 30;
            rows[pid] = p with {
                Peers = byPid[pid].Select(pair => new Peer(pair.Key.Protocol, pair.Key.Ip, pair.Key.Port,
                    names.Lookup(pair.Key.Ip), valid && known ? pair.Value.Down : null, valid && known ? pair.Value.Up : null,
                    valid && known ? pair.Value.Down / seconds : null, valid && known ? pair.Value.Up / seconds : null)).ToImmutableArray(),
                TcpConnections = tcp ? connections.GetValueOrDefault(pid) : null,
                DownloadBps = valid && known ? b.Down / seconds : null,
                UploadBps = valid && known ? b.Up / seconds : null
            };
        }
        if (valid && sample.Ram is { } ram)
        {
            var updated = ram.Processes.Select(p =>
            {
                if (p.Key.CreatedFileTime is not long created) return p;
                var io = transfers.GetValueOrDefault(p.Key.Pid);
                if (io.First != 0 && io.First < created) return p;
                return p with { ReadBps = io.Down / seconds, WriteBps = io.Up / seconds };
            }).ToImmutableArray();
            sample = sample with { Ram = ram with { Processes = updated }, DiskTracing = true };
        }
        return sample with {
            NetworkSeconds = valid ? seconds : null,
            NetworkStatus = (error ?? (valid ? "TCP + UDP rates" : "Waiting for network rates")) +
                (tcp ? " · TCP established" : " · TCP table incomplete"),
            Network = rows.Values.Where(p => p.TcpConnections > 0 || p.DownloadBps > 0 || p.UploadBps > 0 || recent.ContainsKey(p.Info.Key) || p.Peers.Length > 0)
                .Select(p => p with { Engines = [], Dedicated = null, Shared = null }).ToImmutableArray(),
            Adapters = sample.Adapters.Select(a => a with { Processes = a.Processes.Select(p =>
            {
                var row = rows[p.Info.Key.Pid];
                return p with { Peers = row.Peers, DownloadBps = row.DownloadBps, UploadBps = row.UploadBps, TcpConnections = row.TcpConnections };
            }).ToImmutableArray() }).ToImmutableArray()
        };
    }
    public void Reset() { previous = 0; traffic.Drain(); disk.Drain(); }
    private void OnExit(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        Interlocked.Exchange(ref session, null)?.Dispose();
    }
}
