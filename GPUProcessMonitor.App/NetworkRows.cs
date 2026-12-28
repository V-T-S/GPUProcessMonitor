using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.App;

internal sealed class NetworkRows
{
    private readonly HashSet<ProcessKey> open = [];
    private readonly Dictionary<int,IpTraffic> children = [];
    public IpTraffic? this[int i] => children.GetValueOrDefault(i);
    public bool Expanded(GpuProcess p) => open.Contains(p.Info.Key);
    public void Toggle(GpuProcess p)
    {
        if (!open.Remove(p.Info.Key) && !p.Peers.IsEmpty) open.Add(p.Info.Key);
    }

    public T[] Build<T>(T[] parents, Func<T,GpuProcess?> network)
    {
        children.Clear();
        if (open.Count == 0) return parents;
        var output = new List<T>(parents.Length);
        var seen = new HashSet<ProcessKey>();
        foreach (var row in parents)
        {
            output.Add(row);
            if (network(row) is not { } p || !Expanded(p)) continue;
            seen.Add(p.Info.Key);
            foreach (var ip in IpTraffic.Group(p))
            {
                children[output.Count] = ip;
                output.Add(row);
            }
        }
        open.IntersectWith(seen);
        return output.ToArray();
    }

    public void Paint(DataGridView grid, DataGridViewCellPaintingEventArgs e, GpuProcess? p, int height)
    {
        if (p == null || e.Graphics == null || p.Peers.IsEmpty && !Expanded(p)) return;
        var rect = new Rectangle(e.CellBounds.Left, e.CellBounds.Top, grid.LogicalToDeviceUnits(20), height);
        TextRenderer.DrawText(e.Graphics, Expanded(p) ? "−" : "+", grid.Font, rect, Theme.Mint,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    public static string Summary(GpuProcess? p) => p == null || p.Peers.IsEmpty ? "—" :
        string.Join("   |   ", IpTraffic.Group(p).Select(i => i.Label));
    public static string Tip(GpuProcess p) => "Click + to expand   •   Possible domains from the Windows DNS cache\n" +
        string.Join("\n", IpTraffic.Group(p).Select(i => i.Label));
}
