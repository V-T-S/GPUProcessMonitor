using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GPUProcessMonitor.Core;
using Microsoft.Win32;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>The copy in Program Files, where other programs cannot change it without approval.</summary>
public static class Installation
{
    internal const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GPUProcessMonitor";
    private const string Name = "GPU Process Monitor", Program = "GPUProcessMonitor.App.exe";
    public static string Target => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Name);
    public static string Executable => Path.Combine(Target, Program);
    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Name + ".lnk");
    public static bool Installed => File.Exists(Executable);
    public static bool RunsFromTarget => AlertRule.Under(AppContext.BaseDirectory.TrimEnd('\\'), Target);

    public static void Install()
    {
        if (RunsFromTarget) throw new InvalidOperationException("This copy is already the installed one.");
        bool helper = Helper.Process() > 0;
        if (helper) Helper.Stop();
        try { CopyProgram(AppContext.BaseDirectory, Target); }
        finally { if (helper) Helper.Start(); }
        // Settings, rules and history stay in the user's own data folder.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(Shortcut);
        link.TargetPath = Executable;
        link.WorkingDirectory = Target;
        link.Description = Name;
        link.Save();
        using var key = Registry.LocalMachine.CreateSubKey(Key);
        key.SetValue("DisplayName", Name);
        key.SetValue("DisplayIcon", Executable);
        key.SetValue("DisplayVersion", typeof(Installation).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        key.SetValue("InstallLocation", Target);
        key.SetValue("UninstallString", $"\"{Executable}\" --uninstall");
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
    }

    /// <summary>Copies only files that belong to the program, and replaces an older copy only when the new one is complete.</summary>
    /// <param name="keep">Where the older copy goes. Null deletes it.</param>
    public static int CopyProgram(string from, string to, string? keep = null)
    {
        string list = Path.Combine(from, "GPUProcessMonitor.App.deps.json");
        if (!File.Exists(Path.Combine(from, Program)) || !File.Exists(list) || !File.Exists(Path.Combine(from, "coreclr.dll")))
            throw new InvalidOperationException("Only a complete portable build can be installed.");
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "README.md", "THIRD-PARTY-NOTICES.md" };
        using (var doc = JsonDocument.Parse(File.ReadAllText(list)))
            foreach (var target in doc.RootElement.GetProperty("targets").EnumerateObject())
                foreach (var library in target.Value.EnumerateObject())
                    foreach (string kind in new[] { "runtime", "native", "resources" })
                        if (library.Value.TryGetProperty(kind, out var files))
                            foreach (var file in files.EnumerateObject()) known.Add(Path.GetFileName(file.Name));
        bool Ours(string relative) => known.Contains(Path.GetFileName(relative)) || !relative.Contains('\\') && relative.StartsWith("GPUProcessMonitor.", StringComparison.OrdinalIgnoreCase) ||
            Part(Path.GetDirectoryName(relative) ?? "", Path.GetFileName(relative)) || AlertRule.Under(relative, "docs") || AlertRule.Under(relative, "licenses");
        // These belong to the tracing library, but the list of the build does not name them. Network speeds work without them; they are copied so that the installed copy is complete.
        bool Part(string folder, string name) => folder.Equals("amd64", StringComparison.OrdinalIgnoreCase) && name.ToLowerInvariant() is "kerneltracecontrol.dll" or "msdia140.dll" ||
            folder.Length > 0 && name.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase) && known.Contains(name[..^".resources.dll".Length] + ".dll");
        // One folder level is enough for languages, documents and licenses.
        string[] all = [.. Directory.GetFiles(from).Concat(Directory.GetDirectories(from).Where(d => !Path.GetFileName(d).Equals("Data", StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => Directory.GetFiles(d))).Select(f => Path.GetRelativePath(from, f)).Where(Ours)];
        string fresh = to + ".new", old = to + ".old";
        foreach (string left in new[] { fresh, old }) if (Directory.Exists(left)) Directory.Delete(left, true);
        try
        {
            foreach (string file in all)
            {
                string copy = Path.Combine(fresh, file);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(Path.Combine(from, file), copy);
                if (!Same(Path.Combine(from, file), copy)) throw new IOException("A copied file is different. Nothing was installed.");
            }
            if (Directory.Exists(to))
                try { Directory.Move(to, old); }
                catch (IOException) { throw new IOException("Close the installed monitor first, then try again."); }
            try { Directory.Move(fresh, to); }
            catch { if (Directory.Exists(old)) Directory.Move(old, to); throw; }
        }
        catch { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); throw; }
        if (Directory.Exists(old))
        {
            if (keep != null)
            {
                if (Directory.Exists(keep)) Directory.Delete(keep, true);
                Directory.Move(old, keep);
            }
            else Directory.Delete(old, true);
        }
        return all.Length;
    }

    private static bool Same(string a, string b)
    {
        using var one = File.OpenRead(a);
        using var two = File.OpenRead(b);
        return SHA256.HashData(one).AsSpan().SequenceEqual(SHA256.HashData(two));
    }

    public static void Uninstall(bool removeRules)
    {
        if (!Installed) throw new InvalidOperationException("The monitor is not installed.");
        if (removeRules)
        {
            var firewall = new WindowsFirewall();
            foreach (var (id, raw) in firewall.Rules())
                if (FirewallRule.Parse(id, raw) is { Owner: RuleOwner.Monitor } rule)
                {
                    firewall.Remove(id);
                    if (rule.Until != null) firewall.Unschedule(id);
                }
        }
        Helper.Remove();
        foreach (string rest in new[] { UpdateInstall.Real.Staged, UpdateInstall.Real.Previous })
            try { if (Directory.Exists(rest)) Directory.Delete(rest, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        File.Delete(Shortcut);
        Registry.LocalMachine.DeleteSubKeyTree(Key, false);
        // The running program cannot delete itself, so Windows does it a few seconds later.
        string command = $"/d /c ping -n 6 127.0.0.1 >nul & rmdir /s /q \"{Target}\"";
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command)
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })?.Dispose();
    }
}
