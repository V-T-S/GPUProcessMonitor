using System.Net;

namespace GPUProcessMonitor.Core;

public enum AlertKind { Connects, Address, Starts, Resource }

/// <summary>A rule of this monitor. It only tells the user something and never blocks.</summary>
public sealed record AlertRule(Guid Id, AlertKind Kind, string Target, string? Program = null, bool On = true, DateTimeOffset Created = default)
{
    /// <summary>Reviews and notifications are kept per program and reason, so each rule needs its own.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Reason => BehaviorRules.Metadata("Alert rule: " + Kind switch
    {
        AlertKind.Connects => $"{Target} connects to the network",
        AlertKind.Address => (Program == null ? "" : Program + " ") + $"connects to {Target}",
        AlertKind.Starts => $"{Target} starts",
        _ => $"uses {Target}"
    });

    public bool Same(AlertRule other) => Kind == other.Kind && string.Equals(Target, other.Target, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Program ?? "", other.Program ?? "", StringComparison.OrdinalIgnoreCase);

    /// <returns>The rule, or null with the reason in <paramref name="problem"/>.</returns>
    public static AlertRule? Create(AlertKind kind, string target, string? program, out string? problem)
    {
        target = Clean(target);
        program = string.IsNullOrWhiteSpace(program) || kind != AlertKind.Address ? null : Clean(program);
        problem = kind switch
        {
            AlertKind.Address => Network(target) is null ? "Enter one IP address, or a range such as 192.0.2.0/24." : program == null ? null : BadProgram(program),
            AlertKind.Resource => BadResource(target),
            _ => BadProgram(target)
        };
        if (problem != null) return null;
        if (kind == AlertKind.Address)
        {
            var range = Network(target)!.Value;
            target = range.PrefixLength == Bits(range.BaseAddress) ? range.BaseAddress.ToString() : range.ToString();
        }
        return new(Guid.NewGuid(), kind, target, program, true, DateTimeOffset.UtcNow);
    }

    private static string Clean(string text) => Environment.ExpandEnvironmentVariables(text.Trim().Trim('"').Trim());
    private static int Bits(IPAddress ip) => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;

    private static string? BadProgram(string text)
    {
        string name = text[(text.LastIndexOfAny(['\\', '/']) + 1)..];
        if (name.Length == 0 || text.IndexOfAny(['*', '?', '<', '>', '|', '"']) >= 0) return "Enter a program file, such as example.exe or its full path.";
        return name.Length != text.Length && !Path.IsPathFullyQualified(text) ? "Enter the full path of the program, or only its file name." : null;
    }

    private static string? BadResource(string text)
    {
        string path = Normalize(text, null);
        if (path.IndexOfAny(['*', '?', '<', '>', '|', '"']) >= 0) return "Enter one file, folder or registry key without * or ?.";
        bool registry = IsRegistry(path);
        if (!registry && !Path.IsPathFullyQualified(path)) return @"Enter a full path, such as C:\Folder or HKCU\Software\Example.";
        // A whole drive or registry root would alert all the time.
        return path.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2 ? "Choose a folder or key inside this one. All of it would alert all the time." : null;
    }

    public static bool IsRegistry(string path) => path.StartsWith("HK", StringComparison.OrdinalIgnoreCase) && path.IndexOf('\\') is 3 or 4 or -1 &&
        path.Split('\\')[0].ToUpperInvariant() is "HKLM" or "HKCU" or "HKU" or "HKCR" or "HKCC";

    public static IPNetwork? Network(string text)
    {
        if (IPAddress.TryParse(text, out var one) && (text.Contains('.') || text.Contains(':')))
        {
            one = Plain(one);
            return new IPNetwork(one, Bits(one));
        }
        return IPNetwork.TryParse(text, out var range) && range.PrefixLength > 0 ? range : null;
    }

    public static IPAddress Plain(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && ip.ScopeId != 0 ? new IPAddress(ip.GetAddressBytes()) : ip;
    }

    private static readonly (string From, string To)[] Roots = [(@"\REGISTRY\MACHINE", "HKLM"), (@"\REGISTRY\USER", "HKU"), ("HKEY_LOCAL_MACHINE", "HKLM"),
        ("HKEY_CURRENT_USER", "HKCU"), ("HKEY_USERS", "HKU"), ("HKEY_CLASSES_ROOT", "HKCR"), ("HKEY_CURRENT_CONFIG", "HKCC")];

    /// <summary>One spelling for the ways Windows providers write a path. The user's own hive is written with its SID.</summary>
    public static string Normalize(string path, string? sid)
    {
        path = path.Replace('/', '\\').TrimEnd('\\');
        if (path.StartsWith(@"\??\") || path.StartsWith(@"\\?\")) path = path[4..];
        foreach (var (from, to) in Roots)
            if (Under(path, from)) { path = to + path[from.Length..]; break; }
        if (sid != null && Under(path, "HKCU")) path = $@"HKU\{sid}" + path[4..];
        if (Under(path, "HKCR")) path = @"HKLM\SOFTWARE\Classes" + path[4..];
        return path;
    }

    public static bool Under(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
        (path.Length == folder.Length || path[folder.Length] == '\\');

    /// <summary>Restricted lists of earlier versions, as rules.</summary>
    public static AlertRule[] From(BehaviorOptions old) => [..
        old.IpPolicy().Select(ip => Create(AlertKind.Address, ip, null, out _))
            .Concat((old.RestrictedResources ?? "").Split([';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(path => Create(AlertKind.Resource, path, null, out _))).OfType<AlertRule>()];
}

/// <summary>The rules that are on, prepared for frequent checks. Never changes, so any thread can use it.</summary>
public sealed class AlertWatch
{
    private readonly (AlertRule Rule, IPNetwork Range)[] addresses;
    private readonly (AlertRule Rule, string Path)[] resources;
    private readonly AlertRule[] connects, starts;

    public AlertWatch(IEnumerable<AlertRule> rules, string? sid = null)
    {
        var on = rules.Where(r => r.On).ToArray();
        connects = [.. on.Where(r => r.Kind == AlertKind.Connects)];
        starts = [.. on.Where(r => r.Kind == AlertKind.Starts)];
        addresses = [.. on.Where(r => r.Kind == AlertKind.Address && AlertRule.Network(r.Target) != null).Select(r => (r, AlertRule.Network(r.Target)!.Value))];
        resources = [.. on.Where(r => r.Kind == AlertKind.Resource).Select(r => (r, AlertRule.Normalize(r.Target, sid)))];
    }

    public bool Network => connects.Length + addresses.Length > 0;
    public bool Starting => starts.Length > 0;
    public bool Resources => resources.Length > 0;

    /// <summary>With an unknown location, the file name decides.</summary>
    public static bool Is(string? rule, string? name, string? path)
    {
        if (rule == null) return true;
        if (rule.Contains('\\') && path != null) return string.Equals(rule, path, StringComparison.OrdinalIgnoreCase);
        string file = rule[(rule.LastIndexOf('\\') + 1)..];
        string? actual = path != null ? path[(path.LastIndexOf('\\') + 1)..] : name;
        return string.Equals(file, actual, StringComparison.OrdinalIgnoreCase);
    }

    public IEnumerable<AlertRule> Connection(IPAddress remote, string? name, string? path)
    {
        remote = AlertRule.Plain(remote);
        foreach (var (rule, range) in addresses)
            if (range.BaseAddress.AddressFamily == remote.AddressFamily && range.Contains(remote) && Is(rule.Program, name, path)) yield return rule;
        if (IPAddress.IsLoopback(remote) || remote.Equals(IPAddress.Any) || remote.Equals(IPAddress.IPv6Any)) yield break;
        foreach (var rule in connects) if (Is(rule.Target, name, path)) yield return rule;
    }

    public IEnumerable<AlertRule> Start(string? name, string? path) => starts.Where(r => Is(r.Target, name, path));

    /// <param name="path">Already in the spelling of <see cref="AlertRule.Normalize"/>.</param>
    public IEnumerable<AlertRule> Resource(string path) => resources.Where(r => AlertRule.Under(path, r.Path)).Select(r => r.Rule);
}
