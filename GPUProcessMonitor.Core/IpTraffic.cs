namespace GPUProcessMonitor.Core;

public sealed record IpTraffic(string Ip, string Names, string Protocols, double? Down, double? Up)
{
    public string Label => $"{Ip}  ·  {(Names.Length == 0 ? "DNS unknown" : Names)}";

    public static IpTraffic[] Group(GpuProcess? process)
    {
        if (process == null || process.Peers.IsEmpty) return [];
        static double? Total(IEnumerable<double?> values)
        {
            double total = 0;
            foreach (var n in values)
                if (n.HasValue) total += n.Value;
                else return null;
            return total;
        }
        return process.Peers.GroupBy(p => p.Ip, StringComparer.OrdinalIgnoreCase)
            .Select(g => new IpTraffic(g.Key,
                string.Join(", ", g.SelectMany(p => (p.DnsCandidates ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)),
                string.Join("/", g.Select(p => p.Protocol).Distinct().Order()),
                Total(g.Select(p => p.DownloadBps)), Total(g.Select(p => p.UploadBps))))
            .OrderByDescending(a => a.Down + a.Up).ThenBy(a => a.Ip).ToArray();
    }
}
