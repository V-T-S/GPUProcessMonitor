using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using GPUProcessMonitor.Core;
using Microsoft.Win32;

namespace GPUProcessMonitor.Infrastructure;

public sealed record UpdateResult(bool Done, string Version, string? Problem = null, bool Back = false);

/// <summary>Prepares and applies an update next to the installed copy. All folders are in Program Files, so only administrators and Windows can change them.</summary>
public sealed class UpdateInstall(string target, string key, Version current)
{
    public const string ApplySwitch = "--apply-update", AfterSwitch = "--after-update", ResultName = "update-result.json";
    private const string Program = "GPUProcessMonitor.App.exe", Marker = "GPUProcessMonitor.Infrastructure.dll";
    public string Staged => target + ".update";
    public string Previous => target + ".previous";

    public static Version Current { get; } = UpdateManifest.Plain(typeof(UpdateInstall).Assembly.GetName().Version ?? new(1, 0, 0));
    public static UpdateInstall Real => new(Installation.Target, UpdateKey.Public, Current);

    /// <summary>Checks everything before the installed copy is touched.</summary>
    public async Task<UpdateManifest> Stage(byte[] data, string signature, Stream package, CancellationToken stop)
    {
        var manifest = UpdateManifest.Read(data, signature, key);
        manifest.MustBeNewer(current);
        string zip = target + ".update.zip", unpacked = target + ".unpack";
        try
        {
            Clear(unpacked);
            using (var file = new FileStream(zip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                await PackageCopy.Copy(package, file, manifest, null, stop);
                file.Position = 0;
                Unpack(file, unpacked);
            }
            if (VersionOf(unpacked) != manifest.Number) throw new InvalidDataException("The package holds another version than it says.");
            Clear(Staged);
            Directory.Move(unpacked, Staged);
            return manifest;
        }
        finally
        {
            File.Delete(zip);
            Clear(unpacked);
        }
    }

    /// <summary>Uses the kept copy, which was the installed one before the last update.</summary>
    public void StageBack()
    {
        if (!CanGoBack) throw new InvalidOperationException("No previous version is kept.");
        Clear(Staged);
        Installation.CopyProgram(Previous, Staged);
    }

    public bool CanGoBack => File.Exists(Path.Combine(Previous, Program));
    public static Version? PreviousVersion { get { try { return VersionOf(Real.Previous); } catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException) { return null; } } }

    private static Version VersionOf(string folder) => UpdateManifest.Plain(AssemblyName.GetAssemblyName(Path.Combine(folder, Marker)).Version ?? new(0, 0, 0));
    private static void Clear(string folder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    private static void Unpack(Stream file, string folder)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        if (zip.Entries.Count > 5000 || zip.Entries.Sum(e => e.Length) > 1024L << 20 ||
            zip.Entries.Any(e => e.FullName.Contains(':') || e.FullName.Replace('\\', '/').Split('/').Contains("..")))
            throw new InvalidDataException("The package has unsafe content.");
        zip.ExtractToDirectory(folder);
        foreach (string name in new[] { Program, Marker, "GPUProcessMonitor.App.dll", "GPUProcessMonitor.App.deps.json", "GPUProcessMonitor.App.runtimeconfig.json", "GPUProcessMonitor.Core.dll", "coreclr.dll" })
            if (!File.Exists(Path.Combine(folder, name))) throw new InvalidDataException("The package is not a complete build.");
    }

    /// <summary>Starts the prepared copy with the rights of this process. It waits until the monitor has closed.</summary>
    public void Launch(bool back = false)
    {
        var start = new ProcessStartInfo(Path.Combine(Staged, Program)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        start.ArgumentList.Add(ApplySwitch);
        if (back) start.ArgumentList.Add("back");
        using var process = Process.Start(start) ?? throw new IOException("The update did not start.");
    }

    /// <summary>Replaces the installed copy with the prepared one. If anything fails, the old copy works again.</summary>
    /// <param name="closed">Waits until nobody uses the installed copy.</param>
    /// <param name="stopHelper">Returns whether the helper was running.</param>
    public UpdateResult Apply(bool back, Func<bool> closed, Func<bool> stopHelper, Action startHelper)
    {
        string version = "";
        bool helper = false;
        UpdateResult result;
        try
        {
            version = VersionOf(Staged).ToString(3);
            if (!closed()) throw new InvalidOperationException("The monitor is still open. Close it in all accounts and try again.");
            helper = stopHelper();
            Installation.CopyProgram(Staged, target, Previous);
            if (helper)
                try { startHelper(); }
                catch
                {
                    stopHelper();
                    Clear(target);
                    Directory.Move(Previous, target);
                    throw;
                }
            helper = false;
            // The version somebody just left is not kept, so the button cannot swap back and forth.
            if (back) Clear(Previous);
            result = new(true, version, null, back);
        }
        catch (Exception e)
        {
            string problem = e.Message;
            if (helper) try { startHelper(); } catch (Exception again) { problem += " The helper did not start again: " + again.Message; }
            result = new(false, version, problem, back);
        }
        string file = Path.Combine(Staged, ResultName);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(result));
        File.Move(file + ".new", file, true);
        return result;
    }

