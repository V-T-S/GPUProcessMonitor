using System.Globalization;
using System.Net;

namespace GPUProcessMonitor.Core;

public enum AdminAction { Add, Edit, TurnOn, TurnOff, Delete, Backup, Restore, Install, Uninstall, InstallHelper, RemoveHelper, Update, GoBack }

/// <param name="Until">When a timed rule ends. Null lasts until the user removes it.</param>
public sealed record NewRule(string Id, bool Block, string? Program, string? Address, DateTimeOffset? Until, string? Publisher = null)
{
    public const string Prefix = "GPUProcessMonitor-", Learned = "Created by learning mode of GPU Process Monitor.";
    public static NewRule Create(bool block, string? program, string? address, TimeSpan? lasts) =>
        new(Prefix + Guid.NewGuid().ToString("D"), block, program, address, lasts is { } time ? DateTimeOffset.UtcNow + time : null);

    /// <summary>Unique, because the Windows firewall command that ends a timed rule finds it by name.</summary>
    public string Title => $"GPU Process Monitor: {(Block ? "block" : "allow")} {Plain(Address ?? Path.GetFileName(Program) ?? "")} ({Id[Prefix.Length..][..8]})";
    public string Note => (Publisher is { } name ? $"{Learned} Signed by {Plain(name)}." : "Created by GPU Process Monitor.") + (Until is { } end ? $" [until={end.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}]" : "");
    private static string Plain(string text) => new(text.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' or '/' or ':').Take(80).ToArray());
}

/// <summary>What an edit changes. Null leaves a value as it is.</summary>
public sealed record RuleEdit(string? Action = null, string? Program = null, string[]? Addresses = null);

/// <summary>One change that needs administrator rights. It is checked again on the administrator side.</summary>
/// <param name="Raw">The stored rule the user saw. The change stops if the rule is different by now.</param>
public sealed record AdminRequest(AdminAction Action, NewRule[]? Rules = null, string? Id = null, string? Raw = null, RuleEdit? Edit = null,
    string? Backup = null, bool RemoveRules = false, string? Folder = null);

public sealed record AdminResult(bool Done, string? Problem = null);

/// <summary>Limits that hold for every change, whatever the window allowed.</summary>
public static class RuleGuard
{
    private static readonly HashSet<string> System32 = new(StringComparer.OrdinalIgnoreCase) { "svchost.exe", "lsass.exe", "lsaiso.exe", "services.exe", "wininit.exe",
        "winlogon.exe", "csrss.exe", "smss.exe", "dwm.exe", "fontdrvhost.exe", "ntoskrnl.exe", "spoolsv.exe", "sihost.exe", "logonui.exe", "securityhealthservice.exe" };
    private static readonly HashSet<string> Protection = new(StringComparer.OrdinalIgnoreCase) { "MsMpEng.exe", "NisSrv.exe", "MpCmdRun.exe", "MpDefenderCoreService.exe", "wfcs.exe", "wfc.exe", "wfcUI.exe" };

    /// <summary>Windows or its protection stops working without this program. A file that only has the same name elsewhere is not protected.</summary>
    public static bool Critical(string? path)
    {
        if (path == null) return false;
        if (path.Equals("System", StringComparison.OrdinalIgnoreCase)) return true;
        string name = Path.GetFileName(path);
        bool In(Environment.SpecialFolder folder, string rest = "") =>
            AlertRule.Under(path, Path.Combine(Environment.GetFolderPath(folder), rest).TrimEnd('\\'));
        return System32.Contains(name) && (In(Environment.SpecialFolder.System) || In(Environment.SpecialFolder.SystemX86)) ||
            Protection.Contains(name) && (In(Environment.SpecialFolder.ProgramFiles) || In(Environment.SpecialFolder.CommonApplicationData, @"Microsoft\Windows Defender"));
    }

