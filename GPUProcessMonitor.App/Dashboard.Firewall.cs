using System.Diagnostics;
using System.Net;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Changes to Windows Firewall. Each one is explained and confirmed here, then approved in Windows.
public sealed partial class Dashboard
{
    // Tests replace both, so they never reach the real firewall.
    private Func<AdminRequest, Task<AdminResult>> sendAdmin = AdminClient.Send;
    private Func<Dictionary<string, string>> storedRules = () => new WindowsFirewall().Rules();
    private bool adminBusy;
    private int adminChanges;
    private const string NeedsRights = "Needs administrator rights.";

    internal static bool Blockable(string? path) => path != null && Path.IsPathFullyQualified(path) && !RuleGuard.Critical(path);

    private void BlockNetwork(string name, string? path) => _ = ChangeNetwork(true, path, null, name);
    private void BlockAddress(IPAddress ip, ProcessKey key, string name)
    {
        string? path = EntryFor(key)?.Path;
        _ = ChangeNetwork(true, Blockable(path) ? path : null, ip.ToString(), name);
    }
    private void ChangeFromForm(bool block, string? program, string? address)
    {
        if (program != null && !Path.IsPathFullyQualified(program)) throw new InvalidOperationException("A firewall rule needs the full path of the program. Use Browse to choose it.");
        _ = ChangeNetwork(block, program, address, program == null ? "" : Path.GetFileName(program));
    }

    private async Task<bool> ChangeNetwork(bool block, string? path, string? address, string name)
    {
        try
        {
            // Checked before asking, so nobody confirms something that cannot be done.
            if (RuleGuard.Check(NewRule.Create(block, path, address, null)) is { } problem) throw new InvalidOperationException(problem);
            bool self = path != null && path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
            string what = address ?? name;
            string risk = address == null
                ? block ? "It loses all outgoing connections. Sign-in, updates, sync and online play in it can fail. If it is a legitimate program, it may stop working. An update that moves the file escapes the rule."
                    : "It can send and receive data without being stopped. An allow rule does not mean the program is safe. A block rule for the same program still wins."
                : block ? "One address can serve many sites and services, so other features or pages may stop working. The same service may still reach you from another address."
                    : "Data can be sent to this address without being stopped. A block rule still wins.";
            if (self && block) risk = "This is the monitor itself. Ping, route tracing and update checks in it stop working. " + risk;
            if (address != null && block && RuleGuard.OwnNetwork(address)) risk = "This address is in your own network. If it is your router, the internet can stop working. " + risk;
            var choice = ConfirmDialog.Decide(this, $"{(block ? "Block" : "Allow")} {what}{(address != null ? "?" : block ? " from the network?" : " through the firewall?")}", risk,
                NeedsRights + " Undo under Rules. That removes only this rule; your other firewall rules still apply.", block ? address == null ? "Block network" : "Block IP" : "Allow",
                new(Timed: true, OnlyProgram: path == null ? null : Path.GetFileName(path), AskScope: address != null, Option: block && address == null ? "Alert me if this program starts again" : null));
            if (choice == null) return false;
            var rule = NewRule.Create(block, choice.EveryProgram ? null : path, address, choice.Lasts);
            if (Twin(await Task.Run(storedRules), rule) is { } same)
            {
                ShowScreen("Rules");
                await rulesScreen!.Reload(same);
                throw new InvalidOperationException("This monitor already has the same rule. It is selected in the list.");
            }
            if (!await Apply(new(AdminAction.Add, [rule]), rule.Id)) return false;
            if (choice.Option) AlertOnStart(name, path);
            rulesScreen!.CloseForm();
            ShowScreen("Rules");
            rulesScreen.ShowTab("Rules");
            await rulesScreen.Reload(rule.Id);
            await CheckKept(rule.Id);
            return true;
        }
        catch (Exception e) { ShowError(e); return false; }
    }

    private static string? Twin(Dictionary<string, string> stored, NewRule rule) => stored.Select(s => FirewallRule.Parse(s.Key, s.Value))
        .FirstOrDefault(r => r is { Owner: RuleOwner.Monitor, On: true } && r.Action == (rule.Block ? "Block" : "Allow") &&
            string.Equals(r.Program, rule.Program, StringComparison.OrdinalIgnoreCase) && (r.RemoteAddresses.Length == 0 ? null : r.RemoteAddresses[0]) == rule.Address)?.Id;

