using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed record BackupInfo(string Name, DateTimeOffset Time, string Reason, Dictionary<string, string> Rules)
{
    /// <summary>What a restore would do to the rules that are there now.</summary>
    public (int Back, int Gone, int Changed) Against(IReadOnlyDictionary<string, string> now) => (Rules.Keys.Count(id => !now.ContainsKey(id)),
        now.Keys.Count(id => !Rules.ContainsKey(id)), Rules.Count(r => now.TryGetValue(r.Key, out var raw) && !RuleCopy.Same(raw, r.Value)));
}

/// <summary>Complete copies of the firewall rules. Everyone can read them, only administrators can write them.</summary>
public sealed class FirewallBackups(string? folder = null)
{
    private sealed record Saved(DateTimeOffset Time, string Reason, Dictionary<string, string> Rules);
    private const int Keep = 20;
    private readonly bool shared = folder == null;
    public string Folder { get; } = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GPU Process Monitor", "Backups");

    public BackupInfo[] List()
    {
        if (!Directory.Exists(Folder)) return [];
        List<BackupInfo> found = [];
        foreach (string file in Directory.GetFiles(Folder, "*.wfw"))
            try
            {
                if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path.ChangeExtension(file, ".json"))) is { Rules: not null } saved)
                    found.Add(new(Path.GetFileNameWithoutExtension(file), saved.Time, saved.Reason, new(saved.Rules, StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return [.. found.OrderByDescending(b => b.Time)];
    }

    public string Create(IFirewall firewall, string reason)
    {
        Prepare();
        string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"), file = Path.Combine(Folder, name + ".wfw");
        firewall.Export(file);
        if (!File.Exists(file) || new FileInfo(file).Length == 0) throw new IOException("The backup could not be written, so nothing was changed.");
        File.WriteAllText(Path.ChangeExtension(file, ".json"), JsonSerializer.Serialize(new Saved(DateTimeOffset.Now, reason, firewall.Rules())));
        foreach (var old in List().Skip(Keep))
            foreach (string part in new[] { ".wfw", ".json" }) File.Delete(Path.Combine(Folder, old.Name + part));
        return name;
    }

    /// <summary>The backup to restore, after checking that only an administrator can have written it.</summary>
    public BackupInfo Find(string name)
    {
        if (name.Length == 0 || name.Any(c => !char.IsDigit(c) && c != '-')) throw new InvalidDataException("The backup name is not valid.");
        string file = Path.Combine(Folder, name + ".json");
        if (!File.Exists(file)) throw new FileNotFoundException("The backup no longer exists.");
        if (shared && (!Trusted(new DirectoryInfo(Folder).GetAccessControl()) || !Trusted(new FileInfo(file).GetAccessControl()) || new FileInfo(file).LinkTarget != null))
            throw new UnauthorizedAccessException("The backup was not written by an administrator, so it is not used.");
        return List().FirstOrDefault(b => b.Name == name) ?? throw new InvalidDataException("The backup cannot be read.");
    }

    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null), LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static bool Trusted(FileSystemSecurity rights) => rights.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && (owner == Admins || owner == LocalSystem);

    private void Prepare()
    {
        if (!shared) { Directory.CreateDirectory(Folder); return; }
        // A folder that somebody else prepared is moved away, because its files cannot be trusted.
        foreach (string path in new[] { Path.GetDirectoryName(Folder)!, Folder })
        {
            var place = new DirectoryInfo(path);
            if (place.Exists && (place.LinkTarget != null || !Trusted(place.GetAccessControl()))) place.MoveTo(path + ".untrusted-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(true, false);
            rights.SetOwner(Admins);
            const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            rights.AddAccessRule(new(Admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rights.AddAccessRule(new(LocalSystem, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
            if (!Directory.Exists(path)) FileSystemAclExtensions.Create(new DirectoryInfo(path), rights);
            else new DirectoryInfo(path).SetAccessControl(rights);
        }
    }
}
