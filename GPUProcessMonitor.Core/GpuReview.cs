namespace GPUProcessMonitor.Core;

public record Finding(string Adapter, int Pid, string Name, double? Percent, string Reason);

public sealed class GpuReview
{
    private static readonly HashSet<string> Miners = new(StringComparer.OrdinalIgnoreCase)
        { "xmrig", "ethminer", "lolminer", "teamredminer", "nbminer", "phoenixminer", "gminer", "t-rex", "cpuminer" };
    public static string? Flag(string name,string? path,string signature)
    {
        var stem=Path.GetFileNameWithoutExtension(name);
        if(Miners.Contains(stem)) return "Suspicious - miner-like executable name";
        if(string.IsNullOrWhiteSpace(path)) return "Unidentified - path unavailable (protected or exited process possible)";
        if(stem.ToLowerInvariant() is "lsass" or "services" or "wininit" or "csrss" or "svchost" &&
           !string.Equals(Path.GetDirectoryName(path),Environment.SystemDirectory,StringComparison.OrdinalIgnoreCase) &&
           !string.Equals(Path.GetDirectoryName(path),Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),StringComparison.OrdinalIgnoreCase))
            return "Suspicious - system name outside Windows system directories";
        if(signature=="HashMismatch") return "Suspicious - signature hash mismatch";
        if(signature=="Valid") return null;
        if(signature=="NotSigned" && (path.Contains(@"\Temp\",StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\Downloads\",StringComparison.OrdinalIgnoreCase)))
            return "Suspicious - unsigned executable in Temp or Downloads";
        return "Unidentified - signature status " + signature;
    }

    private Dictionary<(AdapterId, ProcessKey), DateTimeOffset> active = [];
    private DateTimeOffset last;

    public Finding[] Check(Snapshot sample, int interval = 1000, IReadOnlySet<string>? detected = null)
    {
        var next = new Dictionary<(AdapterId, ProcessKey), DateTimeOffset>();
        List<Finding> results = [];
        foreach (var a in sample.Adapters)
        foreach (var p in a.Processes)
        {
            var k = (a.Device.Id, p.Info.Key);
            var path = p.Info.Path ?? "";
            var name = Path.GetFileNameWithoutExtension(p.Info.Name);
            List<string> reasons = [];
            if (path.Length > 0 && detected?.Contains(path) == true)
                reasons.Add("Prior Defender detection at this path (file may have changed)");
            if (Miners.Contains(name)) reasons.Add("Miner-like executable name");
            bool temp = path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase);
            if (temp && p.Utilization >= 25) reasons.Add("Elevated GPU usage from a temporary or downloads folder");
            if (p.Utilization > 0 && name.ToLowerInvariant() is "svchost" or "lsass" or "csrss" &&
                path.Length > 0 && !path.StartsWith(Environment.SystemDirectory + "\\", StringComparison.OrdinalIgnoreCase))
                reasons.Add("System process name outside System32");
            if (p.Info.Key.Verified && p.Engines.Any(e => e.Percent >= 75 &&
                (e.Engine.Type.Contains("Compute", StringComparison.OrdinalIgnoreCase) || e.Engine.Type == "3D")))
            {
                next[k] = sample.Timestamp >= last && (sample.Timestamp - last).TotalMilliseconds <= interval * 2.5
                    ? active.GetValueOrDefault(k, sample.Timestamp) : sample.Timestamp;
                if ((sample.Timestamp - next[k]).TotalSeconds >= 30)
                    reasons.Add("Sustained compute or 3D load ≥75% for 30s or longer");
            }
            if (reasons.Count > 0) results.Add(new(a.Device.Id.ToString(), p.Info.Key.Pid,
                p.Info.Name, p.Utilization, string.Join(" • ", reasons)));
        }
        if(sample.Ram is { } ram)
        {
            var seen=results.Select(r=>r.Pid).ToHashSet();
            foreach(var process in ram.Processes)
            {
                if(seen.Contains(process.Key.Pid)) continue;
                List<string> reasons=[];
                if(Miners.Contains(Path.GetFileNameWithoutExtension(process.Name))) reasons.Add("Miner-like executable name");
                if(process.Path is {Length:>0} file && detected?.Contains(file)==true)
                    reasons.Add("Prior Defender detection at this path (file may have changed)");
                if(reasons.Count>0) results.Add(new("System",process.Key.Pid,process.Name,null,string.Join(" / ",reasons)));
            }
        }
        last = sample.Timestamp;
        active = next;
        return results.ToArray();
    }
}



