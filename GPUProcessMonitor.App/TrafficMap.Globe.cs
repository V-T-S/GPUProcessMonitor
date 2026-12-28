using System.Drawing.Drawing2D;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    internal Label Grip { get; private set; } = null!;
    internal sealed record View(bool Globe=false,float Zoom=1,float X=0,float Y=14,float Ratio=.625f,ColumnLayout? Columns=null,bool Rotating=false,
        int LapSeconds=40,bool Westward=false,int StartMode=0,bool SpinOnExpand=false);
    internal Func<View> ReadView = null!;
    internal Action<View> RestoreView = null!;

    private sealed partial class MapCanvas
    {
        private const float Rad = MathF.PI / 180;
        private float Radius => Math.Max(1,Math.Min(Width-20,Height-48)*.49f*scale);
        public bool Globe { get; private set; }
        public View ReadView(float ratio) => new(Globe,scale,center.X,center.Y,ratio);
        public void Restore(View v)
        {
            Globe = v.Globe;
            scale = Math.Clamp(v.Zoom,1,32);
            MoveTo(new(v.X,v.Y));
            ZoomChanged?.Invoke(scale);
        }
        private static float Wrap(float deg) => MathF.IEEERemainder(deg,360);
        private PointF Sphere(PointF p,out float depth)
        {
            var (s,c) = MathF.SinCos(center.Y*Rad);
            var (sy,cy) = MathF.SinCos(p.Y*Rad);
            var (sx,cx) = MathF.SinCos((p.X-center.X)*Rad);
            depth = s*sy+c*cy*cx;
            return new(cy*sx,s*cy*cx-c*sy);
        }
        private PointF OnScreen(PointF v) => new(Middle.X+Radius*v.X,Middle.Y+Radius*v.Y);
        private PointF GlobePoint(PointF p)
        {
            var v = Sphere(p,out float z);
            return z < 0 ? new(float.NaN,float.NaN) : OnScreen(v);
        }
        private PointF GlobeLocation(PointF p)
        {
            float x=(p.X-Middle.X)/Radius, y=(Middle.Y-p.Y)/Radius;
            float z=MathF.Sqrt(Math.Max(0,1-x*x-y*y));
            var (s,c)=MathF.SinCos(center.Y*Rad);
            return new(Wrap(center.X+MathF.Atan2(x,z*c-y*s)/Rad),MathF.Asin(Math.Clamp(y*c+z*s,-1,1))/Rad);
        }
        private void PaintGlobe(Graphics g,Brush fill,Pen border)
        {
            float r=Radius;
            var disc=new RectangleF(Middle.X-r,Middle.Y-r,2*r,2*r);
            using var ocean=new LinearGradientBrush(disc,Theme.Style==0?Color.FromArgb(21,55,79):Theme.Raised,Theme.Background,65);
            if(Theme.Style!=0)
            {
                for(int i=7;i>=1;i--)
                {
                    using var halo=new Pen(Color.FromArgb(23,Theme.Style==1?Theme.Purple:Theme.Mint),i*3);
                    g.DrawEllipse(halo,disc);
                }
            }
            g.FillEllipse(ocean,disc);
            using var lines=new Pen(Color.FromArgb(40,Theme.Soft));
            void Meridian(Func<int,PointF> at)
            {
                PointF last=default;
                for(int i=-180;i<=180;i+=2)
                {
                    var p=GlobePoint(at(i));
                    if(i>-180 && float.IsFinite(p.X) && float.IsFinite(last.X)) g.DrawLine(lines,last,p);
                    last=p;
                }
            }

            for(int x=-180;x<180;x+=30) Meridian(i=>new(x,i*.5f));
            for(int y=-60;y<=60;y+=30) Meridian(i=>new(i,y));
            using var highlight=new SolidBrush(Theme.Style==0?Theme.Selected:Theme.Orange);
            using var outline=new Pen(Theme.Mint,1.4f);
            using var path=new GraphicsPath(FillMode.Alternate);
            foreach(var shape in World!.Shapes)
            {
                bool active=selected!=null && shape.Country==selected;
                if(!active && Math.Max(shape.Bounds.Width,shape.Bounds.Height)*Rad*r<.65f) continue;
                path.Reset();
                foreach(var ring in shape.Rings)
                {
                    // Walk the visible boundary. Join horizon crossings along the sphere rim.
                    var pts=new List<PointF>(ring.Length);
                    int start=Array.FindIndex(ring,p=>float.IsFinite(GlobePoint(p).X));
                    if(start<0) continue;
                    PointF last=Sphere(ring[start],out float depth);
                    float exit=0;
                    for(int j=1;j<=ring.Length;j++)
                    {
                        var v=Sphere(ring[(start+j)%ring.Length],out float z);
                        if((depth<0)!=(z<0))
                        {
                            float t=depth/(depth-z);
                            float a=MathF.Atan2(last.Y+t*(v.Y-last.Y),last.X+t*(v.X-last.X));
                            PointF Rim(float angle)=>OnScreen(new(MathF.Cos(angle),MathF.Sin(angle)));
                            if(z<0) exit=a;
                            else
                            {
                                float arc=MathF.IEEERemainder(a-exit,MathF.Tau);
                                int count=(int)(MathF.Abs(arc)*MathF.Sqrt(r))+1;
                                for(int k=1;k<count;k++) pts.Add(Rim(exit+arc*k/count));
                            }
                            pts.Add(Rim(a));
                        }
                        if(z>=0) pts.Add(OnScreen(v));
                        last=v;
                        depth=z;
                    }
                    if(pts.Count>=3) path.AddPolygon(pts.ToArray());
                }
                if(path.PointCount==0) continue;
                g.FillPath(active?highlight:fill,path);
                g.DrawPath(active?outline:border,path);
            }
            using var shade=new LinearGradientBrush(disc,Color.FromArgb(38,Theme.Blue),Color.FromArgb(115,Color.Black),55);
            g.FillEllipse(shade,disc);
            using var rim=new Pen(Color.FromArgb(200,Theme.Style==0?Theme.Blue:Theme.Mint),1.6f);
            g.DrawEllipse(rim,disc);
        }
    }
}
