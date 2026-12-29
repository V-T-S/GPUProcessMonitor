namespace GPUProcessMonitor.Core;

/// <summary>What happens when a program that no rule covers tries to connect out.</summary>
public enum NewProgramMode { Off, Notify, Learn }
public enum NewProgramStep { Nothing, Notify, Allow }

/// <param name="Program">The full path of the file.</param>
public sealed record BlockedConnection(DateTimeOffset Time, string Program, string Address, int Port, string Protocol);

public static class NewPrograms
{
    // Signed by Microsoft, but they run whatever they are told to. Allowing one would allow every script.
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "powershell.exe", "powershell_ise.exe", "pwsh.exe", "cmd.exe", "wscript.exe",
        "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "certutil.exe", "bitsadmin.exe", "wmic.exe", "dllhost.exe" };
    public static bool RunsOtherCode(string path) => Hosts.Contains(Path.GetFileName(path));

    /// <summary>A rule for outgoing connections already decides about this file, whoever made it. A block is never overridden.</summary>
    public static bool Covered(string path, IEnumerable<FirewallRule> rules) =>
        rules.Any(r => r is { On: true, Incoming: false } && path.Equals(r.File ?? r.Program, StringComparison.OrdinalIgnoreCase));

    /// <param name="publisher">Who signed the file, when Windows can verify and trust it.</param>
    public static NewProgramStep Decide(NewProgramMode mode, bool administrator, string? publisher, string path) => mode switch
    {
        NewProgramMode.Off => NewProgramStep.Nothing,
        NewProgramMode.Learn when administrator && publisher != null && !RunsOtherCode(path) => NewProgramStep.Allow,
        _ => NewProgramStep.Notify
    };

    public static string Why(NewProgramMode mode, bool administrator, string? publisher, string path) =>
        mode == NewProgramMode.Notify ? "Shown because you chose to be notified about every new program."
        : publisher == null ? "Shown because this program is not signed by a publisher that Windows trusts."
        : RunsOtherCode(path) ? "Shown because this program can run any script, so it is never allowed automatically."
        : !administrator ? "Shown because the monitor has standard access, so no rule was created automatically."
        : "Shown because the automatic rule could not be created.";
}
