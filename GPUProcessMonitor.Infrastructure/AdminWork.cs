using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

/// <summary>Carries out one checked change. Runs with administrator rights.</summary>
public sealed class AdminWork(IFirewall firewall, FirewallBackups backups, Func<string, string?>? publisher = null)
{
    public static AdminResult Run(AdminRequest request)
    {
        try
        {
            if (request.Action == AdminAction.Install) { Installation.Install(); return new(true); }
            if (request.Action == AdminAction.InstallHelper) { Helper.Install(); return new(true); }
            if (request.Action == AdminAction.RemoveHelper) { Helper.Remove(); return new(true); }
            if (request.Action == AdminAction.Update) { UpdateInstall.FromFolder(request.Folder ?? "").GetAwaiter().GetResult(); return new(true); }
            if (request.Action == AdminAction.GoBack) { UpdateInstall.Real.StageBack(); UpdateInstall.Real.Launch(back: true); return new(true); }
            if (request.Action == AdminAction.Uninstall) { Installation.Uninstall(request.RemoveRules); return new(true); }
        }
        catch (Exception e) { return new(false, e.Message); }
        return new AdminWork(new WindowsFirewall(), new()).Change(request);
    }

    public AdminResult Change(AdminRequest request)
    {
        try { return new(true, Do(request)); }
        catch (Exception e) { return new(false, e.Message); }
    }

    // Returns a remark for the user, or null.
    private string? Do(AdminRequest request)
    {
        switch (request.Action)
        {
            case AdminAction.Add: Add(request.Rules ?? []); return null;
            case AdminAction.Backup: backups.Create(firewall, "Made by you"); return null;
            case AdminAction.Restore: return Restore(request.Backup ?? "", request.RemoveRules);
        }
        var now = firewall.Rules();
        if (request.Id == null || !now.TryGetValue(request.Id, out var raw)) throw new InvalidOperationException("The rule no longer exists.");
        if (raw != request.Raw) throw new InvalidOperationException("The rule changed in the meantime. Read the rules again and retry.");
        var rule = FirewallReader.Describe(request.Id, raw);
        bool own = rule.Owner == RuleOwner.Monitor;
        if (request.Action == AdminAction.Edit && RuleGuard.Check(request.Edit ?? new(), rule) is { } problem) throw new InvalidOperationException(problem);
        if (request.Action is AdminAction.Edit or AdminAction.Delete && RuleCopy.Lasting(rule) is { } reason) throw new InvalidOperationException(reason);
        if (!own) backups.Create(firewall, $"Before: {request.Action switch { AdminAction.Edit => "edit", AdminAction.Delete => "delete", AdminAction.TurnOff => "turn off", _ => "turn on" }} {rule.Name}");
        switch (request.Action)
        {
            case AdminAction.Edit: firewall.Edit(rule.Id, request.Edit!); break;
            case AdminAction.TurnOn or AdminAction.TurnOff: firewall.Switch(rule.Id, request.Action == AdminAction.TurnOn); break;
            case AdminAction.Delete:
                firewall.Remove(rule.Id);
                if (own && rule.Until != null) firewall.Unschedule(rule.Id);
                break;
            default: throw new InvalidOperationException("Unknown change.");
        }
        return null;
    }

    private void Add(NewRule[] rules)
    {
        if (rules.Length is 0 or > 500) throw new InvalidOperationException("There is nothing to add.");
        foreach (var rule in rules) if (RuleGuard.Check(rule) is { } problem) throw new InvalidOperationException(problem);
        // The file could have been exchanged since the window looked at it.
        foreach (var rule in rules)
            if (rule.Publisher != null && (publisher ?? Signatures.Publisher)(rule.Program!) != rule.Publisher) throw new InvalidOperationException("The signature of the program could not be confirmed.");
        List<NewRule> done = [];
        try
        {
            foreach (var rule in rules)
            {
                done.Add(rule);
                // The end is planned first, so a timed rule can never stay without one.
                if (rule.Until != null) firewall.Schedule(rule);
                firewall.Add(rule);
            }
        }
        catch
        {
            var there = firewall.Rules();
            foreach (var rule in done)
            {
                if (there.ContainsKey(rule.Id)) firewall.Remove(rule.Id);
                if (rule.Until != null) firewall.Unschedule(rule.Id);
            }
            throw;
        }
    }

    // Windows' own import replaces everything or refuses everything, so only the rules that differ are put back.
    private string? Restore(string name, bool removeNewer)
    {
        var saved = backups.Find(name).Rules;
        backups.Create(firewall, "Before: restore");
        var now = firewall.Rules();
        var again = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int ended = 0, skipped = 0;
        foreach (var (id, raw) in saved)
        {
            bool there = now.TryGetValue(id, out var current);
            if (there && RuleCopy.Same(current!, raw)) continue;
            var rule = FirewallRule.Parse(id, raw);
            bool own = rule.Owner == RuleOwner.Monitor;
            if (own && rule.Until <= DateTimeOffset.UtcNow.AddSeconds(30)) ended++;
            else if (there && RuleCopy.OnlySwitched(current!, raw)) firewall.Switch(id, rule.On);
            // Both must be known, so that the present rule can come back if Windows refuses the saved one.
            else if (RuleCopy.Options(id, raw) == null || there && RuleCopy.Options(id, current!) == null) skipped++;
            else
            {
                if (own && rule.Until is { } until && id.StartsWith(NewRule.Prefix, StringComparison.Ordinal))
                    firewall.Schedule(new(id, rule.Action == "Block", rule.Program, rule.RemoteAddresses.FirstOrDefault(), until));
                again[id] = raw;
            }
        }
        if (again.Count > 0) firewall.Recreate(again);
        string[] newer = removeNewer ? [.. now.Keys.Where(id => !saved.ContainsKey(id))] : [];
        if (newer.Length > 0)
        {
            firewall.Remove(newer);
            foreach (string id in newer) if (FirewallRule.Parse(id, now[id]) is { Owner: RuleOwner.Monitor, Until: not null }) firewall.Unschedule(id);
        }
        // Trust only what is stored now.
        var after = firewall.Rules();
        int different = again.Count(r => !after.TryGetValue(r.Key, out var raw) || !RuleCopy.Same(raw, r.Value));
        List<string> notes = [];
        if (ended > 0) notes.Add($"{ended} timed rule{(ended == 1 ? "" : "s")} in the backup had already ended and {(ended == 1 ? "was" : "were")} not restored.");
        if (skipped > 0) notes.Add($"{skipped} rule{(skipped == 1 ? " has" : "s have")} a condition this monitor cannot create exactly and {(skipped == 1 ? "was" : "were")} left as now.");
        if (different > 0) notes.Add($"{different} rule{(different == 1 ? "" : "s")} did not come back exactly as saved. Check them under Rules.");
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }
}
