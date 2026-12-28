using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

internal static unsafe class Adapters
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo { public uint Handle, Low, High, SourceCount, Present; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Enumeration { public uint Count; public AdapterInfo* Items; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Query { public uint Handle, Kind; public void* Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Segment { public long Video, SystemDedicated, Shared; }

    [DllImport("gdi32")] private static extern int D3DKMTEnumAdapters2(ref Enumeration info);
    [DllImport("gdi32")] private static extern int D3DKMTQueryAdapterInfo(ref Query query);
    [DllImport("gdi32")] private static extern int D3DKMTCloseAdapter(ref uint handle);

    private static bool Read(uint handle, uint kind, void* data, int size)
    {
        Query query = new() { Handle = handle, Kind = kind, Data = data, Size = (uint)size };
        return D3DKMTQueryAdapterInfo(ref query) == 0;
    }

    public static Device[] Discover()
    {
        Enumeration info = default;
        int status = D3DKMTEnumAdapters2(ref info);
        if (status != 0 || info.Count > 256) throw new InvalidOperationException($"D3DKMT count 0x{status:X8}");
        if (info.Count == 0) return [];
        var items = new AdapterInfo[info.Count];
        List<Device> result = [];
        fixed (AdapterInfo* first = items)
        {
            info.Items = first;
            try
            {
                status = D3DKMTEnumAdapters2(ref info);
                if (status != 0) throw new InvalidOperationException($"D3DKMT enumeration 0x{status:X8}");
                foreach (var item in items)
                    if (item.Handle != 0) Describe(item, result);
            }
            finally
            {
                foreach (ref var item in items.AsSpan())
                    if (item.Handle != 0) D3DKMTCloseAdapter(ref item.Handle);
            }
        }
        return result.ToArray();
    }

    private static void Describe(AdapterInfo item, List<Device> result)
    {
        uint h = item.Handle, type = 0, count = 1;
        if (Read(h, 15, &type, sizeof(uint)) && (type & 4) != 0) return; // software device
        char* registry = stackalloc char[260 * 4];
        string name = Read(h, 8, registry, 260 * 4 * sizeof(char))
            ? new string(registry, 0, 260).Split('\0')[0].Trim() : "";
        if (name.Equals("Microsoft Basic Render Driver", StringComparison.OrdinalIgnoreCase)) return;
        Segment size = default;
        bool known = Read(h, 3, &size, sizeof(Segment));
        if (!Read(h, 30, &count, sizeof(uint)) || count is 0 or > 64) count = 1;
        for (int i = 0; i < count; i++)
        {
            var id = new AdapterId(((ulong)item.High << 32) | item.Low, i);
            var label = name.Length == 0 ? $"Adapter {id}" : name;
            // Segment sizes describe the logical device. Do not assign them to each linked GPU.
            result.Add(new(id, count == 1 ? label : $"{label} · node {i}",
                known && count == 1 ? size.Video + size.SystemDedicated : null,
                known && count == 1 ? size.Shared : null));
        }
    }
}
