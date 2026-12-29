using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;
using Microsoft.Win32;

namespace GPUProcessMonitor.Infrastructure;

/// <param name="OutgoingBlocked">Whether Windows blocks outgoing connections that no rule allows. Null when networks differ or a policy decides.</param>
public sealed record FirewallState(FirewallRule[] Rules, DateTimeOffset Time, bool ControlInstalled, bool? OutgoingBlocked);

/// <summary>Reads the stored Windows Firewall rules. Keys are opened for reading only, and no administrator access is needed.</summary>
public static class FirewallReader
{
    internal const string Local = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy",
        LocalRules = Local + @"\FirewallRules", Policy = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";
    private static readonly ConcurrentDictionary<string, string> names = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] text, int size, nint reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);

    public static FirewallState Read()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        var files = new Dictionary<string, (string? File, bool Missing)>(StringComparer.OrdinalIgnoreCase);
        List<FirewallRule> rules = [];
        using (var local = machine.OpenSubKey(Local + @"\FirewallRules") ?? throw new IOException("The Windows Firewall rules cannot be found."))
            Add(local, RuleSource.Local);
        foreach (string place in new[] { Policy + @"\FirewallRules", Local + @"\Mdm\FirewallRules" })
            using (var key = machine.OpenSubKey(place))
                if (key != null) Add(key, RuleSource.Policy);

        void Add(RegistryKey key, RuleSource source)
        {
            foreach (string id in key.GetValueNames())
            {
                if (key.GetValue(id, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw) continue;
                var rule = FirewallRule.Parse(id, raw, source);
                if (rule.Program is { } program)
                {
                    if (!files.TryGetValue(program, out var found)) files[program] = found = Locate(program);
                    rule = rule with { File = found.File, Missing = found.Missing };
                }
                rules.Add(rule with { Name = Text(rule.Name), Description = Text(rule.Description), Group = Text(rule.Group) });
            }
        }

        bool? blocked = null;
        using (var policy = machine.OpenSubKey(Policy))
            if (policy == null || policy.SubKeyCount == 0)
            {
                var answers = new[] { "DomainProfile", "StandardProfile", "PublicProfile" }.Select(name =>
                {
                    using var profile = machine.OpenSubKey(Local + @"\" + name);
                    return profile?.GetValue("EnableFirewall") is 1 ? profile.GetValue("DefaultOutboundAction") is 1 : (bool?)null;
                }).Distinct().ToArray();
                if (answers.Length == 1) blocked = answers[0];
            }
        using var control = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\wfcs");
        return new(FirewallRule.MarkDuplicates(rules), DateTimeOffset.Now, control != null, blocked);
    }

    /// <summary>One local rule, with its names and program file resolved.</summary>
    public static FirewallRule Describe(string id, string raw)
    {
        var rule = FirewallRule.Parse(id, raw);
        var found = rule.Program is { } program ? Locate(program) : default;
        return rule with { File = found.File, Missing = found.Missing, Name = Text(rule.Name), Description = Text(rule.Description), Group = Text(rule.Group) };
    }

    private static string Text(string stored)
    {
        if (!stored.StartsWith('@')) return stored;
        return names.GetOrAdd(stored, source =>
        {
            var text = new char[2048];
            if (SHLoadIndirectString(source, text, text.Length, 0) == 0)
            {
                int end = Array.IndexOf(text, '\0');
                if (end > 0) return new(text, 0, end);
            }
            // The app was removed: its package name is better than a resource address.
            return source.StartsWith("@{") && source.IndexOf('_') is > 2 and var stop ? source[2..stop] : source;
        });
    }

    /// <summary>Reports a file as missing only when Windows says so, not when it cannot be checked.</summary>
    internal static (string? File, bool Missing) Locate(string program)
    {
        if (program.Equals("System", StringComparison.OrdinalIgnoreCase)) return (null, false);
        string path = DevicePaths.ToDrive(Environment.ExpandEnvironmentVariables(program));
        if (path.Contains('%') || path.Length < 3 || path[1] != ':' || !Path.IsPathFullyQualified(path)) return (null, false);
        if (GetFileAttributesW(path) != uint.MaxValue) return (path, false);
        int error = Marshal.GetLastWin32Error();
        // A drive that is not connected says nothing about the file.
        return (path, error is 2 or 3 && Directory.Exists(path[..3]));
    }
}

/// <summary>Turns \Device\HarddiskVolume3\… into C:\…</summary>
public static class DevicePaths
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string drive, [Out] char[] target, int size);
    private static (string Device, string Drive)[] drives = [];
    private static long read = long.MinValue;

    public static string ToDrive(string path)
    {
        if (!path.StartsWith(@"\device\", StringComparison.OrdinalIgnoreCase)) return path;
        if (read == long.MinValue || Environment.TickCount64 - read > 60000)
        {
            drives = [.. Enumerable.Range('A', 26).Select(c => (char)c + ":").Select(d => (Target(d), d)).Where(d => d.Item1.Length > 0)];
            read = Environment.TickCount64;
        }
        foreach (var (device, drive) in drives)
            if (AlertRule.Under(path, device)) return drive + path[device.Length..];
        return path;
    }

    private static string Target(string drive)
    {
        var text = new char[1024];
        return QueryDosDeviceW(drive, text, text.Length) == 0 ? "" : new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')));
    }
}
