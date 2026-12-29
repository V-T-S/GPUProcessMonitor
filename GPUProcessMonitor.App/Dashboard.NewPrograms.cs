using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Programs that no rule covers: notifications, learning mode and the helper that detects them.
public sealed partial class Dashboard
{
    // Tests replace these.
    private Func<bool> administrator = () => Environment.IsPrivilegedProcess;
    private Func<string, string?> publisherOf = Signatures.Publisher;
    private Func<uint?> helperProcess = Helper.Process;
    private Func<Action<BlockedConnection>, bool, IDisposable> listen = null!;
    private int blockedDelay = 3000;

    private readonly object blockedLock = new();
    private readonly Dictionary<string, (BlockedConnection Item, long At)> blockedNew = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> blockedSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<NewProgram> waitingPrograms = [];
    private readonly Queue<NewProgram> notices = [];
    private NewProgramNotice? notice;
    private IDisposable? blockedSource;
    private string? blockedProblem;
    private bool blockedBusy;
    private readonly System.Windows.Forms.Timer blockedTimer = new() { Interval = 1000 };

    private void StartNewPrograms()
    {
        listen = Source;
        blockedTimer.Tick += async (_, _) => await CheckBlocked();
        Disposed += (_, _) => { blockedTimer.Dispose(); blockedSource?.Dispose(); };
        Shown += (_, _) => Listen();
    }

    private IDisposable Source(Action<BlockedConnection> found, bool direct) =>
        // Windows reports device names, which only the monitor turns into a normal path.
        direct ? new BlockedWatch(e => found(e.Connection)) : new HelperClient(Helper.Pipe, () => helperProcess() ?? 0, found).Start();

    /// <summary>Starts or stops listening after a change of the mode or the helper.</summary>
    private void Listen()
    {
        blockedSource?.Dispose();
        blockedSource = null;
        blockedProblem = null;
        blockedTimer.Enabled = preferences.NewPrograms != NewProgramMode.Off;
        if (!blockedTimer.Enabled)
        {
            lock (blockedLock) blockedNew.Clear();
            notices.Clear();
            notice?.Close();
            return;
        }
        // The helper is enough. Without it, administrator rights allow the monitor to listen itself.
        bool helper = helperProcess() > 0;
        if (!helper && !administrator()) return;
        try { blockedSource = listen(Blocked, !helper); }
        catch (Exception e) { blockedProblem = e.Message; }
    }

    // Comes from another thread.
    private void Blocked(BlockedConnection item)
    {
        item = item with { Program = DevicePaths.ToDrive(item.Program) };
        if (item.Program.Length < 4 || item.Program[1] != ':') return;
        lock (blockedLock)
        {
            long now = Environment.TickCount64;
            if (blockedSeen.TryGetValue(item.Program, out long until) && now < until || blockedNew.Count >= 200) return;
            blockedNew.TryAdd(item.Program, (item, now));
        }
    }

    private async Task CheckBlocked()
    {
        ShowNotice();
        if (blockedBusy) return;
        (BlockedConnection Item, long At)[] ready;
        lock (blockedLock)
        {
            // Another program, such as Windows Firewall Control, may be making a rule right now.
            ready = [.. blockedNew.Values.Where(b => Environment.TickCount64 - b.At >= blockedDelay)];
            foreach (var b in ready) blockedNew.Remove(b.Item.Program);
        }
        if (ready.Length == 0) return;
        blockedBusy = true;
        try
        {
            bool learned = false;
            var rules = (await Task.Run(readFirewall)).Rules;
            foreach (var (item, _) in ready)
            {
                bool covered = NewPrograms.Covered(item.Program, rules);
                // A program that was shown is not shown again until the monitor restarts.
                lock (blockedLock) blockedSeen[item.Program] = covered ? Environment.TickCount64 + 300000 : long.MaxValue;
                if (covered || !File.Exists(item.Program)) continue;
                string? publisher = await Task.Run(() => publisherOf(item.Program));
                if (IsDisposed) return;
                var mode = preferences.NewPrograms;
                var step = NewPrograms.Decide(mode, administrator(), publisher, item.Program);
                if (step == NewProgramStep.Allow)
                {
                    var rule = NewRule.Create(false, item.Program, null, null) with { Publisher = publisher };
                    if ((await sendAdmin(new(AdminAction.Add, [rule]))).Done)
                    {
                        learned = true;
                        lock (blockedLock) blockedSeen[item.Program] = Environment.TickCount64 + 300000;
                        continue;
                    }
                }
                if (IsDisposed || step == NewProgramStep.Nothing) return;
                var fresh = new NewProgram(item, publisher, NewPrograms.Why(mode, administrator(), publisher, item.Program));
                waitingPrograms.Insert(0, fresh);
                if (waitingPrograms.Count > 100) waitingPrograms.RemoveAt(100);
                notices.Enqueue(fresh);
            }
            if (IsDisposed) return;
            if (learned) await rulesScreen!.Reload(null);
            ShowNotice();
            rulesScreen!.RefreshNew();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException) { blockedProblem = e.Message; }
        finally { blockedBusy = false; }
    }

