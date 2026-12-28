using System.Drawing.Drawing2D;
using System.Net;
using System.Net.NetworkInformation;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly Button clearTrace;
    private CancellationTokenSource? traceRequest;
    private sealed record RouteHop(int Number,string Address,string Time,Country? Place);

    private void ClearTrace()
    {
        traceRequest?.Cancel();
        traceRequest=null;
        canvas.ResetTrace(null);
        clearTrace.Visible=false;
        SetTraceVisibility(false);
        refreshDetails?.Invoke();
    }

    internal void TraceGlobe(IPAddress destination)=>RunTrace(destination,true);

    private async void RunTrace(IPAddress destination,bool globe)
    {
        autoTrace.Checked=false;
        ClearTrace();
        if(InHistory) period.SelectedIndex=0;
        using var request=new CancellationTokenSource();
        traceRequest=request;
        var token=request.Token;
        try
        {
            var geography=await WorldData.Shared.Value;
            if(token.IsCancellationRequested || IsDisposed) return;
            SelectCountry(null);
            if(links==null) ShowProcess(null);
            var target=geography.Locate(destination.ToString());
            var center=target?.Position??new PointF(0,14);
            if(!globe) center=new(0,14);
            int previousMode=startMode;
            RestoreView(ReadView() with { Globe=globe,Zoom=1,X=center.X,Y=center.Y,Columns=null,Rotating=false,StartMode=2 });
            startMode=previousMode;
            SyncRotationOptions();
            Rotate(false);
            clearTrace.Visible=true;
            SetTraceVisibility(true);
            if(!canvas.Motion) resumeMotion?.Invoke();
            canvas.ResetTrace(destination.ToString());
            canvas.FrameDestination(target);
            refreshDetails?.Invoke();
            await CollectRoute(destination,geography,hop=>{ canvas.AddHop(hop); refreshDetails?.Invoke(); },token);
        }
        catch(OperationCanceledException) { }
        catch(Exception e) when(e is PingException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            if(!token.IsCancellationRequested && !IsDisposed) canvas.ResetTrace("Unavailable · "+e.GetBaseException().Message);
        }
        finally
        {
            if(traceRequest==request) { traceRequest=null; canvas.FinishTrace(); if(!IsDisposed) refreshDetails?.Invoke(); }
        }
    }

    private static async Task<(PingReply Reply,double Elapsed)> MeasureHop(Ping probe,IPAddress destination,int number,CancellationToken token)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var answer=await probe.SendPingAsync(destination,TimeSpan.FromMilliseconds(1500),
            new byte[32],new PingOptions(number,false),token).ConfigureAwait(false);
        return (answer,watch.Elapsed.TotalMilliseconds);
    }

    private static async Task CollectRoute(IPAddress destination,WorldData geography,Action<RouteHop> publish,CancellationToken token)
    {
        using var probe=new Ping();
        for(int number=1;number<=30;number++)
        {
            var (answer,elapsed)=await MeasureHop(probe,destination,number,token);
            token.ThrowIfCancellationRequested();
            bool reached=answer.Status==IPStatus.Success;
            bool transit=answer.Status==IPStatus.TtlExpired;
            string address=answer.Status==IPStatus.TimedOut?"No reply":answer.Address?.ToString()??"Unknown";
            string time=reached?(answer.RoundtripTime==0?"<1 ms":$"{answer.RoundtripTime} ms"):
                transit?$"~{elapsed:F1} ms":answer.Status==IPStatus.TimedOut?"":answer.Status.ToString();
            publish(new(number,address,time,geography.Locate(address)));
            if(reached || !transit && answer.Status!=IPStatus.TimedOut) break;
            await Task.Delay(250,token);
        }
    }

    private Action? resumeMotion;

    private sealed partial class MapCanvas
    {
        private readonly List<RouteHop> trace=[];
        private string? destination;
        private long phaseStart, paused;
        private bool tracing;
        public Action<RouteHop,string,List<PointF>,PointF>? InspectHop;
        public int HopCount=>trace.Count;
        public IReadOnlyList<RouteHop> Trace=>trace;
        public string? Destination=>destination;
        public bool Tracing=>tracing;
        public void FinishTrace() => tracing=false;
        public void ResetTrace(string? address)
        {
            tracing=address!=null;
            destination=address;
            trace.Clear();
            phaseStart=Environment.TickCount64;
            paused=0;
            Invalidate();
        }
        private Country? frameTarget;
        private PointF lastFocus;
        public void FrameDestination(Country? target)
        {
            frameTarget=target;
            lastFocus=center;
        }
        private void FitRoute(RouteHop hop)
        {
            if(TracesHidden || frameTarget==null || hop.Place==null || !Globe || scale!=1 || center!=lastFocus) return;
            var places=trace.Select(h=>h.Place).OfType<Country>().Append(frameTarget).Append(hop.Place).Distinct().ToArray();
            if(places.All(c=>float.IsFinite(GlobePoint(c.Position).X))) return;
            // Center the visible hemisphere on the mean direction, including the destination.
            System.Numerics.Vector3 sum=default;
            foreach(var c in places)
            {
                var (sy,cy)=MathF.SinCos(c.Position.Y*Rad);
                var (sx,cx)=MathF.SinCos(c.Position.X*Rad);
                sum+=new System.Numerics.Vector3(cy*cx,cy*sx,sy);
            }
            if(sum.LengthSquared()<.001f) return;
            var unit=System.Numerics.Vector3.Normalize(sum);
            center=new(MathF.Atan2(unit.Y,unit.X)/Rad,MathF.Asin(Math.Clamp(unit.Z,-1f,1f))/Rad);
            if(!float.IsFinite(GlobePoint(frameTarget.Position).X)) center=lastFocus;
            else { lastFocus=center; Rebuild(); }
        }
        public void AddHop(RouteHop hop)
        {
            long now=paused>0?paused:Environment.TickCount64;
            if(trace.Count==0 || now-phaseStart>=trace.Count*1100L) phaseStart=now-trace.Count*1100L;
            FitRoute(hop);
            trace.Add(hop);
            Invalidate();
        }
        private void DrawTrace(Graphics g,PointF hub)
        {
            if(destination==null) return;
            long now=Environment.TickCount64;
            if(!Motion && paused==0) paused=now;
            if(Motion && paused>0) { phaseStart+=now-paused; paused=0; }
            float phase=Math.Max(0,(paused>0?paused:now)-phaseStart)/1100f;
            if(tracing && trace.Count>0) phase=Math.Min(phase,trace.Count-.001f);
            int current=trace.Count==0?-1:(int)phase%trace.Count;
            var pins=new List<PointF>();
            var counts=new Dictionary<Country,int>();
            int side=0;
            using var dash=new Pen(Orange,2){DashStyle=DashStyle.Dot};
            using var trail=new Pen(Color.FromArgb(190,Orange),2);
            using var gold=new SolidBrush(Orange);
            using var dark=new SolidBrush(Theme.Panel);
            PointF last=hub;
            bool priorUnmapped=false;
            PointF particle=default;
            string caption="Tracing "+destination;
            for(int i=0;i<trace.Count;i++)
            {
                var hop=trace[i];
                PointF point=hop.Place==null?new(float.NaN,float.NaN):Project(hop.Place.Position);
                bool separate=!InView(point);
                string place=hop.Place?.Name??"Unmapped";
                if(separate)
                {
                    int rows=Math.Max(1,(Height-100)/23);
                    point=new(19+25*(side/rows),Height-52-23*(side%rows));
                    side++;
                    if(hop.Place!=null) place+=" (out of view)";
                }
                else
                {
                    int count=counts.GetValueOrDefault(hop.Place!);
                    counts[hop.Place!]=count+1;
                    if(count>0)
                    {
                        float angle=count*2.4f,offset=26*MathF.Sqrt(count);
                        point=new(point.X+MathF.Cos(angle)*offset,point.Y+MathF.Sin(angle)*offset);
                    }
                    point.X=Math.Clamp(point.X,13,Width-13);
                    point.Y=Math.Clamp(point.Y,Math.Min(49,Height-29),Height-29);
                }
                pins.Add(point);
                PointF mid=new((point.X+last.X)/2+20,Math.Max(34,(point.Y+last.Y)/2-32));
                g.DrawBezier(separate||priorUnmapped?dash:trail,last,mid,mid,point);
                if(i==current)
                {
                    float t=phase-MathF.Floor(phase),u=1-t;
                    float x=u*u*u*last.X+3*u*t*mid.X+t*t*t*point.X;
                    float y=u*u*u*last.Y+3*u*t*mid.Y+t*t*t*point.Y;
                    particle=new(x,y);
                    g.FillEllipse(gold,x-5,y-5,10,10);
                    caption=$"Hop {hop.Number}   •   {hop.Address}   {hop.Time}   •   {place}   →   {destination}";
                }
                last=point;
                priorUnmapped=separate;
            }
            for(int i=0;i<pins.Count;i++)
            {
                var box=new Rectangle((int)pins[i].X-10,(int)pins[i].Y-10,21,21);
                g.FillEllipse(i==current?gold:dark,box);
                g.DrawEllipse(trail,box);
                TextRenderer.DrawText(g,(i+1).ToString(),Font,box,i==current?Background:Orange,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            }
            var reserved=pins.Select(p=>new Rectangle((int)p.X-11,(int)p.Y-11,22,22)).ToList();
            for(int i=0;i<pins.Count;i++) TimeLabel(g,pins[i],trace[i],Orange,reserved);
            var header=new Rectangle(4,2,Width-8,28);
            g.FillRectangle(dark,header);
            TextRenderer.DrawText(g,caption,Font,header,Orange,TextFormatFlags.VerticalCenter|
                TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            if(current>=0) InspectHop?.Invoke(trace[current],caption,pins,particle);
        }
    }
}
