using System.Collections.Immutable;

namespace GPUProcessMonitor.Core;

public enum RuleSource { Local, Policy }
public enum RuleOwner { Monitor, FirewallControl, Windows, Policy }

/// <summary>One stored Windows Firewall rule. Read only: nothing here can change the firewall.</summary>
public sealed record FirewallRule(string Id, RuleSource Source, string Raw)
{
    // The group names under which rules are stored.
    public const string OwnGroup = "GPU Process Monitor", ControlGroup = "Windows Firewall Control";
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
        { "Dir", "Name", "Action", "Active", "Desc", "EmbedCtxt", "App", "Profile", "Protocol", "Svc", "AppPkgId", "PFN" };

    public string Name { get; init; } = Id;
    public string Description { get; init; } = "";
    public string Group { get; init; } = "";
    public bool Incoming { get; init; }
    public string Action { get; init; } = "Unknown";
    public bool On { get; init; }
    /// <summary>As stored. It can contain variables or a device name.</summary>
    public string? Program { get; init; }
    /// <summary>The program as a normal path, when it is a file.</summary>
    public string? File { get; init; }
    public string? Service { get; init; }
    public string? Package { get; init; }
    public string Protocol { get; init; } = "Any";
    public ImmutableArray<string> Profiles { get; init; } = [];
    public ImmutableArray<string> LocalPorts { get; init; } = [];
    public ImmutableArray<string> RemotePorts { get; init; } = [];
    public ImmutableArray<string> LocalAddresses { get; init; } = [];
    public ImmutableArray<string> RemoteAddresses { get; init; } = [];
    /// <summary>Conditions that are shown as stored, so that no limit of a rule is hidden.</summary>
    public ImmutableArray<string> Other { get; init; } = [];
    public bool Readable { get; init; }
    public bool Missing { get; init; }
    /// <summary>When a timed rule of this monitor ends. Other rules have no end time.</summary>
    public DateTimeOffset? Until { get; init; }
    public bool Duplicate { get; init; }

    /// <summary>Allowed automatically by this monitor.</summary>
    public bool Learned => Owner == RuleOwner.Monitor && Description.StartsWith(NewRule.Learned, StringComparison.Ordinal);
    public RuleOwner Owner => Source == RuleSource.Policy ? RuleOwner.Policy : Group == OwnGroup ? RuleOwner.Monitor :
        Group == ControlGroup ? RuleOwner.FirewallControl : RuleOwner.Windows;
    /// <summary>The rule covers only some of the traffic of its program.</summary>
    public bool Limited => Protocol != "Any" || LocalPorts.Length + RemotePorts.Length + LocalAddresses.Length + RemoteAddresses.Length + Profiles.Length + Other.Length > 0;

    public static FirewallRule Parse(string id, string raw, RuleSource source = RuleSource.Local)
    {
        var fields = raw.Split('|').Skip(1).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(p => p[1]).ToArray(), StringComparer.OrdinalIgnoreCase);
        string? One(string key) => fields.TryGetValue(key, out var v) && v[0].Length > 0 ? v[0] : null;
        // Newer Windows versions add a number to a key, for example RA4 and RA42.
        ImmutableArray<string> Many(params string[] keys) => [.. fields.Where(f => keys.Any(k => Numbered(f.Key, k))).SelectMany(f => f.Value).Where(v => v.Length > 0).Distinct()];
        string[] lists = ["LPort", "RPort", "LA4", "LA6", "RA4", "RA6"];
        string? action = One("Action");
        return new(id, source, raw)
        {
            Name = One("Name") ?? id,
            Description = One("Desc") ?? "",
            Group = One("EmbedCtxt") ?? "",
            Until = One("EmbedCtxt") == OwnGroup && One("Desc") is { } note && note.IndexOf("[until=", StringComparison.Ordinal) is >= 0 and var at &&
                DateTimeOffset.TryParse(note[(at + 7)..].Split(']')[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var end) ? end : null,
            Incoming = string.Equals(One("Dir"), "In", StringComparison.OrdinalIgnoreCase),
            Action = action ?? "Unknown",
            On = string.Equals(One("Active"), "TRUE", StringComparison.OrdinalIgnoreCase),
            Program = One("App"),
            Service = One("Svc") is { } service && service != "*" ? service : null,
            Package = One("PFN") ?? One("AppPkgId"),
            Protocol = ProtocolName(One("Protocol")),
            Profiles = Many("Profile"),
            LocalPorts = Many("LPort"),
            RemotePorts = Many("RPort"),
            LocalAddresses = Many("LA4", "LA6"),
            RemoteAddresses = Many("RA4", "RA6"),
            Other = [.. fields.Where(f => !Known.Contains(f.Key) && !lists.Any(k => Numbered(f.Key, k))).SelectMany(f => f.Value.Select(v => f.Key + "=" + v))],
            Readable = action != null && One("Dir") != null
        };
    }

    private static bool Numbered(string key, string name) => key.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
        key.AsSpan(name.Length).IndexOfAnyExcept("0123456789_") < 0;

    public static string ProtocolName(string? number) => number switch
    { null => "Any", "6" => "TCP", "17" => "UDP", "1" => "ICMPv4", "58" => "ICMPv6", "2" => "IGMP", "41" => "IPv6", "47" => "GRE", _ => "Protocol " + number };

    // Everything that decides what a rule does or who manages it. Names and descriptions do not.
    private string Effect() => string.Join('|', Raw.Split('|').Skip(1)
        .Where(p => p.Length > 0 && !new[] { "Name=", "Desc=", "App=" }.Any(k => p.StartsWith(k, StringComparison.OrdinalIgnoreCase)))
        .Append("App=" + (File ?? Program)).Order(StringComparer.OrdinalIgnoreCase)).ToUpperInvariant() + Source;

    /// <summary>Marks rules that do exactly the same as another rule that is on.</summary>
    public static FirewallRule[] MarkDuplicates(IReadOnlyList<FirewallRule> rules)
    {
        var twice = rules.Where(r => r.On && r.Readable).GroupBy(r => r.Effect()).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet(ReferenceEqualityComparer.Instance);
        return [.. rules.Select(r => twice.Contains(r) ? r with { Duplicate = true } : r)];
    }
}