    private void ShowNotice()
    {
        // Never over a full-screen game or presentation, nor while a question is open. It waits.
        if (notice != null || notices.Count == 0 || NewProgramNotice.ScreenBusy && ShowInTaskbar || OwnedForms.Any(f => f.Modal)) return;
        var item = notices.Dequeue();
        if (!waitingPrograms.Contains(item)) { ShowNotice(); return; }
        notice = new(item, notices.Count, block => DecideNew(item, block), () => { });
        notice.FormClosed += (_, _) => { notice?.Dispose(); notice = null; };
        notice.Place(ShowInTaskbar);
        notice.Show();
    }

    private async void DecideNew(NewProgram item, bool block)
    {
        RestoreIfHidden();
        if (await ChangeNetwork(block, item.Connection.Program, null, item.Name)) waitingPrograms.Remove(item);
        if (!IsDisposed) rulesScreen!.RefreshNew();
    }

    private void RestoreIfHidden() { if (!Visible || WindowState == FormWindowState.Minimized) RestoreWindow(); }

    private void SetMode(NewProgramMode mode)
    {
        if (preferences.NewPrograms == mode) return;
        Save(preferences with { NewPrograms = mode });
        lock (blockedLock) blockedSeen.Clear();
        Listen();
        rulesScreen!.RefreshNew();
    }

    private async void ChangeHelper(bool install)
    {
        try
        {
            if (install && !ConfirmDialog.Ask(this, "Install the background helper?", "A small Windows service starts with your PC and runs with system rights. It only detects blocked programs: it cannot create, change or delete rules.",
                NeedsRights + " You can remove it here at any time.", "Install helper")) return;
            if (!install && !ConfirmDialog.Ask(this, "Remove the background helper?", "In standard access the monitor no longer notices new programs. Your rules stay as they are.",
                NeedsRights + " You can install it again here.", "Remove helper")) return;
            await Apply(new(install ? AdminAction.InstallHelper : AdminAction.RemoveHelper));
            Listen();
            rulesScreen!.RefreshNew();
        }
        catch (Exception e) { ShowError(e); }
    }

