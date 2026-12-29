using System.Net;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.App;

// The Rules screen, and the alert buttons on the other screens. Nothing here changes the firewall.
public sealed partial class Dashboard
{
    private AlertRuleFile alertRules = new();
    private RulesScreen? rulesScreen;
    // Replaced by tests, so they do not depend on the rules of this PC.
    private Func<FirewallState> readFirewall = FirewallReader.Read;

    private Control BuildRules() => rulesScreen = new(new(() => alertRules, () => behavior, reviews, () => readFirewall(), table.IconFor,
        reason => { ShowScreen("Activity & evidence"); activityScreen!.ShowAlerts(reason); },
        file => OpenLocation(new GpuProcess(new(default, "", file), null, null, [])), UsageLimits,
        () => behavior?.Options ?? preferences.Behavior ?? new(), SaveMonitoring, ShowError,
        new(ChangeFromForm, SwitchRule, DeleteRule, EditRule, BackupPage, ImportRules), NewProgramsPage));

    private void LoadAlertRules()
    {
        alertRules = new(Path.Combine(MonitorStorage.Root, "alert-rules.json"));
        alertRules.Changed += () => behavior?.Use(alertRules.Rules);
        var old = preferences.Behavior;
        if (modern && old != null && (old.RestrictedIps?.Length > 0 || old.RestrictedResources?.Length > 0))
            try
            {
                // The rules are saved first, so nothing is lost if the second step fails.
                alertRules.Import(AlertRule.From(old));
                preferences = preferences with { Behavior = old with { RestrictedIps = "", RestrictedResources = "" } };
                behavior!.Configure(preferences.Behavior!);
                settingsFile?.Save(preferences);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        behavior!.Use(alertRules.Rules);
    }

    private void NewAlert(AlertKind kind, string target, string? program = null)
    {
        ShowScreen("Rules");
        rulesScreen!.New(kind, target, program);
    }

    // Like blocking, an alert for an address starts with only the program that uses it.
    private void AlertAddress(IPAddress ip, ProcessKey key, string name) => NewAlert(AlertKind.Address, ip.ToString(), EntryFor(key)?.Path ?? name);

    private static AlertRule? ConnectAlert(string name, string? path) => AlertRule.Create(AlertKind.Connects, path ?? name, null, out _);
    private bool AlertsOn(string name, string? path) => ConnectAlert(name, path) is { } rule && alertRules.Rules.Any(r => r.On && r.Same(rule));

    private void AlertOnly(string name, string? path)
    {
        try
        {
            if (ConnectAlert(name, path) is not { } rule) return;
            alertRules.Add(rule);
            // The clicked button belongs to the rows that are built again.
            BeginInvoke(ShowSuggestions);
        }
        catch (Exception e) { ShowError(e); }
    }
}
