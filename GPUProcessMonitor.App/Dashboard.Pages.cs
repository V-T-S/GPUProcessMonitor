using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Activity, Connections and Compare inside the new window, and the pages that open from a screen.
public sealed partial class Dashboard
{
    private AlertReviews reviews = new();
    private ActivityScreen? activityScreen;
    private PeersView? peersScreen;
    private readonly System.Windows.Forms.Panel compareScreen = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private TableLayoutPanel? openPage;
    // Synthetic collectors must not touch the user's saved layout or reviews.
    private readonly bool ownData;

    private ActivityScreen BuildActivity() => activityScreen = new(new(() => behavior, reviews, EntryFor, () => lastSample, table.IconFor, ShowPeers,
        entry => Change(new GpuProcess(new(entry.Key, entry.Name, entry.Path), null, null, []), null, false),
        path => OpenLocation(new GpuProcess(new(default, "", path), null, null, [])),
        OpenPage, MonitoringSettings, () => ShowScreen("Monitor"), ShowError, FollowMap,
        entry => BlockNetwork(entry.Name, entry.Path)));

    private Entry? EntryFor(ProcessKey key)
    {
        if (lastSample is not { } data) return null;
        var gpu = board?.Processes.FirstOrDefault(p => p.Info.Key == key) ?? data.Adapters.SelectMany(a => a.Processes).FirstOrDefault(p => p.Info.Key == key);
        var net = data.Network.FirstOrDefault(p => p.Info.Key == key);
        var row = data.Ram?.Processes.FirstOrDefault(p => p.Key == key);
        string? name = gpu?.Info.Name ?? net?.Info.Name ?? row?.Name;
        return name == null ? null : new(key, name) { Gpu = gpu, Net = net, SystemRow = row, Ram = row?.WorkingSet, RamPath = row?.Path };
    }

    // The newest process that used this number.
    private (ProcessKey Key, string Name)? ProcessWith(int pid)
    {
        var known = lastSample?.Network.Concat(lastSample.Adapters.SelectMany(a => a.Processes)).Select(p => (p.Info.Key, p.Info.Name))
            .Concat(lastSample.Ram?.Processes.Select(p => (p.Key, p.Name)) ?? []).Where(p => p.Key.Pid == pid)
            .OrderByDescending(p => p.Key.CreatedFileTime ?? 0).Take(1).ToArray() ?? [];
        if (known.Length > 0) return known[0];
        var seen = peers.Where(p => p.Key.Key.Pid == pid).OrderByDescending(p => p.Value.Last).Take(1).ToArray();
        return seen.Length > 0 ? (seen[0].Key.Key, seen[0].Value.Name) : null;
    }

    private void PrepareCompare()
    {
        if (compare == null)
        {
            compare = new CompareWindow(overview, ShowPeers, ownData, ShowMap, true, OpenBehavior, ShowEntry)
                { TopLevel = false, FormBorderStyle = FormBorderStyle.None, MinimumSize = Size.Empty, Dock = DockStyle.Fill, ShowInTaskbar = false };
            FormClosed += (_, _) => compare.SaveEmbeddedLayout?.Invoke();
            compareScreen.Controls.Add(compare);
            compare.Show();
        }
        if (snapshot != null) compare.Present(snapshot, board);
    }

    // One page at a time covers the current screen. The menu and the back button close it.
    private void OpenPage(string title, Control content)
    {
        ClosePage();
        var page = Theme.Layout([-1], 44, -1);
        page.AccessibleName = title;
        var head = Theme.Layout([-1, 270], -1);
        head.Controls.Add(Label(title, 17, true));
        var back = new RoundButton("Back to " + CurrentScreen, ClosePage) { AutoSize = true, Anchor = AnchorStyles.Right };
        head.Controls.Add(back);
        page.Controls.Add(head);
        content.Dock = DockStyle.Fill;
        if (content is Form form)
        {
            form.TopLevel = false;
            form.FormBorderStyle = FormBorderStyle.None;
            form.MinimumSize = Size.Empty;
            form.ShowInTaskbar = false;
            form.FormClosed += (_, _) => { if (openPage == page) ClosePage(); };
        }
        page.Controls.Add(content);
        openPage = page;
        stage.AutoScrollPosition = Point.Empty;
        host.SuspendLayout();
        screens[CurrentScreen].Page.Visible = false;
        host.Controls.Add(page);
        host.ResumeLayout(true);
        if (content is Form child) child.Show();
        back.Focus();
    }

