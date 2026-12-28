using System.Diagnostics;
using System.Text.Json;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.App;

internal static class Diagnostics
{
    public static int Run(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[2], out int count) || count is < 1 or > 86400 ||
            !int.TryParse(args[3], out int delay) || delay is < 20 or > 30000) return 2;
        try
        {
            using var output = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write);
            using var process = Process.GetCurrentProcess();
            using var collector = new WindowsCollector();
            collector.Sample(default);
            Thread.Sleep(delay);
            var last = collector.Sample(default);
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            var startCpu = process.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            var durations = new double[count];
            int errors = 0, measured = 0;
            var peak = new Dictionary<GPUProcessMonitor.Core.ProcessKey,double>();
            double maxNetwork = 0;
            var privateStart = process.PrivateMemorySize64;
            for (int i = 0; i < count; ++i)
            {
                var wait = TimeSpan.FromMilliseconds((long)(i + 1) * delay) - wall.Elapsed;
                if (wait.TotalMilliseconds > 0) Thread.Sleep(wait);
                var start = Stopwatch.GetTimestamp();
                last = collector.Sample(default);
                durations[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                maxNetwork = Math.Max(maxNetwork, last.Network.Sum(p => (p.DownloadBps ?? 0) + (p.UploadBps ?? 0)));
                if (last.Ram != null)
                    foreach (var p in last.Ram.Processes)
                        if (p.WriteBps is > 0) peak[p.Key] = Math.Max(peak.GetValueOrDefault(p.Key), p.WriteBps.Value);
                if (last.Diagnostics.Length != 0) ++errors;
                if (last.Adapters.Any(a => a.Utilization.HasValue)) ++measured;
            }
            wall.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            process.Refresh();
            var cpu = process.TotalProcessorTime - startCpu;
            Array.Sort(durations);
            JsonSerializer.Serialize(output, new
            {
                timestamp = last.Timestamp, count, intervalMs = delay, measured, errors,
                meanMs = durations.Average(), p95Ms = durations[(int)Math.Ceiling(count * .95) - 1],
                maxMs = durations[^1], wallSeconds = wall.Elapsed.TotalSeconds,
                cpuSeconds = cpu.TotalSeconds, percentOfOneCore = 100 * cpu.TotalSeconds / wall.Elapsed.TotalSeconds,
                allocatedBytesPerSample = allocated / count, privateStart, privateEnd = process.PrivateMemorySize64,
                workingSet = process.WorkingSet64, last.Diagnostics,
                last.Cpu, last.DiskRead, last.DiskWrite, last.DiskTracing, last.NetworkStatus, maxNetwork,
                peakDiskWrites = peak.OrderByDescending(p => p.Value).Take(12).Select(p => new { p.Key.Pid, Bps = p.Value }),
                lastAdapters = last.Adapters.Select(a => new
                {
                    a.Device.Name, id = a.Device.Id.ToString(), a.Utilization, a.Dedicated, a.Shared,
                    engines = a.Engines.Length, processes = a.Processes.Length,
                    verified = a.Processes.Count(p => p.Info.Key.Verified)
                })
            }, new JsonSerializerOptions { WriteIndented = true });
            return measured == 0 ? 3 : 0;
        }
        catch (Exception) { return 1; }
    }
}
