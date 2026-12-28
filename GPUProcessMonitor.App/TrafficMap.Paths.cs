using System.Drawing.Drawing2D;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private sealed partial class MapCanvas
    {
        public PathView[]? Paths { get; private set; }
        private long routeClock, lastDraw;
        public Action<int,int,int,int,int>? InspectPaths;
        private readonly Dictionary<string,int> lanes=[];
        private readonly Dictionary<string,int> usage=[];
        public void SetPaths(PathView[]? paths)
        {
            Paths=paths;
            usage.Clear();
            if(paths!=null) foreach(var p in paths) usage[p.Ip]=usage.GetValueOrDefault(p.Ip)+1;
            Invalidate();
        }

        private void TimeLabel(Graphics g,PointF anchor,RouteHop hop,Color color,List<Rectangle> occupied)
        {
            var text=string.IsNullOrEmpty(hop.Time)?"No reply":hop.Time;
            var size=TextRenderer.MeasureText(text,Font);
            foreach(var offset in new[]{new Point(13,-size.Height/2),new Point(-size.Width-13,-size.Height/2),
                new Point(-size.Width/2,12),new Point(-size.Width/2,-size.Height-12)})
            {
                var box=new Rectangle((int)anchor.X+offset.X,(int)anchor.Y+offset.Y,size.Width,size.Height);
                if(box.X<0 || box.Y<30 || box.Right>=Width || box.Bottom>=Height-24 ||
                    occupied.Any(b=>b.IntersectsWith(box))) continue;
                occupied.Add(box);
                TextRenderer.DrawText(g,text,Font,box,color,Theme.Background,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                break;
            }
        }

        private void DrawPaths(Graphics g,PointF hub)
        {
            if(Paths==null) return;
            long now=Environment.TickCount64;
            if(Motion) routeClock+=Math.Clamp(now-lastDraw,0,150);
            lastDraw=now;
            var labels=new List<(PointF At,RouteHop Hop,Color Color)>();
            var markers=new Dictionary<(string,int),PointF>();
            var destinations=new Dictionary<Country,int>();
            lanes.Clear();
            int side=0,ready=0,segments=0,dots=0;
            int legendX=6,legendY=2;
            var names=new HashSet<int>();
            foreach(var path in Paths)
            {
                if(!names.Add(path.Key.Pid)) continue;
                var text=$"● {path.Process}  {path.Key.Pid}";
                int w=Math.Min(250,TextRenderer.MeasureText(text,Font).Width+4);
                if(legendX+w>Width && legendX>6)
                {
                    if(legendY+50>Height/4) break;
                    legendX=6;
                    legendY+=24;
                }
                TextRenderer.DrawText(g,text,Font,new Rectangle(legendX,legendY,w,24),path.Color,Theme.Background,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
                legendX+=w+9;
            }
            int cellH=Math.Max(24,Font.Height+4);
            int top=legendY+39;
            int slots=Math.Max(1,(Height-top-42)/cellH+1);
            int total=Paths.DistinctBy(p=>p.Ip).Sum(p=>p.Hops.Length);
            int cellW=Math.Clamp((Width-12)/Math.Max(1,(total+slots-1)/slots),24,
                Math.Max(108,TextRenderer.MeasureText("~1000.0 ms",Font).Width+28));
            int columns=Math.Max(1,(Width-6)/cellW);
            var occupied=new HashSet<(int,int)>();
            PointF Free(PointF desired)
            {
                int x=Math.Clamp((int)Math.Round((desired.X-14)/cellW),0,columns-1);
                int y=Math.Clamp((int)Math.Round((desired.Y-top)/cellH),0,slots-1);
                int best=int.MaxValue,bx=x,by=y;
                for(int col=0;col<columns;col++)
                {
                    int dx=(col-x)*cellW;
                    if(dx*dx>=best) continue;
                    for(int row=0;row<slots;row++)
                    {
                        int dy=(row-y)*cellH,d=dx*dx+dy*dy;
                        if(d>=best || occupied.Contains((col,row))) continue;
                        best=d; bx=col; by=row;
                    }
                }
                occupied.Add((bx,by));
                return new(14+bx*cellW,top+by*cellH);
            }
            foreach(var path in Paths)
            {
                Color color=path.Color;
                if(path.Hops.Length==0) continue;
                ready++;
                using var line=new Pen(Color.FromArgb(195,color),1.7f);
                using var ink=new SolidBrush(color);
                int lane=lanes.GetValueOrDefault(path.Ip);
                lanes[path.Ip]=lane+1;
                int count=usage[path.Ip];
                double phase=routeClock/950d+lane/(double)count;
                int active=(int)phase%path.Hops.Length;
                float t=(float)(phase-Math.Floor(phase)),u=1-t;
                var last=hub;
                bool lastHidden=false;
                float bend=((path.Key.Pid*0.618034f)%1-.5f)*Math.Min(160,Width*.18f);
                if(count>1) bend=(lane/(count-1f)-.5f)*Math.Min(180,Width*.22f);
                foreach(var hop in path.Hops)
                {
                    var coord=hop.Place==null?new PointF(float.NaN,float.NaN):Project(hop.Place.Position);
                    bool hidden=!InView(coord);
                    var id=(path.Ip,hop.Number);
                    if(!markers.TryGetValue(id,out var pt))
                    {
                        if(hidden)
                        {
                            int col=side/slots%columns;
                            int slot=col%2==0?col/2:columns-1-col/2;
                            pt=new(14+slot*cellW,top+(slots-1-side%slots)*cellH);
                            side++;
                        }
                        else
                        {
                            int n=destinations.GetValueOrDefault(hop.Place!);
                            destinations[hop.Place!]=n+1;
                            float angle=n*2.4f, distance=32*MathF.Sqrt(n);
                            pt=new(Math.Clamp(coord.X+distance*MathF.Cos(angle),13,Width-13),
                                Math.Clamp(coord.Y+distance*MathF.Sin(angle),35,Height-30));
                        }
                        pt=Free(pt);
                        if(!hidden)
                        {
                            using var leader=new Pen(Color.FromArgb(110,color),1){DashStyle=DashStyle.Dot};
                            g.DrawLine(leader,coord,pt);
                            g.FillEllipse(ink,coord.X-2,coord.Y-2,4,4);
                        }
                        markers[id]=pt;
                        labels.Add((pt,hop,color));
                    }
                    float dx=pt.X-last.X,dy=pt.Y-last.Y;
                    float length=Math.Max(1,MathF.Sqrt(dx*dx+dy*dy));
                    float arc=Math.Clamp(bend,-Math.Max(18,length*.5f),Math.Max(18,length*.5f));
                    var mid=new PointF(Math.Clamp((last.X+pt.X)/2-dy/length*arc,4,Width-4),
                        Math.Clamp((last.Y+pt.Y)/2+dx/length*arc-length*.09f,30,Height-24));
                    line.DashStyle=hidden||lastHidden?DashStyle.Dot:DashStyle.Solid;
                    g.DrawBezier(line,last,mid,mid,pt);
                    segments++;
                    if(hop.Number==active+1)
                    {
                        float x=u*u*u*last.X+3*t*u*mid.X+t*t*t*pt.X;
                        float y=u*u*u*last.Y+3*t*u*mid.Y+t*t*t*pt.Y;
                        g.FillEllipse(ink,x-4,y-4,8,8);
                        dots++;
                    }
                    last=pt;
                    lastHidden=hidden;
                }
            }
            var boxes=new List<Rectangle>{new(0,0,Width,top-12)};
            var visibleLabels=new List<(PointF,RouteHop,Color)>();
            using var dark=new SolidBrush(Theme.Background);
            foreach(var (pt,hop,color) in labels)
            {
                var box=new Rectangle((int)pt.X-10,(int)pt.Y-10,21,21);
                if(boxes.Any(b=>b.IntersectsWith(box))) continue;
                boxes.Add(box);
                visibleLabels.Add((pt,hop,color));
                g.FillEllipse(dark,box);
                using var pen=new Pen(color,1.5f);
                g.DrawEllipse(pen,box);
                TextRenderer.DrawText(g,hop.Number.ToString(),Font,box,color,TextFormatFlags.HorizontalCenter|
                    TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            }
            foreach(var (pt,hop,color) in visibleLabels) TimeLabel(g,pt,hop,color,boxes);
            InspectPaths?.Invoke(ready,segments,dots,markers.Count,visibleLabels.Count);
            TextRenderer.DrawText(g,$"{ready}/{Paths.Length} routes  •  {(PickLines?"Routes tab":"Hop details")} for all times",Font,
                new Rectangle(4,Height-24,Math.Max(1,Width/2-52),23),Theme.Soft,Theme.Background,
                TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter);
        }
    }
}