    public static string? Check(NewRule r, Func<string, bool>? exists = null)
    {
        if (!r.Id.StartsWith(NewRule.Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(r.Id[NewRule.Prefix.Length..], "D", out _)) return "The rule has no valid ID.";
        if (r.Program == null && r.Address == null) return "Choose a program or an address. A rule without either would apply to everything.";
        if (r.Program != null && BadProgram(r.Program, exists ?? File.Exists) is { } bad) return bad;
        if (r.Publisher != null && (r.Block || r.Program == null || r.Address != null || NewPrograms.RunsOtherCode(r.Program))) return "Learning mode can only allow one signed program.";
        if (r.Block && Critical(r.Program)) return "Windows or its protection needs this program, so it cannot be blocked.";
        if (r.Address != null && BadAddress(r.Address, r.Block) is { } wrong) return wrong;
        if (r.Until is { } end && (end < DateTimeOffset.UtcNow.AddSeconds(20) || end > DateTimeOffset.UtcNow.AddDays(366))) return "The end time is not valid.";
        return null;
    }

    private static string? BadProgram(string path, Func<string, bool> exists)
    {
        if (path.Length < 4 || path[1] != ':' || !Path.IsPathFullyQualified(path) || path.IndexOfAny(['*', '?', '"', '|', '%', '<', '>']) >= 0 || path.Any(char.IsControl))
            return "A firewall rule needs the full path of the program on this PC.";
        return exists(path) ? null : "The program file does not exist.";
    }

    private static string? BadAddress(string text, bool block)
    {
        if (AlertRule.Network(text) is not { } range) return "The address is not valid.";
        var ip = range.BaseAddress;
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return "This address is this PC itself.";
        // Such a range is a large part of the internet.
        if (block && range.PrefixLength < (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 8 : 16)) return "This range is too large to block.";
        return null;
    }

    public static string? Check(RuleEdit edit, FirewallRule rule, Func<string, bool>? exists = null)
    {
        if (edit is { Action: null, Program: null, Addresses: null }) return "Nothing was changed.";
        if (edit.Action is not (null or "Allow" or "Block")) return "Choose Allow or Block.";
        if (edit.Program != null)
        {
            if (rule.Program == null || rule.Service != null || rule.Package != null) return "This rule does not name a program file, so the program cannot be changed.";
            if (BadProgram(edit.Program, exists ?? File.Exists) is { } bad) return bad;
        }
        foreach (string address in edit.Addresses ?? [])
            if (!Keyword(address) && !IsRange(address) && AlertRule.Network(address) == null) return $"“{address}” is not a valid address.";
        bool block = (edit.Action ?? rule.Action) == "Block";
        string? program = edit.Program ?? rule.File ?? rule.Program;
        int addresses = edit.Addresses?.Length ?? rule.RemoteAddresses.Length;
        if (block && program == null && rule.Service == null && rule.Package == null && addresses == 0) return "This would block every program. Enter an address.";
        if (block && rule.Action != "Block" && (Critical(program) || rule.Service != null)) return "Windows or its protection needs this program, so it cannot be blocked.";
        return null;
    }

    private static bool Keyword(string text) => text.ToUpperInvariant() is "LOCALSUBNET" or "DNS" or "DHCP" or "WINS" or "DEFAULTGATEWAY" or "INTERNET" or "INTRANET";
    private static bool IsRange(string text)
    {
        string[] parts = text.Split(text.Contains('/') ? '/' : '-');
        return parts.Length == 2 && parts.All(p => IPAddress.TryParse(p, out _) && (p.Contains('.') || p.Contains(':')));
    }

    /// <summary>An address on the user's own network, such as the router.</summary>
    public static bool OwnNetwork(string address)
    {
        if (AlertRule.Network(address) is not { } range) return false;
        var b = range.BaseAddress.GetAddressBytes();
        return b.Length == 4 ? b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 169 && b[1] == 254
            : (b[0] & 0xfe) == 0xfc || b[0] == 0xfe && (b[1] & 0xc0) == 0x80;
    }
}
