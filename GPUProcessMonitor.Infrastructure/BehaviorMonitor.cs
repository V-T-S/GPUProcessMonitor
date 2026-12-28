using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using System.Xml.Linq;
using GPUProcessMonitor.Core;
using Microsoft.Diagnostics.Tracing;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>Metadata-only, bounded local telemetry. Never attaches a debugger or reads process memory.</summary>
public sealed class BehaviorMonitor : IDisposable
{
    public static string Folder => Path.Combine(MonitorStorage.Root, "BehaviorLogs");
    private const int Capacity = 6000;
    private const int MaxPerSecond = 300;
    private readonly object gate = new();
    private readonly Queue<OperationEvent> events = new(), alerts = new();
    private readonly Channel<OperationEvent> journal = Channel.CreateBounded<OperationEvent>(2048);
    private readonly List<EventLogWatcher> watchers = [];
    private readonly ConcurrentDictionary<string,string> coverage = new();
    private readonly Dictionary<(int Pid, string Target), long> policySeen = [];
    private readonly Task writer;
    private volatile BehaviorOptions options;
    private volatile Dictionary<int,ProcessInfo> identities = new();
    private volatile string? journalError;
    private long dropped, alertCount, second, nextCpu;
    private readonly Dictionary<(OperationCategory, bool),int> budget = [];
    private int disposed;
    private readonly bool allowJournal;
    private readonly string folder;
    private HashSet<string> restricted = new(StringComparer.OrdinalIgnoreCase);
    public long AlertCount => Interlocked.Read(ref alertCount);
    public long Dropped => Interlocked.Read(ref dropped);
    public BehaviorOptions Options => options;
    public string Coverage => string.Join(Environment.NewLine, coverage.OrderBy(p => p.Key).Select(p => p.Value)) +
        $"\r\nRate/queue drops: {Dropped:N0}. Live buffer: {Capacity:N0} plus 1,000 retained alerts. " +
        (journalError ?? (options.Persist && allowJournal ? "Local journal enabled." : "Local journal disabled."));
    public BehaviorMonitor(BehaviorOptions options, bool persistent = true, string? directory = null)
    {
        this.options = options;
        restricted = options.IpPolicy();
        allowJournal = persistent;
        folder = directory ?? Folder;
        writer = Task.Run(WriteJournal);
        coverage["kernel"] = "Kernel ETW: awaiting elevated network/disk collector.";
        coverage["sysmon"] = "Sysmon: checking installed event channel.";
        coverage["security"] = "Security audit: checking access; audit policy determines events.";
        coverage["service"] = "Service Control Manager: checking event channel.";
        coverage["crypto"] = "CAPI2: checking event channel.";
    }

    public void Configure(BehaviorOptions value)
    {
        lock (gate)
        {
            options = value;
            restricted = value.IpPolicy();
            policySeen.Clear();
        }
    }