    private void AlertOnStart(string name, string? path)
    {
        try { if (AlertRule.Create(AlertKind.Starts, path ?? name, null, out _) is { } rule) alertRules.Add(rule); }
        catch (Exception e) { ShowError(e); }
    }

    // One change at a time. False when it was refused or failed.
    private async Task<bool> Apply(AdminRequest request, string? select = null)
    {
        if (adminBusy) throw new InvalidOperationException("Another change is still waiting for an answer.");
        adminBusy = true;
        adminChanges++;
        rulesScreen!.Busy(Environment.IsPrivilegedProcess ? "Changing the firewall…" : "Waiting for your approval in Windows…");
        AdminResult result;
        try { result = await sendAdmin(request); }
        finally
        {
            adminBusy = false;
            if (!IsDisposed) rulesScreen.Busy(null);
        }
        if (IsDisposed) return false;
        if (request.Action is not (AdminAction.Install or AdminAction.Uninstall or AdminAction.InstallHelper or AdminAction.RemoveHelper)) await rulesScreen.Reload(select);
        if (result.Problem != null) MessageBox.Show(this, result.Problem, Text, MessageBoxButtons.OK, result.Done ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return result.Done;
    }

    // Secure Rules can remove a rule moments after it was made.
    private async Task CheckKept(string id)
    {
        int before = adminChanges;
        for (int i = 0; i < 5 && !IsDisposed; i++)
        {
            await Task.Delay(1000);
            var now = await Task.Run(storedRules);
            // A later change by the user explains any difference.
            if (adminChanges != before) return;
            bool there = now.TryGetValue(id, out var raw), on = there && FirewallRule.Parse(id, raw!).On;
            if (on) continue;
            if (IsDisposed) return;
            await rulesScreen!.Reload(id);
            throw new InvalidOperationException($"Another program {(there ? "turned off" : "removed")} the new rule, so it does not work. If Windows Firewall Control has Secure Rules on, authorize the group “{FirewallRule.OwnGroup}” there and try again.");
        }
    }

    private static string Effect(FirewallRule r)
    {
        string who = r.File != null ? Path.GetFileName(r.File) : r.Name;
        return r.Action == "Allow" ? $"Without this rule, {who} may lose network access." : "Without this rule, traffic it blocks may get through.";
    }
    private static string Foreign(FirewallRule r) => r.Owner == RuleOwner.FirewallControl ? " Windows Firewall Control also manages this rule and may change it back." :
        " The app or Windows feature that made this rule may add it again when it updates.";
    private const string BackedUp = NeedsRights + " The monitor saves a backup first. Undo with Back up and restore.";

    private async void SwitchRule(FirewallRule r)
    {
        try
        {
            if (r.Owner != RuleOwner.Monitor && !ConfirmDialog.Ask(this, $"Turn {(r.On ? "off" : "on")} a rule the monitor did not create?",
                (r.On ? Effect(r) : $"This rule will take effect again: {r.Action.ToLowerInvariant()} {r.Name}.") + Foreign(r), BackedUp, r.On ? "Turn off" : "Turn on")) return;
            if (await Apply(new(r.On ? AdminAction.TurnOff : AdminAction.TurnOn, Id: r.Id, Raw: r.Raw), r.Id) && !r.On) await CheckKept(r.Id);
        }
        catch (Exception e) { ShowError(e); }
    }

    private async void DeleteRule(FirewallRule r)
    {
        try
        {
            if (RuleCopy.Lasting(r) is { } reason) throw new InvalidOperationException(reason);
            if (r.Owner != RuleOwner.Monitor && !ConfirmDialog.Ask(this, "Delete a rule the monitor did not create?",
                Effect(r) + Foreign(r) + " Turning it off is safer because you can turn it back on.", BackedUp, "Delete rule")) return;
            await Apply(new(AdminAction.Delete, Id: r.Id, Raw: r.Raw));
        }
        catch (Exception e) { ShowError(e); }
    }

    private void EditRule(FirewallRule r)
    {
        if (RuleCopy.Lasting(r) is { } reason) { ShowError(new InvalidOperationException(reason)); return; }
        var card = new Card([170, -1, 96], 34, 40, 40, 40, 44, 40, -1);
        var head = Label(r.Name, 11, true);
        card.Controls.Add(head, 0, 0);
        card.SetColumnSpan(head, 3);
        TextBox Field(string caption, string value, int row, bool enabled)
        {
            card.Controls.Add(Label(caption), 0, row);
            var box = new TextBox { Text = value, Enabled = enabled, AccessibleName = caption, BackColor = Raised, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new(4) };
            card.Controls.Add(box, 1, row);
            return box;
        }
        card.Controls.Add(Label("Rule"), 0, 1);
        var action = Combo("Rule", "Allow", "Block");
        action.SelectedItem = r.Action;
        card.Controls.Add(action, 1, 1);
        bool file = r.Program != null && r.Service == null && r.Package == null && !r.Program.Equals("System", StringComparison.OrdinalIgnoreCase);
        string before = r.File ?? r.Program ?? "", addresses = string.Join(", ", r.RemoteAddresses);
        var program = Field("Program", before, 2, file);
        card.Controls.Add(new RoundButton("Browse…", () =>
        {
            using var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*", Title = "Choose a program" };
            if (dialog.ShowDialog(this) == DialogResult.OK) program.Text = dialog.FileName;
        }) { Enabled = file, Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 30 }, 2, 2);
        var remote = Field("Addresses on the other side", addresses, 3, true);
        var help = Label("Separate addresses with commas. Empty means any address. Everything else in the rule stays as it is.", 9);
        help.ForeColor = Soft;
        card.Controls.Add(help, 1, 4);
        card.SetColumnSpan(help, 2);
        card.Controls.Add(new RoundButton("Save…", async () =>
        {
            try
            {
                string[] next = [.. remote.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                string path = program.Text.Trim().Trim('"');
                var edit = new RuleEdit(action.Text == r.Action ? null : action.Text, path == before ? null : path,
                    next.SequenceEqual(r.RemoteAddresses, StringComparer.OrdinalIgnoreCase) ? null : next);
                if (RuleGuard.Check(edit, r) is { } problem) throw new InvalidOperationException(problem);
                bool own = r.Owner == RuleOwner.Monitor;
                if (!ConfirmDialog.Ask(this, own ? "Change this rule?" : "Change a rule the monitor did not create?",
                    (edit.Action == "Block" ? "What it allowed before is blocked, so programs may lose network access." : edit.Action == "Allow" ? "What it blocked before can get through." :
                        "Traffic the rule covered before may be treated differently.") + (own ? "" : Foreign(r)), own ? NeedsRights : BackedUp, "Save rule")) return;
                if (!await Apply(new(AdminAction.Edit, Id: r.Id, Raw: r.Raw, Edit: edit), r.Id)) return;
                ClosePage();
            }
            catch (Exception e) { ShowError(e); }
        }, ButtonLook.Primary) { Anchor = AnchorStyles.Left, Width = 110, Height = 32 }, 1, 5);
        OpenPage("Edit rule", card);
    }

    private FirewallBackups backups = new();

    private async void BackupPage()
    {
        var card = new Card([-1], 44, -1, 40);
        var note = Label("A backup holds all Windows Firewall rules. Restoring puts back only rules that are missing or changed. The monitor also makes one before it changes a rule it did not create. The newest 20 are kept.", 9.5f);
        note.ForeColor = Soft;
        card.Controls.Add(note);
        var grid = new ThemedGrid { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Panel, GridColor = Raised, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, AccessibleName = "Backups", Margin = Padding.Empty,
            ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Soft, SelectionBackColor = Theme.Panel, Font = Face(9) },
            DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink, Font = Face(9.5f) } };
        foreach (var (text, weight) in new[] { ("Time", 18), ("Reason", 42), ("Rules", 10), ("If you restore it now", 40) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = text, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        card.Controls.Add(grid);
        var foot = Theme.Layout([-1, 130, 110], -1);
        var state = Label("Reading the backups…", 9.5f);
        foot.Controls.Add(state);
        RoundButton? restore = null;
        async Task Fill()
        {
            var (list, now) = await Task.Run(() => (backups.List(), storedRules()));
            if (card.IsDisposed) return;
            grid.Rows.Clear();
            foreach (var b in list)
            {
                var (back, gone, changed) = b.Against(now);
                grid.Rows[grid.Rows.Add(b.Time.LocalDateTime.ToString("g"), b.Reason, b.Rules.Count.ToString("N0"),
                    back + gone + changed == 0 ? "No rule changes" : $"{back:N0} come back, {changed:N0} change back, {gone:N0} newer")].Tag = b;
            }
            state.Text = list.Length == 0 ? "There is no backup yet." : "";
            restore!.Enabled = list.Length > 0;
        }
        RoundButton Side(string text, Action click) => new(text, click) { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 30, Margin = new(4, 0, 0, 0) };
        foot.Controls.Add(Side("Back up now", async () =>
        {
            try { await Apply(new(AdminAction.Backup)); await Fill(); } catch (Exception e) { ShowError(e); }
        }));
        foot.Controls.Add(restore = Side("Restore…", async () =>
        {
            try
            {
                if (grid.CurrentRow?.Tag is not BackupInfo b) return;
                var (back, gone, changed) = b.Against(await Task.Run(storedRules));
                var choice = ConfirmDialog.Decide(this, $"Restore the firewall rules of {b.Time.LocalDateTime:g}?",
                    $"Missing rules that come back: {back:N0}. Changed rules that change back: {changed:N0}. Rules newer than the backup: {gone:N0}. They stay, unless you remove them below. Removing them can cut off programs allowed since then.",
                    NeedsRights + " The monitor backs up the rules of now first, so you can return to them.", "Restore",
                    new(Option: gone > 0 ? $"Also remove the {gone:N0} newer rules" : null, OptionOn: false));
                if (choice == null) return;
                await Apply(new(AdminAction.Restore, Backup: b.Name, RemoveRules: choice.Option));
                await Fill();
            }
            catch (Exception e) { ShowError(e); }
        }));
        restore.Enabled = false;
        card.Controls.Add(foot);
        OpenPage("Back up and restore", card);
        try { await Fill(); } catch (Exception e) { ShowError(e); }
    }

    private async void ImportRules()
    {
        try
        {
            using var dialog = new OpenFileDialog { Filter = "Rules of this monitor (*.json)|*.json", Title = "Import rules" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (new FileInfo(dialog.FileName).Length > 4 << 20) throw new InvalidDataException("This file is too large to be a rules file.");
            await Import(await File.ReadAllTextAsync(dialog.FileName));
        }
        catch (Exception e) { ShowError(e); }
    }

    private async Task Import(string text)
    {
        var (alerts, rules, skipped) = RuleExchange.Read(text);
        var stored = await Task.Run(storedRules);
        rules = [.. rules.Where(r => Twin(stored, r) == null)];
        if (rules.Length > 500) throw new InvalidDataException("The file has more than 500 firewall rules.");
        string left = skipped > 0 ? $" {skipped:N0} do not fit this PC and are left out." : "";
        if (alerts.Length + rules.Length == 0) throw new InvalidDataException("There is nothing new to import." + left);
        if (!ConfirmDialog.Ask(this, $"Import {alerts.Length:N0} alert rules and {rules.Length:N0} firewall rules?",
            $"{rules.Count(r => r.Block):N0} of the firewall rules block and {rules.Count(r => !r.Block):N0} allow. Blocked programs lose connections, and allowed ones can send data. Only import a file you trust." + left,
            (rules.Length > 0 ? NeedsRights + " " : "") + "You can delete imported rules under Rules.", "Import")) return;
        if (rules.Length > 0 && !await Apply(new(AdminAction.Add, rules))) return;
        alertRules.Import(alerts);
        rulesScreen!.Open();
        if (rules.Length > 0) await CheckKept(rules[0].Id);
    }

    private async void InstallApp()
    {
        try
        {
            if (!ConfirmDialog.Ask(this, "Install in Program Files?", "An installed copy is replaced. Close it first. The background helper restarts if it is installed. This copy stays where it is; you can delete it later.",
                NeedsRights + $" Installs to {Installation.Target} with a Start menu entry. Remove it in Windows Settings under Apps.", "Install")) return;
            if (!await Apply(new(AdminAction.Install))) return;
            if (MessageBox.Show(this, "Installed. Open the installed copy now and close this one?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
            Process.Start(new ProcessStartInfo(Installation.Executable) { UseShellExecute = true })?.Dispose();
            Close();
        }
        catch (Exception e) { ShowError(e); }
    }

    /// <returns>0 when it was uninstalled.</returns>
    internal static int AskUninstall()
    {
        var choice = ConfirmDialog.Decide(ActiveForm, "Uninstall GPU Process Monitor?", "Alerts and monitoring stop. Its firewall rules keep working unless you remove them here, and timed ones still end on time.",
            NeedsRights + " Your settings, alert rules and history stay in your user folder.", "Uninstall", new(Option: "Also remove the firewall rules made by this monitor", OptionOn: false));
        if (choice == null) return 1;
        var result = Task.Run(() => AdminClient.Send(new(AdminAction.Uninstall, RemoveRules: choice.Option))).GetAwaiter().GetResult();
        if (result.Problem != null) MessageBox.Show(result.Problem, "GPU Process Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return result.Done ? 0 : 1;
    }
}
