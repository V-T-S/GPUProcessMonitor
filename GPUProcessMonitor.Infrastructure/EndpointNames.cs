using System.Diagnostics;
using System.Net;

namespace GPUProcessMonitor.Infrastructure;

// Only consult the existing resolver cache. No reverse queries or packet inspection.
public sealed class EndpointNames
{
    private volatile Dictionary<string,string> names = [];
    private Task? reading;
    private long next;
    public string? Lookup(string ip) => names.GetValueOrDefault(ip);

    public void Refresh()
    {
        if (Environment.TickCount64 < next || reading is { IsCompleted: false }) return;
        next = Environment.TickCount64 + 15000;
        reading = Task.Run(async () =>
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                    "ipconfig.exe"), "/displaydns") { CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardOutput = true })!;
                using var timeout = new CancellationTokenSource(5000);
                var text = await p.StandardOutput.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);
                names = Parse(text);
            }
            catch (Exception) { names = []; }
        });
    }

    public static Dictionary<string,string> Parse(string text)
    {
        var result = new Dictionary<string,HashSet<string>>();
        string prior = "", host = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("--------", StringComparison.Ordinal))
                host = Uri.CheckHostName(prior) == UriHostNameType.Dns ? prior : "";
            int colon = line.IndexOf(':');
            if (host.Length > 0 && colon > 0 && (line.StartsWith("A ") || line.StartsWith("AAAA ")))
            {
                var value = line[(colon + 1)..].Trim();
                if (IPAddress.TryParse(value, out var ip) && (value.Contains('.') || value.Contains(':')))
                {
                    string key = ip.ToString();
                    if (!result.TryGetValue(key,out var set)) result[key] = set = new(StringComparer.OrdinalIgnoreCase);
                    if (set.Count < 8) set.Add(host);
                }
            }
            prior = line;
        }
        return result.ToDictionary(pair => pair.Key, pair => string.Join(", ", pair.Value.Order()));
    }
}