    public void Start()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        // Read existing providers only. Never install drivers or alter audit policy.
        Watch("sysmon", "Microsoft-Windows-Sysmon/Operational",
            "*[System[(EventID=1 or EventID=3 or EventID=5 or EventID=6 or EventID=7 or EventID=8 or EventID=9 or EventID=10 or EventID=11 or EventID=12 or EventID=13 or EventID=14 or EventID=22 or EventID=23 or EventID=25 or EventID=26)]]");
        Watch("security", "Security",
            "*[System[(EventID=4656 or EventID=4663 or EventID=4670 or EventID=4672 or EventID=4673 or EventID=4674 or EventID=4688 or EventID=4689 or EventID=4697 or EventID=5156 or EventID=5157 or EventID=5379)]]");
        Watch("service", "System", "*[System[Provider[@Name='Service Control Manager'] and (EventID=7036 or EventID=7040 or EventID=7045)]]");
        Watch("crypto", "Microsoft-Windows-CAPI2/Operational", "*[System]");
    }

    private void Watch(string key, string channel, string filter)
    {
        try
        {
            using var config = new EventLogConfiguration(channel);
            if (!config.IsEnabled) { coverage[key] = channel + ": disabled in Windows."; return; }
            var watcher = new EventLogWatcher(new EventLogQuery(channel, PathType.LogName, filter), null, false);
            watcher.EventRecordWritten += (_, e) =>
            {
                if (e.EventException != null) { coverage[key] = channel + ": event stream error."; return; }
                using var record = e.EventRecord;
                if (record == null || Volatile.Read(ref disposed) != 0) return;
                try { ObserveRecord(key, channel, record); }
                catch (Exception) { Interlocked.Increment(ref dropped); }
            };
            watchers.Add(watcher);
            watcher.Enabled = true;
            coverage[key] = channel + ": subscribed; enabled event types depend on Windows/provider configuration.";
        }
        catch (Exception ex) { coverage[key] = channel + ": unavailable (" + ex.GetType().Name + ")."; }
    }

    public void SetKernelStatus(string status) => coverage["kernel"] = "Kernel ETW: " + status;
    public void ObserveSnapshot(Snapshot sample)
    {
        var byPid = new Dictionary<int, ProcessInfo>();
        if (sample.Ram is { } ram)
            foreach (var p in ram.Processes) byPid[p.Key.Pid] = new(p.Key, p.Name, p.Path);
        foreach (var p in sample.Network.Concat(sample.Adapters.SelectMany(a => a.Processes))) byPid[p.Info.Key.Pid] = p.Info;
        identities = byPid;
        if (options.Enabled(OperationCategory.CpuSystem) && Environment.TickCount64 >= nextCpu && sample.Ram is { } system)
        {
            nextCpu = Environment.TickCount64 + 15000;
            foreach (var row in system.Processes.Where(p => p.Key.Pid > 4 && p.Key.Pid != Environment.ProcessId && p.Cpu.HasValue))
            {
                if (!Accept(OperationCategory.CpuSystem)) break;
                Publish(Identify(sample.Timestamp, row.Key.Pid, row.Name, OperationCategory.CpuSystem,
                    "Process counters", "CPU sample", $"CPU={row.Cpu:0.##}%; Kernel={row.KernelCpu:0.##}%; User={row.UserCpu:0.##}%; Threads={row.Threads}; Handles={row.Handles}; RAM={row.WorkingSet} bytes"));
            }
        }
        if (!options.Enabled(OperationCategory.Network)) return;
        foreach (var p in sample.Network)
            foreach (var peer in p.Peers)
            {
                if (!System.Net.IPAddress.TryParse(peer.Ip, out var ip)) continue;
                lock (gate)
                {
                    if (!restricted.Contains(ip.ToString())) continue;
                    var key = (p.Info.Key.Pid, ip.ToString());
                    long now = Environment.TickCount64;
                    if (policySeen.TryGetValue(key, out var previous) && now - previous < 60000) continue;
                    if (policySeen.Count >= 4096) policySeen.Clear();
                    policySeen[key] = now;
                }
                Publish(Identify(sample.Timestamp, p.Info.Key.Pid, p.Info.Name, OperationCategory.Network,
                    "Network snapshot", "Restricted destination", $"Protocol={peer.Protocol}; Remote={ip}; Port={peer.Port}") with
                    { Severity = "High", Reason = "Observed endpoint matches restricted-IP policy. This is not proof of malicious transfer." });
            }
    }

    private OperationEvent Identify(DateTimeOffset time, int pid, string? suppliedName, OperationCategory category,
        string source, string operation, string evidence, string? channel = null, long? id = null)
    {
        var map = identities;
        ProcessInfo? info = null;
        if (map.TryGetValue(pid, out var p) && p.Key.CreatedFileTime is long creation && time.UtcDateTime.ToFileTimeUtc() >= creation &&
            (suppliedName == null || p.Name.Equals(suppliedName, StringComparison.OrdinalIgnoreCase)))
            info = p;
        return new(Guid.NewGuid(), time, pid, info?.Key.CreatedFileTime,
            BehaviorRules.Metadata(suppliedName ?? info?.Name ?? (pid > 0 ? $"PID {pid}" : "System / unattributed")),
            category, BehaviorRules.Metadata(source), BehaviorRules.Metadata(operation), evidence, channel, id);
    }

    private bool Accept(OperationCategory category, bool audit = false)
    {
        if (Volatile.Read(ref disposed) != 0 || !options.Enabled(category)) return false;
        lock (gate)
        {
            long now = Environment.TickCount64 / 1000;
            if (now != second) { second = now; budget.Clear(); }
            var key = (category, audit);
            int count = budget.GetValueOrDefault(key);
            if (count < (audit ? 100 : MaxPerSecond / 5)) { budget[key] = count + 1; return true; }
            Interlocked.Increment(ref dropped);
            return false;
        }
    }
    private void Publish(OperationEvent e)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        // The program file makes it possible to end an ignore when that file changes.
        if (e.Alert && e.Path == null && e.Key.Verified && identities.TryGetValue(e.Pid, out var program) && program.Key == e.Key)
            e = e with { Path = BehaviorRules.ProgramPath(program.Path) };
        lock (gate)
        {
            events.Enqueue(e);
            if (events.Count > Capacity) events.Dequeue();
            if (e.Alert) { alerts.Enqueue(e); if (alerts.Count > 1000) alerts.Dequeue(); Interlocked.Increment(ref alertCount); }
        }
        if (allowJournal && options.Persist && !journal.Writer.TryWrite(e)) Interlocked.Increment(ref dropped);
    }
    public void RecordResponse(OperationEvent original, string result) =>
        Publish(new(Guid.NewGuid(), DateTimeOffset.UtcNow, original.Pid, original.CreatedFileTime, original.Process,
            original.Category, "Local protection", "Automatic Defender response",
            $"Related event={original.Id}; {BehaviorRules.Metadata(result)}"));

    public OperationEvent[] SnapshotEvents() { lock (gate) return alerts.Concat(events).DistinctBy(e => e.Id).OrderByDescending(e => e.Time).ToArray(); }

    /// <summary>Alerts published after the given alert count, oldest first. At most the retained 1,000.</summary>
    public OperationEvent[] AlertsAfter(long count)
    {
        lock (gate) return alerts.TakeLast((int)Math.Clamp(AlertCount - count, 0, alerts.Count)).ToArray();
    }

    public void ObserveKernel(TraceEvent e)
    {
        try
        {
            string name = e.EventName;
            string task = e.TaskName;
            OperationCategory c = task switch
            {
                "Process" or "Thread" => OperationCategory.ProcessThread,
                "VirtualAlloc" or "VirtualFree" or "VirtualMem" or "Memory" => OperationCategory.Memory,
                "Image" => OperationCategory.Module,
                "FileIO" or "FileIo" or "DiskIO" or "DiskIo" => OperationCategory.File,
                "Registry" => OperationCategory.Registry,
                "TcpIp" or "UdpIp" => OperationCategory.Network,
                "PerfInfo" => OperationCategory.CpuSystem,
                "Driver" => OperationCategory.Device,
                _ => OperationCategory.None
            };
            // Existing collectors retain byte rates. Do not duplicate every network packet event.
            if (c == OperationCategory.Network && !name.Contains("Connect", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("Disconnect", StringComparison.OrdinalIgnoreCase) && !name.Contains("Accept", StringComparison.OrdinalIgnoreCase)) return;
            if (c == OperationCategory.None || e.ProcessID <= 0 || e.ProcessID == Environment.ProcessId || !Accept(c)) return;
            string[] fields = ["ProcessID", "ThreadID", "ParentID", "ImageFileName", "FileName", "KeyName",
                "BaseAddress", "Base", "Address", "VirtualAddress", "RegionSize", "AllocSize", "Size", "Flags", "Status", "Protect", "Protection", "Type",
                "ImageBase", "ImageSize", "TransferSize", "daddr", "dport", "saddr", "sport"];
            List<string> evidence = [];
            foreach (string field in fields)
            {
                int index = Array.IndexOf(e.PayloadNames, field);
                if (index < 0) continue;
                var value = e.PayloadValue(index);
                if (value != null) evidence.Add(field + "=" + BehaviorRules.Metadata(Convert.ToString(value, CultureInfo.InvariantCulture)));
            }
            string? target = null;
            if (c is OperationCategory.File or OperationCategory.Registry)
                foreach (var field in new[] { "FileName", "KeyName" })
                {
                    int index = Array.IndexOf(e.PayloadNames, field);
                    if (index < 0) continue;
                    target = Convert.ToString(e.PayloadValue(index), CultureInfo.InvariantCulture);
                    if (!string.IsNullOrEmpty(target)) break;
                }
            var observed = Identify(new DateTimeOffset(e.TimeStamp), e.ProcessID, null, c, "Windows kernel ETW", name,
                string.Join("; ", evidence));
            Publish(BehaviorRules.Assess(observed, target, null, null, options));
        }
        catch (Exception) { Interlocked.Increment(ref dropped); }
    }

    private static string AuditOperation(string provider, int id) => (provider, id) switch
    {
        ("sysmon", 1) => "Process creation (1)", ("sysmon", 3) => "Network connection (3)",
        ("sysmon", 5) => "Process termination (5)", ("sysmon", 6) => "Driver load (6)",
        ("sysmon", 7) => "Image load (7)", ("sysmon", 8) => "Remote thread creation (8)",
        ("sysmon", 9) => "Raw device access (9)", ("sysmon", 10) => "Process handle access (10)",
        ("sysmon", 11) => "File creation (11)", ("sysmon", 12) => "Registry object operation (12)",
        ("sysmon", 13) => "Registry value set (13)", ("sysmon", 14) => "Registry rename (14)",
        ("sysmon", 22) => "DNS query (22)", ("sysmon", 23 or 26) => $"File deletion ({id})",
        ("sysmon", 25) => "Process tampering indicator (25)",
        ("security", 4656) => "Object handle requested (4656)", ("security", 4663) => "Audited object access (4663)",
        ("security", 4670) => "Object permissions changed (4670)", ("security", 4672) => "Special logon privileges (4672)",
        ("security", 4673 or 4674) => $"Privileged operation audit ({id})", ("security", 4688) => "Process creation (4688)",
        ("security", 4689) => "Process exit (4689)", ("security", 4697) => "Service installed (4697)",
        ("security", 5156) => "Firewall allowed connection (5156)", ("security", 5157) => "Firewall blocked connection (5157)",
        ("security", 5379) => "Credential Manager access audit (5379)",
        ("service", 7036) => "Service state change (7036)", ("service", 7040) => "Service start policy changed (7040)",
        ("service", 7045) => "Service installation (7045)", _ => $"Provider event {id}"
    };

    private void ObserveRecord(string key, string channel, EventRecord record)
    {
        int eventId = record.Id;
        var c = key switch
        {
            "sysmon" => eventId switch {
                1 or 5 or 25 => OperationCategory.ProcessThread, 3 or 22 => OperationCategory.Network,
                6 or 9 => OperationCategory.Device, 7 => OperationCategory.Module, 8 or 10 => OperationCategory.CrossProcess,
                11 or 23 or 26 => OperationCategory.File, 12 or 13 or 14 => OperationCategory.Registry, _ => OperationCategory.None },
            "security" => eventId switch {
                4688 or 4689 => OperationCategory.ProcessThread, 4672 or 4673 or 4674 or 5379 => OperationCategory.Privilege,
                4697 => OperationCategory.Service, 5156 or 5157 => OperationCategory.Network,
                4656 or 4663 or 4670 => OperationCategory.File, _ => OperationCategory.None },
            "service" => OperationCategory.Service, "crypto" => OperationCategory.Crypto, _ => OperationCategory.None
        };
        if (c == OperationCategory.None) return;
        var xml = XDocument.Parse(record.ToXml());
        // Allowlist metadata; NEVER persist Raw XML, command lines, message bodies, raw registry data or certificate secrets.
        HashSet<string> permitted = new(StringComparer.OrdinalIgnoreCase) {
            "ProcessId","SourceProcessId","TargetProcessId","NewProcessId","Image","SourceImage","TargetImage",
            "ParentProcessId","ProcessGuid","SourceProcessGuid","TargetProcessGuid","GrantedAccess","StartAddress",
            "ImageLoaded","TargetFilename","TargetObject","ObjectName","ObjectType","AccessMask","AccessList",
            "ClientProcessId","CountOfCredentialsReturned","ReadOperation","ReturnCode","Application","DestinationIp","DestinationAddress","DestinationPort","DestAddress","DestPort",
            "SourceIp","SourceAddress","SourcePort","Protocol","Direction","QueryName","ServiceName",
            "ServiceType","PrivilegeList","Status","param1","param2" };
        var data = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in xml.Descendants().Where(n => n.Name.LocalName == "Data"))
            if ((string?)d.Attribute("Name") is string name && permitted.Contains(name))
                data[name] = d.Value;
        string? Get(params string[] keys) => keys.Select(k => data.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        if (key == "security" && (eventId is 4656 or 4663 or 4670) && Get("ObjectType") == "Key") c = OperationCategory.Registry;
        if (!Accept(c, audit: true)) return;
        int pid = BehaviorRules.TryMask(Get("SourceProcessId","NewProcessId","ClientProcessId","ProcessId"), out uint p) && p <= int.MaxValue ? (int)p : 0;
        // The event emitter PID is not necessarily the subject. Do not assign system/service records to it.
        if (pid == Environment.ProcessId) return;
        string? image = Get("SourceImage","Image","Application");
        string? nameOnly = image == null ? null : Path.GetFileName(image.Replace('\\','/'));
        var e = Identify(record.TimeCreated is DateTime t ? new DateTimeOffset(t) : DateTimeOffset.UtcNow,
            pid, nameOnly, c, record.ProviderName ?? channel, AuditOperation(key, eventId),
            string.Join("; ", data.Select(x => x.Key + "=" + BehaviorRules.Metadata(x.Value))), channel, record.RecordId);
        e = BehaviorRules.Assess(e, Get("TargetImage","TargetFilename","TargetObject","ObjectName"), Get("GrantedAccess"), Get("DestinationIp","DestinationAddress","DestAddress"), options);
        if (key == "security" && eventId == 5379 &&
            BehaviorRules.TryMask(Get("CountOfCredentialsReturned"), out uint returned) && returned > 0)
            e = e with { Severity = "Review", Reason = "Windows reported credentials returned by Credential Manager. This may be authorized; no credential values were collected." };
        if (key == "sysmon" && eventId is 8 or 25)
            e = e with { Severity = "Review", Reason = "Sysmon reported a remote thread or process tampering indicator. Investigate the owner and intended operation." };
        if (key == "security" && eventId == 5157)
            e = e with { Severity = "Review", Reason = "Windows Filtering Platform reported a blocked connection; review the existing firewall policy." };
        if (e.Alert) e = e with { Path = BehaviorRules.ProgramPath(image) };
        Publish(e);
    }

    private async Task WriteJournal()
    {
        if (!allowJournal) return;
        FileStream? owner = null;
        StreamWriter? output = null;
        try
        {
            string file = Path.Combine(folder, "events.jsonl");
            long size = 0;
            while (await journal.Reader.WaitToReadAsync())
            {
                while (journal.Reader.TryRead(out var e))
                {
                    if (owner == null)
                    {
                        Directory.CreateDirectory(folder);
                        owner = new FileStream(Path.Combine(folder, "writer.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                    }
                    if (output == null)
                    {
                        size = File.Exists(file) ? new FileInfo(file).Length : 0;
                        if (size >= 16 * 1024 * 1024)
                        {
                            for (int i = 2; i >= 0; i--)
                            {
                                string old = i == 0 ? file : file + "." + i;
                                if (File.Exists(old)) File.Move(old, file + "." + (i + 1), true);
                            }
                            size = 0;
                        }
                        output = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete));
                    }
                    string line = JsonSerializer.Serialize(e);
                    await output.WriteLineAsync(line);
                    size += System.Text.Encoding.UTF8.GetByteCount(line) + 2;
                    if (size >= 16 * 1024 * 1024) { await output.DisposeAsync(); output = null; }
                }
                if (output != null) await output.FlushAsync();
            }
        }
        catch (Exception ex) { journalError = "Journal unavailable: " + ex.GetType().Name; journal.Writer.TryComplete(); }
        finally { output?.Dispose(); owner?.Dispose(); }
    }
    public OperationEvent[] ReadHistory()
    {
        Queue<OperationEvent> result = [];
        for (int i = 3; i >= 0; i--)
        {
            string path = Path.Combine(folder, "events.jsonl" + (i == 0 ? "" : "." + i));
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is string line)
                {
                    try { if (JsonSerializer.Deserialize<OperationEvent>(line) is { } item) { result.Enqueue(item); if (result.Count > 30000) result.Dequeue(); } }
                    catch (JsonException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result.Concat(SnapshotEvents()).DistinctBy(e => e.Id).OrderByDescending(e => e.Time).Take(30000).ToArray();
    }

    public static string VerifyOriginal(OperationEvent e)
    {
        if (e.RecordId is not long id || id < 1 || e.RecordChannel is not ("Microsoft-Windows-Sysmon/Operational" or "Security" or "System" or "Microsoft-Windows-CAPI2/Operational"))
            return "No locally queryable original event record.";
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(e.RecordChannel, PathType.LogName,
                $"*[System[EventRecordID={id.ToString(CultureInfo.InvariantCulture)}]]"));
            using var record = reader.ReadEvent();
            if (record == null || record.ProviderName != e.Source || record.TimeCreated is not DateTime time ||
                Math.Abs((new DateTimeOffset(time) - e.Time).TotalSeconds) > 1)
                return "Original record no longer available or does not match the captured record.";
            return $"Verified original Windows record: {e.RecordChannel} / {id}\r\nProvider: {record.ProviderName}\r\nEvent ID: {record.Id}\r\nTimestamp: {time:O}\r\nLevel: {record.LevelDisplayName}\r\nUse Event Viewer for the authorized source record. No raw payload is copied.";
        }
        catch (Exception ex) { return "Original event unavailable: " + ex.GetType().Name; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var w in watchers) { try { w.Dispose(); } catch (Exception) { } }
        watchers.Clear();
        journal.Writer.TryComplete();
        try { writer.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
    }
}