    private void ClosePage()
    {
        if (openPage is not { } page) return;
        openPage = null;
        // Closing stops a running ping or route trace.
        foreach (var form in page.Controls.OfType<Form>().ToArray()) form.Close();
        host.Controls.Remove(page);
        screens[CurrentScreen].Page.Visible = true;
        // The click that closes a page can come from a control inside it.
        if (IsHandleCreated && !Disposing) BeginInvoke(page.Dispose);
        else page.Dispose();
    }

    private void ShowEntry(Entry entry) => OpenPage("Process details", new ProcessDetails(entry, lastSample?.Timestamp, e => ShowPeers($"pid:{e.Key.Pid}"), OpenBehavior));

    private void ShowPing(System.Net.IPAddress address, bool route) => OpenPage(route ? "Trace route" : "Ping", new ConnectionDiagnostics(address, route));

    private void SaveMonitoring(BehaviorOptions settings)
    {
        preferences = CurrentPreferences() with { Behavior = settings };
        behavior?.Configure(settings);
        try { settingsFile?.Save(preferences); } catch (Exception ex) { ShowError(ex); }
    }

    private void MonitoringSettings()
    {
        ShowScreen("Rules");
        rulesScreen!.ShowTab("Monitoring & response");
    }

    private long notedAlerts, checkedAlerts;
    private OperationEvent? announcedLast;
    private bool openAlerts;

    internal static (string Title, string Text) Notice(OperationEvent[] news)
    {
        static string Line(OperationEvent e) => $"{e.Process}: {(e.Reason ?? e.Operation).Replace("Alert rule: ", "")}";
        string text = string.Join(Environment.NewLine, news.Take(3).Select(Line)) + (news.Length > 3 ? $"{Environment.NewLine}and {news.Length - 3} more" : "");
        // Windows cuts off or refuses longer texts.
        return (news.Length == 1 ? "Alert: " + (news[0].Process.Length > 50 ? news[0].Process[..50] : news[0].Process) : $"{news.Length} new alerts", text.Length > 250 ? text[..249] + "…" : text);
    }

    private void OpenAnnounced()
    {
        RestoreWindow();
        if (!openAlerts) return;
        openAlerts = false;
        ShowScreen("Activity & evidence");
        if (announcedLast is { } e) activityScreen!.ShowAlerts(e.Reason ?? e.Operation);
        else activityScreen!.ShowAlerts("");
    }
    private Task? fileCheck;

    // An alert is announced only after the ignored program files were compared again.
    private void AnnounceAlerts(BehaviorMonitor monitor)
    {
        if (fileCheck is { IsCompleted: false }) return;
        if (fileCheck != null && checkedAlerts > notedAlerts)
        {
            var fresh = monitor.AlertsAfter(notedAlerts);
            if (!fresh.Any(e => reviews.State(e) == AlertState.ToReview)) notedAlerts = checkedAlerts;
            else if (tray.Visible && Environment.TickCount64 >= nextBalloon)
            {
                notedAlerts = checkedAlerts;
                OperationEvent[] news;
                // Without the saved list the user can be told twice, which is better than not at all.
                try { news = reviews.Announce(fresh); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { news = fresh; }
                if (news.Length > 0)
                {
                    nextBalloon = Environment.TickCount64 + 10000;
                    var (title, text) = Notice(news);
                    announcedLast = news.Length == 1 ? news[0] : null;
                    openAlerts = true;
                    tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Warning);
                }
            }
        }
        checkedAlerts = monitor.AlertCount;
        fileCheck = Task.Run(() =>
        {
            // Not being able to save the change is not a reason to stop checking.
            try { reviews.CheckFiles(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
    }
}
