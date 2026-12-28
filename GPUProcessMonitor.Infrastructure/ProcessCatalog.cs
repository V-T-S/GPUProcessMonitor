using System.ComponentModel;

using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;
using Microsoft.Win32.SafeHandles;

namespace GPUProcessMonitor.Infrastructure;

internal sealed class ProcessCatalog
{
    [DllImport("kernel32", SetLastError = true)]
    internal static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true)]
    internal static extern bool GetProcessTimes(SafeProcessHandle process, out long created,
        out long exited, out long kernel, out long user);
    [DllImport("kernel32", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    private static extern bool ImageName(SafeProcessHandle process, int flags, [Out] char[] name, ref int size);

    private Dictionary<int, ProcessInfo> previous = [], current = [];
    private readonly char[] buffer = new char[32768];

    private Dictionary<int, string>? names;
    internal readonly Dictionary<ProcessKey,(long Kernel,long User)> CpuTimes = [];

    public void Begin()
    {
        (previous, current) = (current, previous);
        current.Clear();
        CpuTimes.Clear();
        names = null;
    }

    public ProcessInfo? Resolve(int pid, long at)
    {
        using var handle = OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out long exit, out long kernel, out long user))
        {
            if (pid > 0 && Marshal.GetLastWin32Error() == 87) return null;
            // One shared list per sample avoids enumerating the system once per inaccessible PID.
            if (names == null)
            {
                names = [];
                try { foreach (var entry in ProcessList.Read()) names[entry.Id] = entry.Name; }
                catch (Win32Exception) { }
            }
            return new(new(pid, null), names.TryGetValue(pid, out var name) ? name : $"PID {pid}", null);
        }
        if (exit != 0 || created > at) return null;
        CpuTimes[new(pid, created)] = (kernel, user);
        if (current.TryGetValue(pid, out var known) && known.Key.CreatedFileTime == created) return known;
        if (previous.TryGetValue(pid, out var cached) && cached.Key.CreatedFileTime == created)
            return current[pid] = cached;
        int size = buffer.Length;
        string? path = ImageName(handle, 0, buffer, ref size) ? new(buffer, 0, size) : null;
        return current[pid] = new(new(pid, created), Path.GetFileName(path) ?? $"PID {pid}", path);
    }
}
