using System.Text.Json;
using System.Text.Json.Serialization;

namespace GPUProcessMonitor.Core;

/// <summary>A file with this monitor's own rules, to move them to another PC. Rules of Windows or other programs are never in it.</summary>
public static class RuleExchange
{
    private sealed record Stored(bool Block, string? Program, string? Address);
    private sealed record Content(string? Format, AlertRule[]? Alerts, Stored[]? Firewall);
    private const string Format = "GPU Process Monitor rules 1";
    private static readonly JsonSerializerOptions Style = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    // Timed rules are left out, because their time would be over or start again.
    public static string Write(IEnumerable<AlertRule> alerts, IEnumerable<FirewallRule> rules) => JsonSerializer.Serialize(new Content(Format, [.. alerts],
        [.. rules.Where(r => r is { Owner: RuleOwner.Monitor, Until: null, Incoming: false }).Select(r => new Stored(r.Action == "Block", r.File ?? r.Program, r.RemoteAddresses.FirstOrDefault()))]), Style);

    /// <summary>Every rule is checked like one the user typed. Rules that do not fit this PC are counted and left out.</summary>
    public static (AlertRule[] Alerts, NewRule[] Rules, int Skipped) Read(string text, Func<string, bool>? exists = null)
    {
        Content? content;
        try { content = JsonSerializer.Deserialize<Content>(text, Style); }
        catch (JsonException) { content = null; }
        if (content?.Format != Format) throw new InvalidDataException("This file was not exported by GPU Process Monitor.");
        var alerts = (content.Alerts ?? []).Where(a => a?.Target != null).Select(a => AlertRule.Create(a.Kind, a.Target, a.Program, out _) is { } rule ? rule with { On = a.On } : null).OfType<AlertRule>().ToArray();
        var rules = (content.Firewall ?? []).Where(r => r != null).Select(r => NewRule.Create(r.Block, r.Program, r.Address, null)).Where(r => RuleGuard.Check(r, exists) == null).ToArray();
        return (alerts, rules, (content.Alerts?.Length ?? 0) + (content.Firewall?.Length ?? 0) - alerts.Length - rules.Length);
    }
}
