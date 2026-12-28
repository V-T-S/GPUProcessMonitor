using System.Globalization;
using System.IO.Compression;
using System.Text;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public readonly record struct Destination(ProcessKey Process, string Name, string Ip, string Dns);
public readonly record struct Transfer(long Down, long Up)
{
    public static Transfer operator +(Transfer a, Transfer b) => new(checked(a.Down + b.Down), checked(a.Up + b.Up));
}

public sealed class MapSlice(DateTimeOffset start, DateTimeOffset end)
{
    public DateTimeOffset Start { get; } = start;
    public DateTimeOffset End { get; } = end;
    public readonly Dictionary<Destination, Transfer> Bytes = [];
    public double ObservedSeconds { get; internal set; }
    public int Missing { get; internal set; }
    public DateTimeOffset? First { get; internal set; }
    public DateTimeOffset? Last { get; internal set; }
    internal void Add(Destination key, Transfer bytes) => Bytes[key] = Bytes.GetValueOrDefault(key) + bytes;
}

public sealed record MapPeriod(MapSlice Total, MapSlice[] Frames, int DamagedBlocks);

// One writer per local profile. Independent compressed blocks survive a truncated final write.
// All timestamps are UTC. Assign each measured delta to the sample end, never integrate rates.
public sealed class MapArchive : IDisposable
{
    public static string Folder => Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root, "MapHistory");
    private readonly string directory;
    private readonly object gate = new();
    private readonly MemoryStream block = new();
    private readonly BinaryWriter writer;
    private FileStream? lease;
    private string? hour;
    private long firstMs, lastMs;
    private bool closed;
    private long retry;
    private readonly string session = Guid.NewGuid().ToString("N");
    public volatile string? Error;
    private volatile bool enabled;
    public bool Enabled
    {
        get => enabled;
        set
        {
            lock (gate)
            {
                enabled = value;
                if (value || lease == null) return;
                try { Flush(); }
                catch (Exception ex) { Error = "Map history: " + ex.Message; }
                finally { lease.Dispose(); lease = null; }
            }
        }
    }
    public MapArchive(string directory, bool enabled = true)
    {
        this.directory = directory;
        Enabled = enabled;
        writer = new BinaryWriter(block,Encoding.UTF8,true);
    }

    private static string Hour(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMddHH",CultureInfo.InvariantCulture);
    private string Filename => Path.Combine(directory,$"{hour}-{session}.maplog");
    private void Flush()
    {
        if (block.Length == 0) return;
        using var packed = new MemoryStream();
        block.Position = 0;
        using (var zip = new GZipStream(packed,CompressionLevel.Fastest,true)) block.CopyTo(zip);
        using var file = new FileStream(Filename,FileMode.Append,FileAccess.Write,FileShare.Read);
        using var output = new BinaryWriter(file);
        output.Write((int)packed.Length);
        output.Write(packed.GetBuffer(),0,(int)packed.Length);
        output.Flush();
        block.SetLength(0);
        block.Position = 0;
    }

    public void Record(Snapshot sample)
    {
        if (!Enabled || Environment.TickCount64 < retry || sample.NetworkSeconds is not > 0) return;
        lock (gate)
        {
            if (closed || !Enabled) return;
            try
            {
                if (lease == null)
                {
                    Directory.CreateDirectory(directory);
                    lease = new FileStream(Path.Combine(directory,"writer.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read);
                }
                string bucket = Hour(sample.Timestamp);
                if (bucket != hour)
                {
                    Flush();
                    hour = bucket;
                    var cutoff = Hour(sample.Timestamp.AddDays(-7));
                    foreach (string file in Directory.EnumerateFiles(directory,"*.maplog"))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (name.Length == 43 && name[10] == '-' && Guid.TryParseExact(name[11..],"N",out _) &&
                            long.TryParse(name[..10],out _) && string.CompareOrdinal(name[..10],cutoff) < 0)
                            File.Delete(file);
                    }
                }
                long ms = sample.Timestamp.ToUnixTimeMilliseconds();
                if (ms <= lastMs) return;
                if (block.Length == 0) firstMs = ms;
                lastMs = ms;
                writer.Write(ms);
                writer.Write(Math.Min(sample.NetworkSeconds.Value,35));
                int missing = 0;
                foreach (var p in sample.Network)
                foreach (var peer in p.Peers)
                {
                    if (!p.Info.Key.Verified || peer.ReceivedBytes is not long down || peer.SentBytes is not long up)
                    {
                        missing++;
                        continue;
                    }
                    if (down == 0 && up == 0) continue;
                    writer.Write(true);
                    writer.Write(p.Info.Key.Pid);
                    writer.Write(p.Info.Key.CreatedFileTime!.Value);
                    writer.Write(p.Info.Name);
                    writer.Write(peer.Ip);
                    writer.Write(peer.DnsCandidates ?? "");
                    writer.Write(down);
                    writer.Write(up);
                }
                writer.Write(false);
                writer.Write(missing);
                if (ms-firstMs >= 15000 || block.Length > 262144) Flush();
                Error = null;
            }
            catch (Exception ex)
            {
                Error = "Map history: " + ex.Message;
                retry = Environment.TickCount64 + 15000;
                block.SetLength(0);
                block.Position = 0;
                hour = null;
            }
        }
    }

    public MapPeriod Read(DateTimeOffset end, int hours, CancellationToken token = default)
    {
        int seconds = hours switch { 1 => 10, 24 => 300, 168 => 1800, _ => throw new ArgumentOutOfRangeException(nameof(hours)) };
        var start = end.AddHours(-hours);
        var total = new MapSlice(start,end);
        var frames = Enumerable.Range(0,hours*3600/seconds).Select(i =>
            new MapSlice(start.AddSeconds(i*seconds), start.AddSeconds((i+1)*seconds))).ToArray();
        int damaged = 0;
        (string Path,long Length)[] files;
        byte[] pending;
        lock (gate)
        {
            pending = block.ToArray();
            files = Directory.Exists(directory) ? Directory.EnumerateFiles(directory,"*.maplog")
                .Where(p => Path.GetFileName(p).Length >= 10 && string.CompareOrdinal(Path.GetFileName(p)[..10],Hour(start)) >= 0)
                .Order().Select(p => (p,new FileInfo(p).Length)).ToArray() : [];
        }
        void Decode(byte[] raw)
        {
            using var stream = new MemoryStream(raw);
            using var input = new BinaryReader(stream);
            while (stream.Position < stream.Length)
            {
                token.ThrowIfCancellationRequested();
                var stamp = DateTimeOffset.FromUnixTimeMilliseconds(input.ReadInt64());
                double duration = input.ReadDouble();
                int index = (int)Math.Floor((stamp-start).TotalSeconds/seconds);
                MapSlice? frame = stamp < start || stamp > end ? null : frames[Math.Min(index,frames.Length-1)];
                while (input.ReadBoolean())
                {
                    var key = new Destination(new(input.ReadInt32(),input.ReadInt64()),input.ReadString(),input.ReadString(),input.ReadString());
                    var value = new Transfer(input.ReadInt64(),input.ReadInt64());
                    if (frame == null) continue;
                    frame.Add(key,value);
                    total.Add(key,value);
                }
                int missing = input.ReadInt32();
                if (frame == null) continue;
                foreach (var slice in new[] { total,frame })
                {
                    slice.ObservedSeconds += duration;
                    slice.Missing += missing;
                    if (slice.First == null || stamp < slice.First) slice.First = stamp;
                    if (slice.Last == null || stamp > slice.Last) slice.Last = stamp;
                }
            }
        }
        var unzipBuffer = new byte[16384];
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(file.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
                using var input = new BinaryReader(stream);
                while (stream.Position < file.Length)
                {
                    int length = input.ReadInt32();
                    if (length <= 0 || length > 32*1024*1024 || length > file.Length-stream.Position) throw new InvalidDataException();
                    using var zip = new GZipStream(new MemoryStream(input.ReadBytes(length)),CompressionMode.Decompress);
                    using var decoded = new MemoryStream();
                    var buffer = unzipBuffer;
                    int size;
                    while ((size = zip.Read(buffer)) > 0)
                    {
                        if (decoded.Length + size > 64*1024*1024) throw new InvalidDataException();
                        decoded.Write(buffer,0,size);
                    }
                    Decode(decoded.ToArray());
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException or FormatException)
            { damaged++; }
        }
        if (pending.Length > 0) Decode(pending);
        return new(total,frames,damaged);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            try { Flush(); }
            catch (Exception e) { Error = e.Message; }
            finally { lease?.Dispose(); writer.Dispose(); block.Dispose(); }
        }
    }
}

