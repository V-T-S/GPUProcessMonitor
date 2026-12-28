using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GPUProcessMonitor.Core;

[Flags]
public enum OperationCategory
{
    None = 0, ProcessThread = 1, Memory = 2, CrossProcess = 4, CpuSystem = 8,
    Network = 16, File = 32, Registry = 64, Module = 128, Privilege = 256,
    Service = 512, Crypto = 1024, Device = 2048, All = 4095
}

public sealed record BehaviorOptions(OperationCategory Categories = OperationCategory.All,
    bool Persist = true, bool AutomaticProtection = true, string RestrictedIps = "", string RestrictedResources = "")
{
    public bool Enabled(OperationCategory category) => (Categories & category) != 0;
    public bool RestrictedResource(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        string actual = target.Replace('/', '\\').TrimEnd('\\');
        foreach (var input in (RestrictedResources ?? "").Split([';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string path = input.Replace('/', '\\').TrimEnd('\\');
            if (path.Length < 3) continue;
            if (actual.Equals(path, StringComparison.OrdinalIgnoreCase) || actual.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
    public HashSet<string> IpPolicy() => (RestrictedIps ?? "").Split([',', ';', ' ', '\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries).Select(s => IPAddress.TryParse(s, out var ip) ? ip.ToString() : "")
        .Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public sealed record OperationEvent(Guid Id, DateTimeOffset Time, int Pid, long? CreatedFileTime,
    string Process, OperationCategory Category, string Source, string Operation, string Evidence,
    string? RecordChannel = null, long? RecordId = null, string Severity = "Info", string? Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Path = null)
{
    public bool Alert => Severity != "Info";
    public ProcessKey Key => new(Pid, CreatedFileTime);
}

public static partial class BehaviorRules
{
    // Never capture arbitrary command lines, registry value data, packet bodies or memory contents.
    // Redact recognizable token-like text even from otherwise permitted metadata.
    [GeneratedRegex(@"(?i)(password|passwd|pwd|secret|token|api[_-]?key|authorization|bearer)(\s*[:=]\s*|\s+)[^\s,;]+", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
    public static string Metadata(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string value = SecretPattern().Replace(text, "$1=[redacted]");
        return new string(value.Take(1024).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
    }

    public static OperationEvent Assess(OperationEvent e, string? target, string? access, string? remote, BehaviorOptions settings)
    {
        if (e.Category == OperationCategory.Network && remote != null &&
            IPAddress.TryParse(remote, out var ip) && settings.IpPolicy().Contains(ip.ToString()))
            return e with { Severity = "High", Reason = "Destination matches the configured restricted-IP policy." };
        if (e.Category == OperationCategory.CrossProcess && target != null &&
            string.Equals(Path.GetFileName(target.Replace('\\', '/')), "lsass.exe", StringComparison.OrdinalIgnoreCase) &&
            TryMask(access, out uint mask) && (mask & 0x38) != 0)
            return e with { Severity = "High", Reason = "Sensitive process handle with memory-access rights; possible credential exposure. Handle access is not proof of reading credentials." };
        if ((e.Category is OperationCategory.File or OperationCategory.Registry) && settings.RestrictedResource(target))
            return e with { Severity = "Review", Reason = "Observed operation references a user-configured restricted resource; verify authorization and outcome." };
        return e;
    }

    public static bool TryMask(string? s, out uint result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result)
            : uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    public static string CsvCell(string? value)
    {
        value ??= "";
        // Protect spreadsheet consumers from formulas, including after whitespace.
        if ((value.TrimStart() is { Length: > 0 } trimmed && "=+-@".Contains(trimmed[0])) ||
            value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static string Csv(IEnumerable<OperationEvent> events)
    {
        var b = new StringBuilder("EventId,TimestampUtc,PID,CreationFileTime,Process,Category,Source,Operation,Severity,Reason,Evidence,EventChannel,EventRecordId\r\n");
        foreach (var e in events)
            b.AppendLine(string.Join(",", new string?[] { e.Id.ToString(), e.Time.UtcDateTime.ToString("O"), e.Pid.ToString(CultureInfo.InvariantCulture),
                e.CreatedFileTime?.ToString(CultureInfo.InvariantCulture), e.Process, e.Category.ToString(), e.Source, e.Operation,
                e.Severity, e.Reason, e.Evidence, e.RecordChannel, e.RecordId?.ToString(CultureInfo.InvariantCulture) }.Select(CsvCell)));
        return b.ToString();
    }

    /// <summary>A full local path that is safe to keep. Null if anything in it would have been redacted.</summary>
    public static string? ProgramPath(string? path) =>
        path != null && Path.IsPathFullyQualified(path) && Metadata(path) == path ? path : null;

    private static string MarkdownText(string? text) => (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\\", "\\\\").Replace("\n", " ").Replace("\r", " ").Replace("|", "\\|").Replace("[", "\\[").Replace("]", "\\]").Replace("`", "\\`");
    public static string Markdown(IEnumerable<OperationEvent> events)
    {
        var items = events.ToArray();
        var b = new StringBuilder("# Process activity investigation\n\nEvents are observed telemetry, not a complete API trace. Sensitive values are not collected.\n\n");
        b.AppendLine("| UTC timestamp | PID | Process | Operation | Assessment | Evidence |");
        b.AppendLine("|---|---:|---|---|---|---|");
        foreach (var e in items)
            b.AppendLine($"| {e.Time.UtcDateTime:O} | {e.Pid} | {MarkdownText(e.Process)} | {MarkdownText(e.Operation)} | {MarkdownText(e.Severity)} | [View evidence](#event-{e.Id:N}) |");
        foreach (var e in items)
        {
            b.AppendLine($"\n## Event {e.Id:N}\n\n- Time (UTC): {e.Time.UtcDateTime:O}\n- Process: {MarkdownText(e.Process)} (PID {e.Pid}; creation FILETIME {e.CreatedFileTime?.ToString() ?? "unknown"})");
            b.AppendLine($"- Category: {e.Category}\n- Provider: {MarkdownText(e.Source)}\n- Operation: {MarkdownText(e.Operation)}\n- Severity: {e.Severity}\n- Reason: {MarkdownText(e.Reason)}\n- Evidence: {MarkdownText(e.Evidence)}");
            if (e.RecordChannel != null) b.AppendLine($"- Original Windows event: {MarkdownText(e.RecordChannel)}, record {e.RecordId}");
        }
        return b.ToString();
    }
}
