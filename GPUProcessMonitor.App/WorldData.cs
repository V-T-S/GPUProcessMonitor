using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace GPUProcessMonitor.App;

internal sealed record Country(string Name, PointF Position);

internal sealed class WorldData
{
    public static readonly Lazy<Task<WorldData>> Shared = new(() => Task.Run(() => new WorldData()));
    private readonly record struct Block(UInt128 Start, UInt128 End, ushort Code);
    private readonly Dictionary<ushort,Country> labels = [];
    private readonly Block[] ipv4, ipv6;
    internal sealed record Shape(Country? Country, PointF[][] Rings, RectangleF Bounds)
    {
        public bool Contains(PointF point)
        {
            if (!Bounds.Contains(point)) return false;
            bool inside = false;
            foreach (var ring in Rings)
                for (int i = 1; i < ring.Length; i++)
                {
                    var a = ring[i-1];
                    var b = ring[i];
                    if ((a.Y > point.Y) != (b.Y > point.Y) &&
                        point.X < a.X + (point.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y))
                        inside = !inside;
                }
            return inside;
        }
    }
    public readonly Shape[] Shapes;
    public Country? At(PointF point) => Shapes.FirstOrDefault(s => s.Contains(point))?.Country;

    private WorldData()
    {
        using var stream = typeof(WorldData).Assembly.GetManifestResourceStream("GPUProcessMonitor.App.World.gz")!;
        using var reader = new BinaryReader(new GZipStream(stream, CompressionMode.Decompress));
        PointF Point() => new(reader.ReadSingle(), reader.ReadSingle());
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            ushort code = reader.ReadUInt16();
            labels[code] = new(Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())), Point());
        }
        Shapes = new Shape[reader.ReadInt32()];
        for (int i = 0; i < Shapes.Length; i++)
        {
            var country = labels.GetValueOrDefault(reader.ReadUInt16());
            var rings = new PointF[reader.ReadInt32()][];
            for (int j = 0; j < rings.Length; j++)
            {
                var points = rings[j] = new PointF[reader.ReadInt32()];
                for (int k = 0; k < points.Length; k++) points[k] = Point();
            }
            var outer = rings[0];
            Shapes[i] = new(country, rings, RectangleF.FromLTRB(outer.Min(p => p.X),outer.Min(p => p.Y),
                outer.Max(p => p.X),outer.Max(p => p.Y)));
        }
        Block[] Read(int width)
        {
            var result = new Block[reader.ReadInt32()];
            Span<byte> bytes = stackalloc byte[34];
            for (int i = 0; i < result.Length; i++)
            {
                reader.BaseStream.ReadExactly(bytes[..(2 * width + 2)]);
                result[i] = new(Number(bytes[..width]), Number(bytes.Slice(width,width)),
                    BinaryPrimitives.ReadUInt16LittleEndian(bytes[(2*width)..]));
            }
            return result;
        }
        ipv4 = Read(4);
        ipv6 = Read(16);
    }

    private static UInt128 Number(ReadOnlySpan<byte> b) => b.Length == 4 ?
        BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt128BigEndian(b);

    public Country? Locate(string address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast) return null;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 4 && (bytes[0] is 0 or 10 or >= 224 ||
            bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 169 && bytes[1] == 254 || bytes[0] == 100 && bytes[1] is >= 64 and <= 127)) return null;
        var blocks = bytes.Length == 4 ? ipv4 : ipv6;
        var n = Number(bytes);
        int lo = 0, hi = blocks.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            ref readonly var b = ref blocks[mid];
            if (n < b.Start) hi = mid - 1;
            else if (n > b.End) lo = mid + 1;
            else return labels.GetValueOrDefault(b.Code);
        }
        return null;
    }
}
