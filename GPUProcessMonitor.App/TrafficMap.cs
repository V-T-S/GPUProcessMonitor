using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;
using System.Drawing.Drawing2D;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap : Form
{
    private readonly MapCanvas canvas = new();
    private readonly Button traceVisibility;

    private void SetTraceVisibility(bool enabled,bool hidden=false)
    {
        canvas.TracesHidden=enabled && hidden;
        traceVisibility.Enabled=enabled;
        traceVisibility.Text=!enabled?"Trace off":canvas.TracesHidden?"Show traces":"Hide traces";
        traceVisibility.ForeColor=canvas.TracesHidden?Mint:Ink;
        if(links!=null) traceVisibility.Visible=enabled;
        canvas.Invalidate();
    }
    private bool resumeGlobe;
    private readonly Label status = Theme.Label("Loading offline map…", 9);
    private readonly TextBox search = new() { PlaceholderText = "Process, PID, IP, DNS or country",
        BackColor = Raised, ForeColor = Ink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly ThemedGrid grid = new()
    {
        BackgroundColor = Theme.Panel, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
        AllowUserToOrderColumns = true, VirtualMode = true, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, EnableHeadersVisualStyles = false, GridColor = Raised,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
        DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Ink, SelectionBackColor = Selected },
        ColumnHeadersDefaultCellStyle = new() { BackColor = Raised, ForeColor = Soft }
    };
    private sealed record Link(string Name, ProcessKey Key, IpTraffic Ip, Country? Place, string Ports = "");
    private Link[] rows = [];
    private Snapshot? data;
    private WorldData? world;
    private ProcessKey? filter;
    private Country? country;
    private readonly Button countryButton;
    private readonly Dictionary<int,(double? Down, double? Up)> totals = [];
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 42 };
    private readonly Button scope = Theme.Button("All processes");

    public TrafficMap(MapArchive? archive) : this(archive, false) { }

    internal TrafficMap(MapArchive? archive, bool embedded, MapLinks? links = null)
    {
        this.archive = archive;
        this.links = links;
        // The fold-out map uses the rounded buttons of the new window.
        Button Make(string text) => links == null ? Theme.Button(text) : new RoundButton(text);
        traceVisibility = Make("Hide traces");
        clearTrace = Make("Clear route");
        rotation = Make("Auto rotate");
        rotationOptions = Make("1× ▾");
        expand = Make("Full screen");
        play = Make("Replay");
        summary = Make("Totals");
        reload = Make("Refresh");
        countryButton = Make("All countries");
        if (links == null) BuildWindow(embedded);
        else BuildFold(links);
        clearTrace.Click+=(_,_)=>ClearTrace();
        Disposed+=(_,_)=>traceRequest?.Cancel();
        search.TextChanged += (_, _) => RefreshLinks();
        clock.Tick += (_, _) => MotionTick();
        Shown += async (_, _) =>
        {
            if (!embedded && links == null) Theme.DarkTitle(this);
            try
            {
                world = await WorldData.Shared.Value;
                if (IsDisposed) return;
                canvas.World = world;
                RefreshLinks();
                clock.Enabled = canvas.Motion;
            }
            catch (Exception ex) { if (!IsDisposed) status.Text = ex.Message; }
        };
        Disposed += (_, _) => clock.Dispose();
    }

    private void ToggleMotion(Button animate)
    {
        canvas.Motion = !canvas.Motion;
        if(!canvas.Motion) Rotate(false);
        animate.Text = canvas.Motion ? "Pause motion" : "Resume motion";
        clock.Enabled = canvas.Motion;
        canvas.Invalidate();
    }

    private void ApplyView(View v, Button globe, Button animate)
    {
        canvas.Restore(v);
        globe.Text=!v.Globe ? "3D globe" : links==null ? "2D map" : "Flat map";
        lapSeconds=laps.Contains(v.LapSeconds)?v.LapSeconds:40;
        westward=v.Westward;
        startMode=Math.Clamp(v.StartMode,0,2);
        spinOnExpand=v.SpinOnExpand;
        SyncRotationOptions();
        Rotate(v.Globe && (startMode==1 || startMode==0 && v.Rotating));
        if(!rotating) return;
        if(!canvas.Motion) ToggleMotion(animate);
        canvas.OrbitStart();
    }

    private void ToggleGlobe(float ratio=.625f)
    {
        var resume=canvas.Globe && rotating;
        RestoreView(ReadView() with { Globe=!canvas.Globe, Rotating=false, Columns=null, Ratio=ratio });
        if(!canvas.Globe) resumeGlobe=resume;
        else if(resumeGlobe && country==null) Rotate(true);
    }

    private void BuildWindow(bool embedded)
    {
        Text = "GPU Monitor   /   World map";
        StartPosition = FormStartPosition.CenterScreen;
        Font = Face(10);
        BackColor = Background;
        MinimumSize = new(860,590);
        ClientSize = new(1140, Math.Min(800, (Screen.PrimaryScreen?.WorkingArea.Height ?? 850) - 60));
        AutoScaleMode = AutoScaleMode.Dpi;
        var layout = Theme.Layout([-1], 50, 42, embedded ? 80 : 44, -3, 32, -1.8f, 28);
        layout.Padding = embedded ? new(8,4,8,4) : new(12);
        Controls.Add(layout);
        var bar = Theme.Layout(embedded ? [141,-1,114,121,108] : [170,-1,160,146,120], -1);
        bar.Controls.Add(Grip = Theme.Label(embedded ? "⠿ World map" : "World map", embedded ? 13 : 17, true));
        bar.Controls.Add(search);
        scope.Click += (_, _) => ShowProcess(null);
        bar.Controls.Add(scope);
        var animate = Theme.Button("Pause motion");
        animate.Click += (_, _) => ToggleMotion(animate);
        bar.Controls.Add(animate);
        bar.Controls.Add(expand);
        layout.Controls.Add(bar);
        var toolbar = Theme.Layout(embedded ? [-1,82,112,66,0,36,58,36,79] : [-1,104,130,80,0,48,80,48,92], -1);
        countryButton.Click += (_, _) => SelectCountry(null);
        toolbar.Controls.Add(countryButton,0,0);
        var globe = Theme.Button("3D globe");
        globe.AccessibleName = "Map projection";
        toolbar.Controls.Add(globe,1,0);
        toolbar.Controls.Add(rotation,2,0);
        toolbar.Controls.Add(rotationOptions,3,0);
        SetupRotationOptions();
        connections.Visible=false;
        toolbar.Controls.Add(connections,4,0);
        connections.VisibleChanged+=(_,_)=>toolbar.ColumnStyles[4].Width=screen==null?0:LogicalToDeviceUnits(138);
        var less = Theme.Button("−");
        var more = Theme.Button("+");
        var fit = Theme.Button("Fit map");
        var zoom = Theme.Label("100%", 10,true);
        zoom.TextAlign = ContentAlignment.MiddleCenter;
        less.AccessibleName = "Zoom out";
        more.AccessibleName = "Zoom in";
        less.Click += (_, _) => canvas.ZoomBy(.8f);
        more.Click += (_, _) => canvas.ZoomBy(1.25f);
        fit.Click += (_, _) => canvas.ResetView();
        canvas.ZoomChanged += scale => zoom.Text = $"{scale * 100:0}%";
        canvas.Picked += SelectCountry;
        toolbar.Controls.Add(less,5,0);
        toolbar.Controls.Add(zoom,6,0);
        toolbar.Controls.Add(more,7,0);
        toolbar.Controls.Add(fit,8,0);
        layout.Controls.Add(toolbar);
        layout.Controls.Add(HistoryBar(embedded));
        layout.Controls.Add(canvas);
        var legend = Theme.Layout(embedded ? [104,84,-1] : [142,128,-1], -1);
        var down = Theme.Label("●   Download", 10, true);
        down.ForeColor = Mint;
        var up = Theme.Label("●   Upload", 10, true);
        up.ForeColor = Orange;
        legend.Controls.Add(down);
        legend.Controls.Add(up);
        legend.Controls.Add(status);
        layout.Controls.Add(legend);
        float ratio = .625f;
        void Split(float value)
        {
            ratio = Math.Clamp(value,.28f,.82f);
            layout.SuspendLayout();
            layout.RowStyles[3].Height = ratio*100;
            layout.RowStyles[5].Height = (1-ratio)*100;
            layout.ResumeLayout(true);
        }
        var handle = new System.Windows.Forms.Panel { Height=8, Dock=DockStyle.Top, BackColor=Line,
            Cursor=Cursors.HSplit, AccessibleName="Resize map and connections" };
        handle.Paint += (_,e) => e.Graphics.FillRectangle(SystemBrushes.GrayText,handle.Width/2-22,3,44,2);
        handle.MouseMove += (_,e) =>
        {
            if(handle.Capture && e.Button==MouseButtons.Left)
                Split((canvas.Height+e.Y-4f)/Math.Max(1,canvas.Height+grid.Height));
        };
        handle.DoubleClick += (_,_)=>Split(.625f);
        var lower = new System.Windows.Forms.Panel { Dock=DockStyle.Fill, Margin=Padding.Empty };
        lower.Controls.Add(grid);
        lower.Controls.Add(handle);
        ReadView = () => canvas.ReadView(screen==null?ratio:originalRatio) with { Columns=ColumnLayout.Read(grid), Rotating=rotating,
            LapSeconds=lapSeconds,Westward=westward,StartMode=startMode,SpinOnExpand=spinOnExpand };
        RestoreView = v =>
        {
            ApplyView(v,globe,animate);
            if(screen==null) Split(v.Ratio);
            v.Columns?.Apply(grid);
        };
        globe.Click += (_,_)=>ToggleGlobe(ratio);
        resumeMotion=animate.PerformClick;
        clearTrace.Visible=false;
        SetupPresentation(layout,lower,animate,Split,()=>ratio);
        RestoreView(new());
        string[] headers = ["Process","PID","Estimated country","Remote IP","Possible DNS names","IP ↓","IP ↑","Process ↓","Process ↑"];
        int[] widths = [135,60,148,160,225,95,95,105,105];
        for (int i = 0; i < headers.Length; i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = headers[i], FillWeight = widths[i],
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns[7].Visible = grid.Columns[8].Visible = false;
        grid.Columns[7].DefaultCellStyle.ForeColor = Mint;
        grid.Columns[8].DefaultCellStyle.ForeColor = Orange;
        grid.Columns[7].ToolTipText = grid.Columns[8].ToolTipText = "Process total for matching IPs in the selected country";
        if (embedded)
        {
            int[] minimum = [86,58,86,110,108,76,76,80,80];
            foreach (DataGridViewColumn col in grid.Columns) col.MinimumWidth = minimum[col.Index];
            grid.Columns[2].HeaderText = "Country";
            grid.Columns[4].HeaderText = "DNS hints";
        }
        ConnectionDiagnostics.Attach(grid,i=>!InHistory && i<rows.Length ? rows[i].Ip.Ip : null,TraceGlobe);
        grid.RowTemplate.Height = 28;
        grid.ColumnHeadersHeight = 31;
        grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= (InHistory ? historical.Length : rows.Length)) return;
            if (InHistory) { e.Value = HistoryCell(e.RowIndex, e.ColumnIndex); return; }
            var r = rows[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => r.Name, 1 => r.Key.Pid, 2 => r.Place?.Name ?? "Local / unknown",
                3 => LiveLatency.Shared.Display(r.Ip.Ip), 4 => r.Ip.Names.Length == 0 ? "—" : r.Ip.Names,
                5 => ProcessTable.Speed(r.Ip.Down), 6 => ProcessTable.Speed(r.Ip.Up),
                _ => totals.TryGetValue(e.RowIndex,out var sum) ? ProcessTable.Speed(e.ColumnIndex == 7 ? sum.Down : sum.Up) : ""
            };
        };
        grid.CellToolTipTextNeeded += (_,e) =>
        {
            if (!InHistory || e.RowIndex < 0 || e.RowIndex >= historical.Length) return;
            var row = historical[e.RowIndex];
            e.ToolTipText = HistoryTip(row);
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (InHistory)
            {
                if (e.RowIndex >= 0 && e.RowIndex < historical.Length) ShowProcess(historical[e.RowIndex].Key);
                return;
            }
            if (e.RowIndex >= 0 && e.RowIndex < rows.Length && rows[e.RowIndex].Key.Verified)
                ShowProcess(rows[e.RowIndex].Key);
        };
        layout.Controls.Add(lower);
        var note = Theme.Label(embedded ? "Right-click for ping or trace route. Double-click to filter. DNS and locations are estimates." : "Right-click for ping or trace route. Double-click to filter. DNS names and countries are estimates. Shared names count once.   •   Natural Earth / sapics", 9);
        note.ForeColor = Soft;
        var footer=Theme.Layout([104,134,112,-1,116],-1);
        var latency=livePing=LiveLatency.Shared.Toggle(grid);
        void FitIp()=>grid.Columns[3].MinimumWidth=LogicalToDeviceUnits(latency.Checked?190:110);
        latency.CheckedChanged+=(_,_)=>FitIp();
        FitIp();
        footer.Controls.Add(latency);
        footer.Controls.Add(autoTrace);
        traceVisibility.AccessibleName="Toggle trace overlay";
        traceVisibility.Margin=new(3,1,3,1);
        traceVisibility.Click+=(_,_)=>SetTraceVisibility(true,!canvas.TracesHidden);
        footer.Controls.Add(traceVisibility);
        SetTraceVisibility(false);
        footer.Controls.Add(note);
        var actions=new System.Windows.Forms.Panel { Dock=DockStyle.Fill, Margin=Padding.Empty };
        actions.Controls.Add(clearTrace);
        actions.Controls.Add(routeDetails);
        footer.Controls.Add(actions);
        SetupAutoTrace();
        layout.Controls.Add(footer);
    }

    private void SelectCountry(Country? place)
    {
        Rotate(false);
        showRows?.Invoke(place!=null);
        country = place;
        canvas.SelectPlace(place);
        if (links != null) { ShowPlace(); RefreshLinks(); return; }
        countryButton.Text = place == null ? "All countries" : place.Name + "   ×";
        countryButton.ForeColor = place == null ? Ink : Mint;
        grid.Columns[2].Visible = place == null;
        grid.Columns[7].Visible = grid.Columns[8].Visible = place != null;
        if (place != null)
        {
            filter = null;
            scope.Text = "All processes";
            search.Clear();
        }
        RefreshLinks();
        if (grid.RowCount > 0) grid.FirstDisplayedScrollingRowIndex = 0;
    }

    public void ShowProcess(ProcessKey? key)
    {
        filter = key;
        scope.Text = key == null ? "All processes" : $"PID {key.Value.Pid}   ×";
        search.Clear();
        RefreshLinks();
    }

    public void Present(Snapshot frame)
    {
        data = frame;
        // A folded map keeps the newest reading and draws nothing.
        if (InHistory || links != null && !canvas.Visible) return;
        timeText.Text = archive?.Enabled != true ? "Recording off" :
            archive.Error != null ? "Recording error" :
            frame.NetworkSeconds.HasValue ? "●  Recording locally" : "Waiting for rates";
        timeText.ForeColor = frame.NetworkSeconds.HasValue && archive?.Enabled == true && archive.Error == null ? Mint : Soft;
        RefreshLinks();
    }

    private void RefreshLinks()
    {
        if (world == null) return;
        if (InHistory) { DrawHistory(); return; }
        if (data == null) return;
        string term = search.Text.Trim();
        var matches = data.Network.Where(p => filter == null || filter == p.Info.Key)
            .SelectMany(p => IpTraffic.Group(p).Select(ip => new Link(p.Info.Name,p.Info.Key,ip,world.Locate(ip.Ip),links == null ? "" : Ports(p,ip.Ip))))
            .Where(r => country == null || r.Place == country)
            .Where(r => term.Length == 0 || $"{r.Name} {r.Key.Pid} {r.Ip.Label} {r.Place?.Name}".Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Ip.Down + r.Ip.Up).ThenBy(r => r.Ip.Ip).ToArray();
        totals.Clear();
        rows = matches;
        if (links != null)
        {
            ShowConnections();
            canvas.UpdateLinks(rows);
            ObserveRoutes();
            ShowFoldStatus();
            return;
        }
        static double? RateSum(IEnumerable<double?> rates)
        {
            double sum = 0;
            foreach (var rate in rates)
            {
                if (rate == null) return null;
                sum += rate.Value;
            }
            return sum;
        }
        if (country != null)
        {
            var grouped = new List<Link>();
            foreach (var group in matches.GroupBy(r => r.Key).OrderByDescending(g => g.Sum(r => (r.Ip.Down ?? 0)+(r.Ip.Up ?? 0))))
            {
                totals[grouped.Count] = (RateSum(group.Select(r => r.Ip.Down)), RateSum(group.Select(r => r.Ip.Up)));
                grouped.AddRange(group);
            }
            rows = grouped.ToArray();
        }
        int top = grid.FirstDisplayedScrollingRowIndex;
        if(grid.RowCount!=rows.Length) grid.RowCount = rows.Length;
        if (top > 0 && top < rows.Length && grid.Visible && top!=grid.FirstDisplayedScrollingRowIndex) grid.FirstDisplayedScrollingRowIndex = top;
        if(grid.SelectedRows.Count>0) grid.ClearSelection();
        grid.Invalidate();
        canvas.UpdateLinks(rows);
        ObserveRoutes();
        int missing = rows.Count(r => r.Place == null);
        if (country != null)
        {
            status.Text = rows.Length == 0 ? $"No matching connections in {country.Name}" :
                $"{totals.Count} processes    •    {rows.Length} process/IP pairs    •    ↓ {ProcessTable.Speed(RateSum(rows.Select(r => r.Ip.Down)))}    ↑ {ProcessTable.Speed(RateSum(rows.Select(r => r.Ip.Up)))}";
            return;
        }
        status.Text = $"{data.Timestamp.LocalDateTime:T}    •    {rows.Length} process/IP pairs    •    {missing} local or unmapped" +
            (rows.Length > 0 && rows.All(r => r.Ip.Down == null) ? "    •    Rates unavailable" : "");
    }

    private sealed partial class MapCanvas : Control
    {
        private sealed record Flow(Country Target, double Down, double Up);
        private Flow[] flows = [];
        private Bitmap? land;
        private int drawnStyle=-1;
        public bool Motion = true;
        public long? ReplayStart;
        public int ReplayInterval = 1000;
        public WorldData? World;
        internal bool TracesHidden;
        // Only the fold-out map lets a click on a line choose its country.
        internal bool PickLines;
        private readonly List<(PointF[] Points, Country Target)> lines = [];
        private bool ShowRoutes=>!TracesHidden && (destination!=null || Paths!=null);
        public bool Active => ShowRoutes ? Paths is { Length:>0 } || trace.Count>0 : flows.Any(f => f.Down + f.Up > 0);
        public MapCanvas()
        {
            Dock = DockStyle.Fill;
            DoubleBuffered = ResizeRedraw = true;
            SetStyle(ControlStyles.Opaque,true);
            BackColor = Color.FromArgb(13,24,37);
        }
        public void UpdateLinks(Link[] links)
        {
            flows = links.Where(l => l.Place != null).GroupBy(l => l.Place!)
                .Select(g => new Flow(g.Key,g.Sum(l => l.Ip.Down ?? 0),g.Sum(l => l.Ip.Up ?? 0)))
                .OrderByDescending(f => f.Down + f.Up).ToArray();
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (World == null || Height < 80 || Width < 120) { e.Graphics.Clear(BackColor); return; }
            var g = e.Graphics;
            if (land == null || land.Size != Size || drawnStyle!=Theme.Style)
            {
                if(land==null || land.Size!=Size)
                {
                    land?.Dispose();
                    land = new Bitmap(Width, Height);
                }
                using var bg = Graphics.FromImage(land);
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                drawnStyle=Theme.Style;
                bg.Clear(Theme.Style==0 ? BackColor : Background);
                if(Theme.Style!=0)
                {
                    using var nebula=new LinearGradientBrush(ClientRectangle,Color.FromArgb(56,Theme.Style==1?Purple:Mint),Color.Transparent,32);
                    bg.FillRectangle(nebula,ClientRectangle);
                    using var star=new SolidBrush(Color.FromArgb(90,Mint));
                    var random=new Random(711);
                    for(int i=0;i<Width*Height/1700;i++) bg.FillEllipse(star,random.Next(Width),random.Next(Height),1.4f,1.4f);
                }
                using var line = new Pen(Color.FromArgb(25,44,60));
                if (!Globe) for (int x = -180; x <= 180; x += 30) bg.DrawLine(line, Project(new(x,85)), Project(new(x,-60)));
                if (!Globe) for (int y = -60; y <= 80; y += 30) bg.DrawLine(line, Project(new(-180,y)), Project(new(180,y)));
                using var fill = new SolidBrush(Theme.Style==0?Color.FromArgb(39,63,82):Selected);
                using var border = new Pen(Theme.Style==0?Color.FromArgb(65,93,111):Color.FromArgb(160,Theme.Style==1?Purple:Mint), .7f);
                bg.SetClip(new Rectangle(0,0,Width,Height-40));
                if (Globe) PaintGlobe(bg,fill,border);
                else PaintCountries(bg,fill,border);
            }
            g.DrawImageUnscaled(land,0,0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if(Theme.Style==2)
            {
                using var code=new SolidBrush(Color.FromArgb(46,Mint));
                int phase=Motion?(int)(Environment.TickCount64/80%1000000):0;
                for(int x=12;x<Width;x+=29)
                {
                    int y=(x*217+phase*(1+x%3))%Height;
                    for(int k=0;k<5;k++)
                    {
                        int row=y-13*k;
                        if(Globe && Math.Pow(x-Middle.X,2)+Math.Pow(row-Middle.Y,2)<Radius*Radius) continue;
                        g.DrawString(((x+k+phase/7)%2).ToString(),Font,code,x,row);
                    }
                }
            }
            PointF hub = new(Width/2f, Height-31);
            lines.Clear();
            if(!ShowRoutes) foreach (var f in flows.Reverse())
            {
                PointF target = Project(f.Target.Position);
                if (!InView(target)) continue;
                void Route(double speed, Color color, bool inbound)
                {
                    if (speed <= 0) return;
                    float bend = inbound ? -18 : 18;
                    PointF mid = new((hub.X+target.X)*.5f + bend, Math.Max(8,target.Y-36));
                    PointF At(float t)
                    {
                        float u = 1-t;
                        return new(u*u*hub.X+2*t*u*mid.X+t*t*target.X,u*u*hub.Y+2*t*u*mid.Y+t*t*target.Y);
                    }
                    if (PickLines) lines.Add(([.. Enumerable.Range(0,25).Select(i => At(i/24f))],f.Target));
                    var c1 = At(0);
                    using var pen = new Pen(Color.FromArgb(145,color), (float)Math.Clamp(Math.Log10(speed+1)/2,1,4));
                    g.DrawBezier(pen,c1,new PointF((hub.X+2*mid.X)/3,(hub.Y+2*mid.Y)/3),
                        new PointF((target.X+2*mid.X)/3,(target.Y+2*mid.Y)/3), target);
                    if (!Motion) return;
                    float t = ReplayStart.HasValue ?
                        Math.Clamp((Environment.TickCount64-ReplayStart.Value)/(float)ReplayInterval,0,1) :
                        (Environment.TickCount64 % 2300) / 2300f;
                    if(Theme.Style!=0)
                    {
                        for(int n=8;n>=0;n--)
                        {
                            float phase=t-n*.012f;
                            if(phase<0) continue;
                            var tail=At(inbound?1-phase:phase);
                            using var light=new SolidBrush(Color.FromArgb(116-12*n,color));
                            g.FillEllipse(light,tail.X-4,tail.Y-4,8,8);
                        }
                    }
                    var pt = At(inbound ? 1-t : t);
                    using var brush = new SolidBrush(color);
                    g.FillEllipse(brush,pt.X-3,pt.Y-3,6,6);
                }
                Route(f.Down, Mint,true);
                Route(f.Up, Orange,false);
                if(Motion && Theme.Style!=0 && f.Down+f.Up>0)
                {
                    float pulse=(Environment.TickCount64%1450)/1450f;
                    float r=5+pulse*15;
                    using var ring=new Pen(Color.FromArgb((int)(200*(1-pulse)),Mint),1.6f);
                    g.DrawEllipse(ring,target.X-r,target.Y-r,2*r,2*r);
                }
                using var dot = new SolidBrush(f.Down+f.Up > 0 ? Theme.Ink : Theme.Soft);
                g.FillEllipse(dot,target.X-3,target.Y-3,6,6);
            }
            captions.Clear();
            if(!ShowRoutes) foreach (var f in flows.Where(f => InView(Project(f.Target.Position))).Take(12))
            {
                var pt = Project(f.Target.Position);
                var size = TextRenderer.MeasureText(f.Target.Name,Font);
                var box = new Rectangle(Math.Clamp((int)pt.X-size.Width/2,0,Math.Max(0,Width-size.Width)),
                    Math.Max(0,(int)pt.Y-size.Height-5),size.Width,size.Height);
                if (captions.Keys.Any(b => b.IntersectsWith(box))) continue;
                captions[box] = f.Target;
                TextRenderer.DrawText(g,f.Target.Name,Font,box,Ink,Theme.Style==0?BackColor:Theme.Panel);
            }
            if(ShowRoutes)
            {
                DrawTrace(g,hub);
                DrawPaths(g,hub);
            }
            g.FillEllipse(Brushes.White,hub.X-4,hub.Y-4,8,8);
            TextRenderer.DrawText(g,"This PC",Font,new Rectangle(0,Height-24,Width,24),Ink,TextFormatFlags.HorizontalCenter);
        }
        protected override void Dispose(bool disposing) { if (disposing) land?.Dispose(); base.Dispose(disposing); }
    }
}

