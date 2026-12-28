using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed record MemoryRegion(ulong Base, ulong Size, uint State, uint Protection, uint Type)
{
    public bool WritableExecutable => (Protection & 0xff) is 0x40 or 0x80;
    public string Describe => $"0x{Base:X16}  {Size:N0} bytes  state=0x{State:X}  protect=0x{Protection:X}  type=0x{Type:X}" +
        (WritableExecutable ? "  | Review: writable/executable (may be legitimate JIT)" : "");
}
public sealed record MemoryRegionResult(string Status, MemoryRegion[] Regions);

public static class MemoryRegions
{
    // x64 layout of MEMORY_BASIC_INFORMATION. Query only: no PROCESS_VM_READ.
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public nuint BaseAddress, AllocationBase;
        public uint AllocationProtect, PartitionAndPadding;
        public nuint RegionSize;
        public uint State, Protect, Type;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(SafeProcessHandle process, nuint address, out BasicInfo info, nuint length);

    public static MemoryRegionResult Read(ProcessKey key, CancellationToken token = default)
    {
        if (!key.Verified || key.Pid <= 4) return new("Identity unavailable; no query performed.", []);
        using var h = ProcessCatalog.OpenProcess(0x0400 | 0x1000, false, key.Pid);
        if (h.IsInvalid || !ProcessCatalog.GetProcessTimes(h, out long created, out long exit, out _, out _) ||
            exit != 0 || created != key.CreatedFileTime)
            return new("Memory map unavailable or process lifetime changed.", []);
        List<MemoryRegion> regions = [];
        nuint address = 0;
        int queries = 0;
        while (queries++ < 32768 && regions.Count < 8192)
        {
            token.ThrowIfCancellationRequested();
            if (VirtualQueryEx(h, address, out var info, (nuint)Marshal.SizeOf<BasicInfo>()) == 0)
                return new(regions.Count == 0 ? "Memory map denied or unavailable." :
                    "Query ended at address-space boundary or unavailable region; snapshot is best effort.", regions.ToArray());
            if (info.RegionSize == 0 || info.BaseAddress + info.RegionSize <= address) break;
            if (info.State != 0x10000) // omit free address ranges
                regions.Add(new((ulong)info.BaseAddress, (ulong)info.RegionSize, info.State, info.Protect, info.Type));
            address = info.BaseAddress + info.RegionSize;
        }
        return new("Query bounded at 8,192 regions / 32,768 queries. Snapshot may be partial.", regions.ToArray());
    }
}