    private Control NewProgramsPage()
    {
        var mode = preferences.NewPrograms;
        bool admin = administrator();
        uint? helper = helperProcess();
        bool blind = !admin && !(helper > 0);
        var scroll = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        ThemedGrid.DarkScroll(scroll);
        int shown = Math.Min(waitingPrograms.Count, 8);
        float list = waitingPrograms.Count == 0 ? 76 : 48 + 40 * shown;
        var page = Theme.Layout([-1], 172, 196, 134, list);
        page.Dock = DockStyle.Top;
        page.Height = LogicalToDeviceUnits((int)(502 + list));
        Label Small(string text)
        {
            var label = Label(text, 9.5f);
            label.ForeColor = Soft;
            return label;
        }

        var choice = new Card([-1], 28, -1, -1, -1);
        choice.Controls.Add(Label("When a program with no rule tries to connect out", 11, true));
        foreach (var (value, name, text) in new[] {
            (NewProgramMode.Learn, "Learning mode", "Automatically allows digitally signed programs. Notifies you only about the others."),
            (NewProgramMode.Notify, "Notify me about every program", "Never creates a rule for you. You choose each time."),
            (NewProgramMode.Off, "Do not notify me", "Programs with no rule stay blocked without a message.") })
        {
            var row = new RadioButton { Text = name + "  –  " + text, AccessibleName = name, Checked = mode == value, Dock = DockStyle.Fill, ForeColor = Ink, Font = Face(10), UseMnemonic = false, AutoEllipsis = true };
            row.CheckedChanged += (_, _) => { if (row.Checked) BeginInvoke(() => SetMode(value)); };
            choice.Controls.Add(row);
        }
        page.Controls.Add(choice);

        var now = new Card([-1], 28, 40, 58, -1);
        now.Controls.Add(Label("What happens now", 11, true));
        now.Controls.Add(Label((admin ? "Administrator: " : "Standard access: ") + (blockedProblem != null ? "New programs cannot be detected. " + blockedProblem
            : mode == NewProgramMode.Off ? "No rules are created and no notifications are shown."
            : blind ? "Blocked programs cannot be detected, so you get no notifications. Install the background helper below, or restart as administrator."
            : mode == NewProgramMode.Notify ? "You are notified about every new program, signed or not. No rules are created automatically."
            : admin ? "Signed programs get an outgoing allow rule automatically. You are notified only about the others."
            : "No rules are created automatically. You are notified about every new program, signed or not."), 9.5f));
        now.Controls.Add(Small("Signed means Windows can verify the file and trusts its publisher. A signed program can still be harmful, so every automatic rule is listed under Rules. Learning mode never overrides a block, and never allows programs that run scripts, such as PowerShell." +
            (rulesScreen?.ControlInstalled == true ? " Windows Firewall Control has its own learning mode. Use only one of them." : "")));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        buttons.Controls.Add(new RoundButton($"Show rules made by learning mode ({rulesScreen?.LearnedCount ?? 0})", () => rulesScreen!.ShowLearned()) { AutoSize = true });
        if (!admin) buttons.Controls.Add(new RoundButton("Restart as administrator…", EnableRates) { AutoSize = true });
        now.Controls.Add(buttons);
        page.Controls.Add(now);

        var service = new Card([-1, 160], 28, 30, -1);
        service.Controls.Add(Label("Background helper", 11, true), 0, 0);
        service.Controls.Add(Label(helper == null ? "Not installed. New programs are detected only when the monitor runs as administrator." : helper > 0 ? "Running. New programs are detected in standard access." : "Installed, but not running.", 9.5f), 0, 1);
        service.Controls.Add(new RoundButton(helper == null ? "Install helper…" : "Remove helper…", () => ChangeHelper(helper == null)) { Dock = DockStyle.Fill, Margin = new(4, 0, 0, 0) }, 1, 1);
        var about = Small("A small Windows service that starts with your PC and tells the monitor when a program is blocked. It never creates, changes or deletes rules. It also installs updates of this app, but only with a correct signature. Notifications appear while the monitor is open or in the system tray.");
        service.Controls.Add(about, 0, 2);
        service.SetColumnSpan(about, 2);
        page.Controls.Add(service);

        var open = new Card([-1, 90, 90], [28, .. Enumerable.Repeat(40f, Math.Max(1, shown))]);
        open.AccessibleName = "Blocked programs without a rule";
        open.Controls.Add(Label($"Blocked since the monitor started ({waitingPrograms.Count})", 11, true), 0, 0);
        if (shown == 0) open.Controls.Add(Small("No program without a rule was blocked."), 0, 1);
        for (int i = 0; i < shown; i++)
        {
            var item = waitingPrograms[i];
            open.Controls.Add(Label($"{item.Name}  ·  {(item.Publisher == null ? "Not signed" : "Signed by " + item.Publisher)}  ·  {item.Connection.Address}  ·  {item.Connection.Time.LocalDateTime:T}", 9.5f), 0, i + 1);
            open.Controls.Add(new RoundButton("Allow…", () => DecideNew(item, false)) { Dock = DockStyle.Fill, Margin = new(4) }, 1, i + 1);
            open.Controls.Add(new RoundButton("Block…", () => DecideNew(item, true), ButtonLook.Danger) { Dock = DockStyle.Fill, Margin = new(4) }, 2, i + 1);
        }
        page.Controls.Add(open);
        scroll.Controls.Add(page);
        return scroll;
    }
}
