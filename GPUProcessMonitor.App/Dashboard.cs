using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard : Form
{
    private readonly Sampling sampler;
    private readonly DefenderHistory defender = new();
    private readonly GpuReview review = new();
    private Finding[] findings = [];
    private readonly Button risks = Button("AV-Scan");
    private readonly CancellationTokenSource stop = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly ComboBox devices = Combo("Adapter"), interval = Combo("Sampling interval", "1 sec", "2 sec", "5 sec", "10 sec"),
        filter = Combo("Process filter", "All processes", "GPU active", "Using memory", "Verified PID", "Network · all PIDs");
    private readonly Button enableRates = Button("Enable rates…");
    private readonly Button pause = Button("Pause");
    private readonly Label live = Label("Starting", 9, true), status = Label("Connecting to Windows GPU counters…", 9),
        count = Label("Processes", 12, true), name = Label("Select a process", 11, true), identity = Label("", 9),
        path = Label("", 9), details = Label("", 9.5f), section = Label("PROCESS DETAILS", 9, true);
    private readonly MetricCard gpu = new("GPU UTILIZATION", Mint), dedicated = new("DEDICATED MEMORY", Blue),
        shared = new("SHARED MEMORY", Purple);
    private readonly TextBox search = new() { PlaceholderText = "Name, PID, IP, DNS or engine", BackColor = Raised, ForeColor = Ink,
        BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new(4) };
    private readonly ProcessTable table = new();
    private readonly ToolTip hints = new() { AutoPopDelay = 18000 };
    private readonly Icon logo = Logo();
    private Snapshot? snapshot, lastSample;
    private Adapter? board;
    private bool changing, adapterChosen;
    private readonly bool modern;
    private readonly ComboBox palette = Combo("Color theme", Theme.Names);
    internal bool NetworkRatesDisplayed { get; private set; }
    public bool Rendered => snapshot != null && chart.Rendered;
    private Task? worker;
    private static readonly int[] Intervals = [1000, 2000, 5000, 10000];

    public Dashboard(ICollector source, SettingsFile? settings = null, string? layoutFile = null, bool modern = false)
    {
        this.modern = modern;
        ownData = settings != null && source is WindowsCollector;
        if (modern && ownData) reviews = new(Path.Combine(MonitorStorage.Root, "alert-review.json"));
        sampler = new(source);
        settingsFile = settings;
        profilePath = layoutFile;
        SuspendLayout();
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "GPU Process Monitor";
        Icon = logo;
        StartPosition = FormStartPosition.CenterScreen;
        Font = Face(10);
        BackColor = Background;
        ForeColor = Ink;
        MinimumSize = new(970, 630);
        ClientSize = new(1340, 792);
        enableRates.Click += (_, _) => EnableRates();
        connections.Click += (_, _) => ShowPeers("");
        risks.Click += (_, _) => ShowSecurity();
        compareButton.Click += (_, _) => ShowCompare();
        fullButton.Click += (_, _) => ToggleFull();
        chart.HandleCreated += (_, _) => PlotHistory();
        ConfigureCharts();
        if (modern) BuildModern();
        else BuildClassic();
        ResumeLayout(true);
        devices.SelectedIndexChanged += (_, _) => { if (changing) return; adapterChosen = true; ShowBoard(); };
        interval.SelectedIndexChanged += (_, _) => sampler.Interval = Intervals[interval.SelectedIndex];
        search.TextChanged += (_, _) => PresentRows();
        filter.SelectedIndexChanged += (_, _) =>
        {
            if (filter.SelectedIndex == 4) mode.SelectedIndex = 2;
            else if (mode.SelectedIndex == 2) mode.SelectedIndex = 0;
            PresentRows();
        };
        table.SortChanged += PresentRows;
        table.SelectionChanged += (_, _) => { if (!table.Updating) ShowProcess(); };
        // The selection can change just before the current row does.
        if (modern) table.CurrentCellChanged += (_, _) => { if (!table.Updating) ShowProcess(); };
        pause.Click += (_, _) => Toggle();
        hints.SetToolTip(status, "Click for diagnostics");
        status.Cursor = Cursors.Hand;
        status.Click += (_, _) => ShowDiagnostics();
        timer.Tick += (_, _) => TickFrame();
        Shown += (_, _) =>
        {
            DarkTitle(this);
            worker = Task.WhenAll(sampler.RunAsync(stop.Token), sensors.RunAsync(stop.Token));
            table.Focus();
            timer.Start();
        };
        ConfigureActions();
        InitializeBehavior(source);
        if (modern) ReadyModern();
        palette.SelectedIndex=Math.Clamp(preferences.ColorTheme,0,Theme.Names.Length-1);
        Theme.Choose(palette.SelectedIndex,this);
        palette.SelectedIndexChanged+=(_,_)=>{
            if(palette.SelectedIndex<0) return;
            Theme.Choose(palette.SelectedIndex,this);
            ShowTheme();
            PlotHistory();
            preferences=preferences with { ColorTheme=palette.SelectedIndex };
            try { settingsFile?.Save(CurrentPreferences()); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            { MessageBox.Show(this,ex.Message); }
        };
        if (settingsFile != null)
        {
            archive = new MapArchive(MapArchive.Folder, preferences.MapHistory);
            sampler.Sampled += archive.Record;
        }
    }

    private void ShowDiagnostics()
    {
        string text = snapshot == null ? status.Text :
            snapshot.NetworkStatus + Environment.NewLine + string.Join(Environment.NewLine, snapshot.Diagnostics.Concat(snapshot.Adapters.Select(a =>
                $"{a.Device.Name}   {a.Device.Id}   {a.Engines.Length} engines")));
        if (modern) OpenPage("Counter diagnostics", ActivityScreen.TextPage(text));
        else MessageBox.Show(this, text, "Counter diagnostics");
    }

    private void BuildClassic()
    {
        Padding = new(14, 10, 14, 6);
        var root = Theme.Layout([-1], 50, -1, 30);
        var standard = Theme.Layout([-1], 112, -42, 48, -58);
        standard.Name = "Standard";
        pages.Controls.Add(standard);
        var bar = Theme.Layout([38, 136, -1, 132, 74, 76, 75, 94, 88, 142, 82], -1);
        bar.Controls.Add(new PictureBox { Image = logo.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
            Dock = DockStyle.Fill, Margin = new(4, 9, 8, 9) });
        bar.Controls.Add(Label("GPU Monitor", 14, true));
        bar.Controls.Add(devices);
        bar.Controls.Add(palette);
        live.TextAlign = ContentAlignment.MiddleCenter;
        bar.Controls.Add(live);
        bar.Controls.Add(interval);
        bar.Controls.Add(pause);
        bar.Controls.Add(risks);
        
        bar.Controls.Add(compareButton);
        fullButton.ForeColor = Mint;
        bar.Controls.Add(fullButton);
        bar.Controls.Add(options);
        root.Controls.Add(bar);
        root.Controls.Add(pages);
        var cards = Theme.Layout([-1, -1, -1], -1);
        cards.Controls.Add(gpu);
        cards.Controls.Add(dedicated);
        cards.Controls.Add(shared);
        standard.Controls.Add(cards);
        standard.Controls.Add(Charts());
        var tools = Theme.Layout([-1, 57, 165, 165, 118, 108, 84], -1);
        count.Padding = new(4, 0, 0, 0);
        tools.Controls.Add(count);
        var find = Label("Search", 9);
        find.ForeColor = Soft;
        find.TextAlign = ContentAlignment.MiddleRight;
        tools.Controls.Add(find);
        tools.Controls.Add(search);
        tools.Controls.Add(filter);
        tools.Controls.Add(connections);
        var map = Theme.Button("World map");
        map.Click += (_, _) => ShowMap(null);
        tools.Controls.Add(map);
        tools.Controls.Add(export);
        standard.Controls.Add(tools);
        var body = Theme.Layout([-1, 288], -1);
        body.Padding = new(4, 0, 4, 0);
        body.Controls.Add(table);
        var inspector = Theme.Layout([-1], 22, 30, 22, 40, -1, 42);
        inspector.BackColor = Theme.Panel;
        inspector.Padding = new(14, 12, 14, 10);
        inspector.Margin = new(10, 0, 0, 0);
        section.ForeColor = Mint;
        identity.ForeColor = path.ForeColor = status.ForeColor = Soft;
        path.TextAlign = details.TextAlign = ContentAlignment.TopLeft;
        inspector.Controls.Add(section);
        inspector.Controls.Add(name);
        inspector.Controls.Add(identity);
        inspector.Controls.Add(path);
        inspector.Controls.Add(details);
        inspector.Controls.Add(actions);
        body.Controls.Add(inspector);
        standard.Controls.Add(body);
        status.Padding = new(4, 0, 0, 0);
        var footer = Theme.Layout([-1, 160], -1);
        enableRates.Visible = false;
        enableRates.Margin = new(2,1,2,1);
        enableRates.ForeColor = Orange;
        footer.Controls.Add(status);
        footer.Controls.Add(enableRates);
        root.Controls.Add(footer);
        Controls.Add(root);
    }

    private void ShowCompare()
    {
        if (modern) { ShowScreen("Compare"); return; }
        if (compare is null || compare.IsDisposed)
        {
            compare = new CompareWindow(overview, ShowPeers, settingsFile != null, ShowMap, activity: OpenBehavior);
            if (!ShowInTaskbar) { compare.StartPosition = FormStartPosition.Manual; compare.Location = Location; }
            compare.Show(this);
            if (snapshot != null) compare.Present(snapshot, board);
        }
        if (compare.WindowState == FormWindowState.Minimized) compare.WindowState = FormWindowState.Normal;
        compare.Activate();
    }

    private void Toggle()
    {
        sampler.Paused = !sampler.Paused;
        sensors.Enabled = sensorSwitch.Checked && !sampler.Paused;
        pause.Text = sampler.Paused ? "Resume" : "Pause";
        ShowPaused();
        ShowStatus();
    }

    private readonly Queue<Overview> overview = new();
    private readonly Button compareButton = Theme.Button("Compare");
    public void OpenCompare(bool all = false)
    {
        ShowCompare();
        if (all) compare?.ShowAllPanels();
    }
    private CompareWindow? compare;
    private readonly MapArchive? archive;
    private TrafficMap? trafficMap;
    internal void ShowMap(ProcessKey? key)
    {
        if (modern)
        {
            var map = OpenMap();
            if (key is { } chosen) map.Pin(chosen, NameOf(chosen));
            else map.ShowEveryProcess();
            return;
        }
        if (trafficMap == null || trafficMap.IsDisposed)
        {
            trafficMap = new TrafficMap(archive);
            if (!ShowInTaskbar)
            {
                trafficMap.StartPosition = FormStartPosition.Manual;
                trafficMap.ShowInTaskbar = false;
                trafficMap.Location = Location;
            }
            trafficMap.Show(this);
        }
        if (trafficMap.WindowState == FormWindowState.Minimized) trafficMap.WindowState = FormWindowState.Normal;
        trafficMap.ShowProcess(key);
        if (lastSample != null) trafficMap.Present(lastSample);
        trafficMap.Activate();
    }

    private void TickFrame()
    {
        UpdateBehavior();
        if (sampler.Paused || sampler.Latest is not { } data || ReferenceEquals(data, snapshot)) return;
        if (!ReferenceEquals(lastSample, data))
        {
            lastSample = data;
            behavior?.ObserveSnapshot(data);
            history.Add(data, sampler.Interval);
            overview.Enqueue(new Overview(data));
            while (overview.Count > 15000 || data.Timestamp - overview.Peek().Time > TimeSpan.FromHours(1)) overview.Dequeue();
            LiveLatency.Shared.Observe(data);
            TrackPeers(data);
            if (inFull) fullMap?.Present(data);
            if (trafficMap is { IsDisposed: false }) trafficMap.Present(data);
            if (preferences.LogNetwork) (trafficLog ??= new TrafficLog(TrafficLog.Folder)).Record(data);
            defender.Refresh();
            findings = review.Check(data, sampler.Interval, defender.Files);
            if (CurrentScreen == "Scan & update") refreshScan();
            risks.Text = $"AV-Scan ({findings.Length + (behavior?.AlertCount ?? 0)})";
            risks.ForeColor = findings.Length > 0 || (behavior?.AlertCount ?? 0) > 0 ? Orange : Ink;
            if (modern) UpdateSuggestions(data);
            Notify(data);
        }
        if (WindowState == FormWindowState.Minimized)
        {
            if (!modern && compare is { IsDisposed: false }) compare.Present(data, data.Adapters.FirstOrDefault(a => a.Device.Id == board?.Device.Id));
            return;
        }
        snapshot = data;
        changing = true;
        try
        {
            var labels = data.Adapters.Select((a, i) => $"GPU {i}    {a.Device.Name}").ToArray();
            if (!devices.Items.Cast<string>().SequenceEqual(labels))
            {
                devices.Items.Clear();
                devices.Items.AddRange(labels);
                int index = Array.FindIndex(data.Adapters.ToArray(), a => a.Device.Id == board?.Device.Id);
                if (labels.Length > 0) devices.SelectedIndex = Math.Max(0, index);
            }
            // Virtual display adapters can be listed first without any readings. Start on the busiest real one.
            if (!adapterChosen && data.Adapters.Any(a => a.Dedicated > 0))
            {
                adapterChosen = true;
                devices.SelectedIndex = data.Adapters.IndexOf(data.Adapters.MaxBy(a => a.Dedicated ?? 0)!);
            }
        }
        finally { changing = false; }
        ShowBoard();
    }

    public void OpenNetwork() => filter.SelectedIndex = 4;

    private void ShowStatus()
    {
        var error = archive?.Error ?? trafficLog?.Error ?? snapshot?.Diagnostics.FirstOrDefault();
        live.Text = sampler.Paused ? "Ⅱ  Paused" : error == null ? "●  Live" : "●  Check";
        live.ForeColor = sampler.Paused ? Soft : error == null ? Mint : Orange;
        enableRates.Visible = snapshot?.NetworkStatus.StartsWith("Network rates need elevated", StringComparison.Ordinal) == true;
        status.ForeColor = error == null && !enableRates.Visible ? Soft : Orange;
        if (filter.SelectedIndex == 4 && snapshot != null && error == null)
        {
            var measured = snapshot.Network.Where(p => p.DownloadBps.HasValue && p.UploadBps.HasValue).ToArray();
            status.Text = measured.Length == 0 ? snapshot.NetworkStatus :
                $"Measured PIDs   {measured.Length}    •    Down   {ProcessTable.Speed(measured.Sum(p => p.DownloadBps))}    •    Up   {ProcessTable.Speed(measured.Sum(p => p.UploadBps))}    •    {snapshot.NetworkStatus}";
            return;
        }
        if (snapshot != null) status.Text = $"{snapshot.Timestamp.LocalDateTime:HH:mm:ss}    •    " +
            (error ?? $"Windows GPU counters online    •    {board?.Device.Id}    •    {board?.Engines.Length} engines    •    {snapshot.NetworkStatus}");
    }

    private void ShowBoard()
    {
        board = devices.SelectedIndex >= 0 ? snapshot?.Adapters[devices.SelectedIndex] : null;
        if (snapshot != null && compare is { IsDisposed: false } && (!modern || compare.Visible)) compare.Present(snapshot, board);
        if (inFull && snapshot != null) fullResources?.Present(snapshot, board);
        gpu.ShowValue(Rate(board?.Utilization), board?.Engines.Length > 0 ?
            $"Busiest engine   {board.Engines[0].Engine}" : "Waiting for engine data", board?.Utilization / 100);
        static void Display(MetricCard card, long? value, long? capacity) =>
            card.ShowValue(Memory(value), capacity > 0 ? $"of {capacity / 1073741824d:N2} GiB" : "Capacity unavailable",
                capacity > 0 ? (double?)value / capacity : null);
        Display(dedicated, board?.Dedicated, board?.Device.DedicatedCapacity);
        Display(shared, board?.Shared, board?.Device.SharedCapacity);
        ShowTraffic();
        ShowEngines();
        PresentRows();
    }

    private void PresentRows()
    {
        ShowStatus();
        table.Present(board, search.Text.Trim(), filter.SelectedIndex, snapshot);
        if (filter.SelectedIndex == 4 && !NetworkRatesDisplayed)
        {
            for (int i = 0; i < Math.Min(8, table.RowCount); i++)
            {
                if (table.Rows[i].Cells[7].FormattedValue is string down &&
                    table.Rows[i].Cells[8].FormattedValue is string up &&
                    down.EndsWith("B/s") && up.EndsWith("B/s") && (down != "0 B/s" || up != "0 B/s"))
                {
                    NetworkRatesDisplayed = true;
                    break;
                }
            }
        }
        if (snapshot != null) hints.SetToolTip(table, snapshot.NetworkStatus);
        count.Text = filter.SelectedIndex == 4 ? $"Network   {table.ProcessCount}" : $"Processes   {table.RowCount}";
        ShowProcess();
    }

    private void ShowProcess()
    {
        if (!inFull) PlotHistory();
        if (modern) FollowMap();
        var p = table.Selected;
        actions.Enabled = p != null;
        name.Text = p?.Info.Name ?? "No matching process";
        identity.Text = p == null ? "" : $"PID {p.Info.Key.Pid}    •    " + (p.Info.Key.CreatedFileTime is long t
            ? $"Started {DateTime.FromFileTime(t):g}" : "Identity restricted");
        path.Text = p == null ? "" : p.Info.Path ?? "Path unavailable";
        hints.SetToolTip(path, path.Text);
        details.Text = p == null ? "" : filter.SelectedIndex == 4 ?
            $"Download   {ProcessTable.Speed(p.DownloadBps)}\nUpload   {ProcessTable.Speed(p.UploadBps)}\nEstablished TCP   {p.TcpConnections?.ToString() ?? "—"}\nEndpoints   {p.Peers.Length}" :
            $"GPU   {Rate(p.Utilization)}\nDedicated   {Memory(p.Dedicated)}\nShared   {Memory(p.Shared)}\n↓ {ProcessTable.Speed(p.DownloadBps)}    ↑ {ProcessTable.Speed(p.UploadBps)}\n" +
            string.Join("\n", p.Engines.Take(2).Select(e => $"{e.Engine}    {Rate(e.Percent)}"));
        if (modern) ShowSelected(p);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !stop.IsCancellationRequested)
        {
            timer.Dispose();
            if (trafficLog != null) trafficLog.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            stop.Cancel();
            // The worker owns the ETW session. Let it stop tracing before the UI thread exits.
            if (worker != null)
            {
                try { worker.Wait(TimeSpan.FromSeconds(3)); }
                catch (AggregateException) { }
                _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
            }
            else stop.Dispose();
            behaviorWindow?.Close();
            behavior?.Dispose();
            LiveLatency.Shared.Stop();
            archive?.Dispose();
            tray.Visible = false;
            tray.Dispose();
            trayMenu.Dispose();
            processMenu.Dispose();
            hints.Dispose();
            logo.Dispose();
        }
        base.Dispose(disposing);
    }
}

