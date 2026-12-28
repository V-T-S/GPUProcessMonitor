using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;

namespace GPUProcessMonitor.App;

internal sealed class DefenderHistory
{
    private sealed record Report(string Status, HashSet<string> Files);
    private volatile Report report = new("Defender history pending", []);
    private Task? reading;
    private long next;
    public string Status => report.Status;
    public IReadOnlySet<string> Files => report.Files;

    public void Refresh()
    {
        if (Environment.TickCount64 < next || reading is { IsCompleted: false }) return;
        next = Environment.TickCount64 + 60000;
        reading = Task.Run(() =>
        {
            try
            {
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var query = new EventLogQuery(@"Microsoft-Windows-Windows Defender/Operational",
                    PathType.LogName, "*[System[EventID=1116 and TimeCreated[timediff(@SystemTime)<=604800000]]]")
                    { ReverseDirection = true };
                using var reader = new EventLogReader(query);
                for (int i = 0; i < 256; ++i)
                {
                    using var item = reader.ReadEvent();
                    if (item == null) break;
                    foreach (var field in XDocument.Parse(item.ToXml()).Descendants()
                        .Where(x => x.Name.LocalName == "Data" && (string?)x.Attribute("Name") == "Path"))
                        foreach (var part in field.Value.Split(';', StringSplitOptions.TrimEntries))
                        {
                            var path = part.StartsWith("file:_", StringComparison.OrdinalIgnoreCase) ? part[6..] : part;
                            if (Path.IsPathFullyQualified(path)) files.Add(path);
                        }
                }
                report = new("Defender history checked · last 7 days, up to 256 detection events", files);
            }
            catch (Exception) { report = new("Defender history unavailable · heuristics only", []); }
        });
    }
}
