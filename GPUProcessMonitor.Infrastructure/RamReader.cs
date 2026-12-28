using System.Diagnostics;
using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

internal sealed class RamReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public long Total, Available, Page, FreePage, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref Status status);

    [DllImport("kernel32")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private Dictionary<ProcessKey,(long Kernel,long User)> previous = [];
    private long lastIdle, lastTotal;
    public double? Cpu { get; private set; }
    public void Reset() { previous.Clear(); lastTotal = 0; Cpu = null; }

    public SystemRam Read(ProcessCatalog catalog)
    {
        var status = new Status { Length = (uint)Marshal.SizeOf<Status>() };
        if (!GlobalMemoryStatusEx(ref status)) throw new System.ComponentModel.Win32Exception();
        long elapsed = 0;
        Cpu = null;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (lastTotal > 0 && total > lastTotal)
            {
                elapsed = total - lastTotal;
                Cpu = Math.Clamp(100d * (elapsed - (idle - lastIdle)) / elapsed, 0, 100);
            }
            lastTotal = total;
            lastIdle = idle;
        }
        else Reset();
        List<RamProcess> rows = [];
        long before = DateTime.UtcNow.ToFileTimeUtc();
        foreach (var process in Process.GetProcesses())
        using (process)
        {
            if (process.Id == 0) continue;
            try
            {
                var info = catalog.Resolve(process.Id, before);
                if (info == null) continue;
                double? cpu = null, kernelCpu = null, userCpu = null;
                if (elapsed > 0 && catalog.CpuTimes.TryGetValue(info.Key, out var ticks)
                    && previous.TryGetValue(info.Key, out var prior) && ticks.Kernel >= prior.Kernel && ticks.User >= prior.User)
                {
                    kernelCpu = Math.Clamp(100d * (ticks.Kernel - prior.Kernel) / elapsed, 0, 100);
                    userCpu = Math.Clamp(100d * (ticks.User - prior.User) / elapsed, 0, 100);
                    cpu = Math.Min(100, kernelCpu.Value + userCpu.Value);
                }
                rows.Add(new(info.Key, info.Path == null ? process.ProcessName : info.Name, process.WorkingSet64, info.Path)
                {
                    Cpu = cpu, KernelCpu = kernelCpu, UserCpu = userCpu, Threads = process.Threads.Count, Handles = process.HandleCount
                });
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        previous = new(catalog.CpuTimes);
        return new(status.Total, status.Available, [.. rows]);
    }
}
