using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

/// <param name="User">The account of the program, so that nobody is told about programs of another user.</param>
public sealed record BlockedEvent(BlockedConnection Connection, string? User);

/// <summary>Listens to the Windows Filtering Platform for outgoing connections it stopped. Needs administrator rights and changes nothing.</summary>
public sealed unsafe class BlockedWatch : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Callback(nint context, byte* data);
    [StructLayout(LayoutKind.Sequential)] private struct Subscription { public nint Template; public uint Flags; public Guid Session; }
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmEngineOpen0(string? server, uint service, nint identity, nint session, out nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(nint engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineGetOption0(nint engine, int option, out nint value);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref nint memory);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventSubscribe1(nint engine, in Subscription subscription, Callback callback, nint context, out nint handle);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmNetEventUnsubscribe0(nint engine, nint handle);

    private readonly Callback keep;
    private readonly Action<BlockedEvent> found;
    private nint engine, handle;

    public BlockedWatch(Action<BlockedEvent> found)
    {
        this.found = found;
        keep = Receive;
        Check(FwpmEngineOpen0(null, 10, 0, 0, out engine));
        try
        {
            Check(FwpmEngineGetOption0(engine, 0, out nint value));
            bool collects = Marshal.ReadInt32(value) != 3 || Marshal.ReadInt32(value, 8) != 0;
            FwpmFreeMemory0(ref value);
            if (!collects) throw new InvalidOperationException("Windows does not collect network events on this PC.");
            Check(FwpmNetEventSubscribe1(engine, new Subscription(), keep, 0, out handle));
        }
        catch { Dispose(); throw; }
    }

    private static void Check(uint error) { if (error != 0) throw new Win32Exception((int)error); }

    private void Receive(nint context, byte* data)
    {
        // An exception must not reach Windows.
        try { if (Read(data) is { } item) found(item); } catch (Exception) { }
    }

    /// <summary>Reads FWPM_NET_EVENT2 (64-bit): the header, the kind at 104 and the details at 112.</summary>
    public static BlockedEvent? Read(byte* data)
    {
        const uint needed = 0x1 | 0x4 | 0x20;
        uint flags = *(uint*)(data + 8);
        if (*(int*)(data + 104) != 3 || (flags & needed) != needed) return null;
        byte* drop = *(byte**)(data + 112);
        // Only an outgoing connection of a program: ALE connect for IPv4 and IPv6.
        if (drop == null || *(ushort*)(drop + 8) is not (48 or 50) || *(int*)(drop + 28) != 0) return null;
        int size = *(int*)(data + 64);
        byte* name = *(byte**)(data + 72);
        if (name == null || size is < 4 or > 65536) return null;
        string program = new string((char*)name, 0, size / 2).TrimEnd('\0');
        IPAddress address;
        if (*(int*)(data + 12) == 0)
        {
            uint four = *(uint*)(data + 36);
            address = new([(byte)(four >> 24), (byte)(four >> 16), (byte)(four >> 8), (byte)four]);
        }
        else address = new(new ReadOnlySpan<byte>(data + 36, 16));
        byte protocol = data[16];
        nint user = (flags & 0x40) != 0 ? *(nint*)(data + 80) : 0;
        return new(new(DateTimeOffset.FromFileTime(*(long*)data), program, address.ToString(), (flags & 0x10) != 0 ? *(ushort*)(data + 54) : 0,
            protocol switch { 6 => "TCP", 17 => "UDP", 1 => "ICMPv4", 58 => "ICMPv6", _ => "Protocol " + protocol }),
            user == 0 ? null : new SecurityIdentifier(user).Value);
    }

    public void Dispose()
    {
        if (handle != 0) FwpmNetEventUnsubscribe0(engine, handle);
        if (engine != 0) FwpmEngineClose0(engine);
        handle = engine = 0;
        GC.KeepAlive(keep);
    }
}
