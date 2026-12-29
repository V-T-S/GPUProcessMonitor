namespace GPUProcessMonitor.Core;

/// <summary>Repeats of one operation by one process lifetime, newest first.</summary>
public sealed record EventGroup(EventGroup.Identity Key, OperationEvent[] Events)
{
    public sealed record Identity(ProcessKey Process, string Name, OperationCategory Category, string Source,
        string Operation, string Severity, string? Reason);

    public OperationEvent Latest => Events[0];

    public static Identity KeyOf(OperationEvent e) => new(e.Key, e.Process, e.Category, e.Source, e.Operation, e.Severity, e.Reason);

    // Keeps the order of the newest event in every group.
    public static EventGroup[] Of(IEnumerable<OperationEvent> newestFirst) =>
        [.. newestFirst.GroupBy(KeyOf).Select(g => new EventGroup(g.Key, [.. g]))];

    private static readonly string[] Targets = ["Remote", "DestinationIp", "DestinationAddress", "DestAddress", "daddr", "TargetImage",
        "TargetFilename", "TargetObject", "ObjectName", "FileName", "KeyName", "ImageLoaded", "QueryName", "ServiceName"];

    /// <summary>What the operation was about, taken from the recorded evidence. For display only.</summary>
    /// <returns>The address on the other side, if the event names one that can be blocked.</returns>
    public static string? Address(OperationEvent e) => e.Category == OperationCategory.Network && System.Net.IPAddress.TryParse(Target(e), out var ip)
        && !System.Net.IPAddress.IsLoopback(ip) && !ip.Equals(System.Net.IPAddress.Any) && !ip.Equals(System.Net.IPAddress.IPv6Any) ? ip.ToString() : null;

    public static string? Target(OperationEvent e)
    {
        var fields = e.Evidence.Split("; ").Select(part => part.Split('=', 2)).Where(p => p.Length == 2 && p[1].Length > 0)
            .GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[1], StringComparer.OrdinalIgnoreCase);
        return Targets.Select(fields.GetValueOrDefault).FirstOrDefault(v => v != null);
    }
}