    /// <summary>The administrator side of <see cref="ApplySwitch"/>.</summary>
    public static int ApplyReal(bool back)
    {
        var real = Real;
        if (!Environment.IsPrivilegedProcess || !AppContext.BaseDirectory.TrimEnd('\\').Equals(real.Staged, StringComparison.OrdinalIgnoreCase)) return 2;
        var result = real.Apply(back, () => WaitClosed(TimeSpan.FromSeconds(90)), () =>
        {
            if (Helper.Process() is not > 0u) return false;
            Helper.Stop();
            return true;
        }, Helper.Start);
        if (!result.Done) return 1;
        using var entry = Registry.LocalMachine.OpenSubKey(Installation.Key, true);
        entry?.SetValue("DisplayVersion", result.Version);
        return 0;
    }

    private static bool WaitClosed(TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            uint helper = Helper.Process() ?? 0;
            bool used = false;
            foreach (var process in Process.GetProcessesByName("GPUProcessMonitor.App"))
                using (process)
                    if (process.Id != Environment.ProcessId && process.Id != helper)
                        try { used |= AlertRule.Under(process.MainModule?.FileName ?? "", Installation.Target); }
                        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { used |= !process.HasExited; }
            if (!used) return true;
            if (clock.Elapsed > limit) return false;
            Thread.Sleep(300);
        }
    }

    /// <summary>Runs with the rights of the user from the prepared copy, and opens the installed one when the change is over.</summary>
    public static int After(TimeSpan? limit = null)
    {
        var clock = Stopwatch.StartNew();
        while (LastResult() == null && clock.Elapsed < (limit ?? TimeSpan.FromMinutes(4))) Thread.Sleep(300);
        if (!Installation.Installed) return 1;
        using var process = Process.Start(new ProcessStartInfo(Installation.Executable) { UseShellExecute = false, WorkingDirectory = Installation.Target });
        return 0;
    }

    /// <summary>The user side: waits for the result while the monitor closes.</summary>
    public static void LaunchAfter()
    {
        var start = new ProcessStartInfo(Path.Combine(Real.Staged, Program)) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        start.ArgumentList.Add(AfterSwitch);
        using var process = Process.Start(start);
    }

    public static UpdateResult? LastResult()
    {
        try { return JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(Path.Combine(Real.Staged, ResultName))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Checks and prepares a package that lies in a folder of the user, then starts the change.</summary>
    public static async Task FromFolder(string folder)
    {
        if (!Installation.Installed) throw new InvalidOperationException("Install the monitor in Program Files first.");
        var (data, signature) = Papers(folder);
        using var package = File.OpenRead(Path.Combine(folder, UpdateManifest.Package));
        await Real.Stage(data, signature, package, CancellationToken.None);
        Real.Launch();
    }

    public static (byte[] Data, string Signature) Papers(string folder)
    {
        foreach (string name in new[] { UpdateManifest.FileName, UpdateManifest.SignatureName })
            if (new FileInfo(Path.Combine(folder, name)) is not { Exists: true, Length: <= UpdateManifest.LargestText })
                throw new InvalidDataException($"The file {name} is missing or damaged. Put it in the same folder as the ZIP.");
        return (File.ReadAllBytes(Path.Combine(folder, UpdateManifest.FileName)), File.ReadAllText(Path.Combine(folder, UpdateManifest.SignatureName)));
    }

    /// <summary>Reads and checks a package completely, without installing anything.</summary>
    public static async Task<UpdateManifest> Check(string folder, string key, Version current)
    {
        var (data, signature) = Papers(folder);
        var manifest = UpdateManifest.Read(data, signature, key);
        manifest.MustBeNewer(current);
        using var package = File.OpenRead(Path.Combine(folder, UpdateManifest.Package));
        if (package.Length != manifest.Size) throw new InvalidDataException("The update package is incomplete or was changed.");
        await PackageCopy.Copy(package, Stream.Null, manifest, null, CancellationToken.None);
        return manifest;
    }
}
