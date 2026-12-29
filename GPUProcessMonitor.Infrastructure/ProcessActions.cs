using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public static class ProcessActions
{
    [DllImport("kernel32", SetLastError = true)] private static extern bool IsProcessCritical(SafeProcessHandle handle, out bool critical);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetPriorityClass(SafeProcessHandle handle, uint priority);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateProcess(SafeProcessHandle handle, uint code);

    public static bool Allowed(ProcessKey key) => key.Verified && key.Pid > 4 && key.Pid != Environment.ProcessId;

    private static SafeProcessHandle Acquire(int pid, uint access, out long created)
    {
        if (pid <= 4 || pid == Environment.ProcessId) throw new InvalidOperationException("Protected process.");
        var h = ProcessCatalog.OpenProcess(0x1000 | access, false, pid);
        try
        {
            if (h.IsInvalid || !ProcessCatalog.GetProcessTimes(h, out created, out long exit, out _, out _) ||
                !IsProcessCritical(h, out var critical)) throw new Win32Exception();
            if (critical || exit != 0) throw new InvalidOperationException("Critical process or process already exited.");
            return h;
        }
        catch { h.Dispose(); throw; }
    }

    private static SafeProcessHandle Verify(ProcessKey key, uint access)
    {
        if (!Allowed(key)) throw new InvalidOperationException("Protected process or missing creation time.");
        var h = Acquire(key.Pid, access, out long created);
        if (created == key.CreatedFileTime) return h;
        h.Dispose();
        throw new InvalidOperationException("The selected process has exited and its PID was reused.");
    }

    public static void Check(ProcessKey key) { using var h = Verify(key, 0); }

    public static void Priority(ProcessKey key, ProcessPriorityClass priority)
    {
        if (!Enum.IsDefined(priority) || priority == ProcessPriorityClass.RealTime)
            throw new ArgumentOutOfRangeException(nameof(priority));
        using var h = Verify(key, 0x200);
        if (!SetPriorityClass(h, (uint)priority)) throw new Win32Exception();
    }

    public static void End(ProcessKey key, bool tree)
    {
        using var root = Verify(key, 1);
        List<SafeProcessHandle> children = [];
        try
        {
            if (tree) CollectChildren(key, children);
            // Preflight all handles first. A re-used PID can never redirect termination.
            if (!TerminateProcess(root, 1)) throw new Win32Exception();
            var errors = new List<Exception>();
            foreach (var child in children)
                if (!TerminateProcess(child, 1)) errors.Add(new Win32Exception());
            if (errors.Count > 0) throw new AggregateException("Some descendants exited or could not be ended.", errors);
        }
        finally { foreach (var h in children) h.Dispose(); }
    }

    private static void CollectChildren(ProcessKey root, List<SafeProcessHandle> handles)
    {
        long before = DateTime.UtcNow.ToFileTimeUtc();
        var links = new Dictionary<int, List<int>>();
        foreach (var (id, parent, _) in ProcessList.Read())
        {
            if (!links.TryGetValue(parent, out var list)) links[parent] = list = [];
            list.Add(id);
        }
        Queue<ProcessKey> queue = new();
        HashSet<int> visited = [root.Pid];
        queue.Enqueue(root);
        while (queue.TryDequeue(out var parent))
        {
            if (!links.TryGetValue(parent.Pid, out var list)) continue;
            foreach (var id in list)
            {
                if (!visited.Add(id)) continue;
                var h = Acquire(id, 1, out long created);
                // Older than its supposed parent: Windows reused the parent's number, so this is no child and stays untouched.
                if (created < parent.CreatedFileTime) { h.Dispose(); continue; }
                handles.Add(h);
                if (created > before)
                    throw new InvalidOperationException("Process tree changed. Refresh and try again.");
                queue.Enqueue(new(id, created));
            }
        }
    }
}
