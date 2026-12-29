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
        traceVisibility.Visible=enabled;
        canvas.Invalidate();
    }
    private bool resumeGlobe;
    private readonly Label status = Theme.Label("Loading offline map…", 9);
    private readonly TextBox search = new() { PlaceholderText = "Process, PID, IP, DNS or country",
        BackColor = Raised, ForeColor = Ink, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private sealed record Link(string Name, ProcessKey Key, IpTraffic Ip, Country? Place, string Ports = "");
    private Link[] rows = [];
    private Snapshot? data;
    private WorldData? world;
    private ProcessKey? filter;
    private Country? country;
    private readonly Button countryButton;
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 42 };

    internal TrafficMap(MapArchive? archive, MapLinks links)
    {
        this.archive = archive;
        this.links = links;
        static Button Make(string text) => new RoundButton(text);
        traceVisibility = Make("Hide traces");
        clearTrace = Make("Clear route");
        rotation = Make("Auto rotate");
        rotationOptions = Make("1× ▾");
        expand = Make("Full screen");
        play = Make("Replay");
        summary = Make("Totals");
        reload = Make("Refresh");
        countryButton = Make("All countries");
        BuildFold(links);
        clearTrace.Click+=(_,_)=>ClearTrace();
        Disposed+=(_,_)=>traceRequest?.Cancel();
        search.TextChanged += (_, _) => RefreshLinks();
        clock.Tick += (_, _) => MotionTick();
        Shown += async (_, _) =>
        {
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
        globe.Text=!v.Globe ? "3D globe" : "Flat map";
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

    private void ToggleGlobe()
    {
        var resume=canvas.Globe && rotating;
        RestoreView(ReadView() with { Globe=!canvas.Globe, Rotating=false });
        if(!canvas.Globe) resumeGlobe=resume;
        else if(resumeGlobe && country==null) Rotate(true);
    }

    private void SelectCountry(Country? place)
    {
        Rotate(false);
        country = place;
        canvas.SelectPlace(place);
        ShowPlace();
        RefreshLinks();
    }

    public void Present(Snapshot frame)
    {
        data = frame;
        // A folded map keeps the newest reading and draws nothing.
        if (InHistory || !canvas.Visible) return;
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
            .SelectMany(p => IpTraffic.Group(p).Select(ip => new Link(p.Info.Name,p.Info.Key,ip,world.Locate(ip.Ip),Ports(p,ip.Ip))))
            .Where(r => country == null || r.Place == country)
            .Where(r => term.Length == 0 || $"{r.Name} {r.Key.Pid} {r.Ip.Label} {r.Place?.Name}".Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Ip.Down + r.Ip.Up).ThenBy(r => r.Ip.Ip).ToArray();
        rows = matches;
        ShowConnections();
        canvas.UpdateLinks(rows);
        ObserveRoutes();
        ShowFoldStatus();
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
                    lines.Add(([.. Enumerable.Range(0,25).Select(i => At(i/24f))],f.Target));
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

