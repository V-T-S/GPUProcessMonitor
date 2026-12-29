namespace GPUProcessMonitor.Core;

/// <summary>Turns a stored rule into the options of Windows' own command that creates it again.
/// Windows' import of a complete backup can refuse all rules because of one, so a restore works rule by rule.</summary>
public static class RuleCopy
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RPC"] = "RPC", ["RPC-EPMap"] = "RPCEPMap", ["Teredo"] = "Teredo", ["IPHTTPSIn"] = "IPHTTPSIn", ["IPTLSIn"] = "IPHTTPSIn", ["IPHTTPSOut"] = "IPHTTPSOut",
        ["IPTLSOut"] = "IPHTTPSOut", ["Ply2Disc"] = "PlayToDiscovery", ["Ply2Renders"] = "PlayToDevice", ["IntErnet"] = "Internet", ["IntrAnet"] = "Intranet",
        ["DNS"] = "DNS", ["DHCP"] = "DHCP", ["WINS"] = "WINS", ["DefaultGateway"] = "DefaultGateway",
        ["ProxSharing"] = "ProximitySharing", ["WFDPrint"] = "WifiDirectPrinting", ["WFDDisplay"] = "WifiDirectDisplay"
    };

    private static (string Key, string Value)[] Fields(string raw) =>
        [.. raw.Split('|').Skip(1).Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[1].Length > 0).Select(p => (Base(p[0]), p[1]))];

    // Newer versions of a key end in a number: RPort2_10, RA42, TTK2_22. RA4 and RA6 are keys of their own.
    private static string Base(string key)
    {
        foreach (string name in new[] { "RA4", "RA6", "LA4", "LA6", "LPort", "RPort", "TTK" })
            if (key.StartsWith(name, StringComparison.OrdinalIgnoreCase) && key.AsSpan(name.Length).IndexOfAnyExcept("0123456789_") < 0) return name;
        return key;
    }

    /// <summary>The same rule, whatever Windows version wrote it and in whatever order.</summary>
    public static bool Same(string a, string b) => a == b || Order(a).SequenceEqual(Order(b), StringComparer.OrdinalIgnoreCase);
    private static string[] Order(string raw) => [.. Fields(raw).Select(f => f.Key + "=" + f.Value).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Only whether the rule is on differs.</summary>
    public static bool OnlySwitched(string a, string b) =>
        Order(a).Where(f => !f.StartsWith("Active=", StringComparison.OrdinalIgnoreCase)).SequenceEqual(Order(b).Where(f => !f.StartsWith("Active=", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);

    /// <summary>Why a rule must not be deleted or edited, because a restore could not bring it back.</summary>
    public static string? Lasting(FirewallRule rule) => rule.Owner == RuleOwner.Monitor || Options(rule.Id, rule.Raw) != null ? null :
        "This rule has a rare condition that a restore could not bring back exactly, so it cannot be deleted or edited here. You can turn it off instead.";

    /// <returns>Null when the rule has a condition that this monitor cannot create exactly.</returns>
    public static Dictionary<string, object>? Options(string id, string raw)
    {
        var fields = Fields(raw).GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(f => f.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);
        string? One(string key) => fields.TryGetValue(key, out var v) ? v[0] : null;
        if (One("Name") is not { } name || One("Action") is not ("Allow" or "Block") || One("Dir") is not ("In" or "Out")) return null;
        var options = new Dictionary<string, object> { ["Name"] = id, ["DisplayName"] = name, ["Action"] = One("Action")!,
            ["Direction"] = One("Dir") == "In" ? "Inbound" : "Outbound", ["Enabled"] = One("Active")?.ToUpperInvariant() == "TRUE" ? "True" : "False" };
        foreach (var (key, values) in fields)
        {
            string value = values[0];
            switch (key)
            {
                case "Name" or "Action" or "Dir" or "Active" or "Platform2" or "LA4" or "LA6" or "RA4" or "RA6": break;
                case "Desc": options["Description"] = value; break;
                case "EmbedCtxt": options["Group"] = value; break;
                case "App": options["Program"] = value; break;
                case "Svc" when value != "*": options["Service"] = value; break;
                case "AppPkgId": options["Package"] = value; break;
                case "PFN": options["PackageFamilyName"] = value; break;
                case "LUOwn": options["Owner"] = value; break;
                case "LUAuth": options["LocalUser"] = value; break;
                case "Protocol" when byte.TryParse(value, out _): options["Protocol"] = value; break;
                case "Profile" when values.All(v => v is "Domain" or "Private" or "Public"): options["Profile"] = values; break;
                case "LPort" or "RPort":
                    if (List(values, v => v.All(c => char.IsDigit(c) || c == '-')) is not { } ports) return null;
                    options[key == "LPort" ? "LocalPort" : "RemotePort"] = ports;
                    break;
                case "ICMP4" or "ICMP6":
                    options["IcmpType"] = values.Select(v => v.EndsWith(":*", StringComparison.Ordinal) ? v[..^2] : v).ToArray();
                    break;
                case "TTK":
                    if (values.Length > 1 || !Words.TryGetValue(value, out var target)) return null;
                    options["DynamicTarget"] = target;
                    break;
                case "Edge" when value.Equals("TRUE", StringComparison.OrdinalIgnoreCase):
                    if (!fields.ContainsKey("Defer")) options["EdgeTraversalPolicy"] = "Allow";
                    break;
                case "Defer" when value is "User" or "App" && One("Edge") != null: options["EdgeTraversalPolicy"] = "DeferTo" + value; break;
                case "Platform" when One("Platform2") == "GTEQ" && value.Split(':') is ["2", var major, var minor]: options["Platform"] = $"{major}.{minor}+"; break;
                default: return null;
            }
        }
        foreach (var (side, option) in new[] { ("L", "LocalAddress"), ("R", "RemoteAddress") })
        {
            string[] four = fields.GetValueOrDefault(side + "A4", []), six = fields.GetValueOrDefault(side + "A6", []);
            if (four.Length + six.Length == 0) continue;
            const string subnet = "LocalSubnet";
            bool in4 = four.Contains(subnet, StringComparer.OrdinalIgnoreCase), in6 = six.Contains(subnet, StringComparer.OrdinalIgnoreCase);
            string[] rest = [.. four.Concat(six).Where(v => !v.Equals(subnet, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];
            if (List(rest, v => v.Contains('.') || v.Contains(':')) is not { } addresses) return null;
            options[option] = in4 || in6 ? [.. addresses, in4 && in6 ? subnet : in4 ? subnet + "4" : subnet + "6"] : addresses;
        }
        return options;
    }

    private static string[]? List(string[] values, Func<string, bool> plain)
    {
        var known = values.Select(v => plain(v) ? v : Words.GetValueOrDefault(v)).ToArray();
        return known.Contains(null) ? null : [.. known.OfType<string>().Distinct()];
    }
}
