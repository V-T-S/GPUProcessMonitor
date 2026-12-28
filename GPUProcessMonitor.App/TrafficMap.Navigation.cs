using System.Drawing.Drawing2D;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private sealed partial class MapCanvas
    {
        public event Action<Country?>? Picked;
        public event Action<float>? ZoomChanged;
        private float scale = 1;
        private PointF center = new(0,14);
        private Point? pressed;
        private PointF initialCenter;
        private bool dragging;
        private Country? selected;
        private readonly Dictionary<Rectangle,Country> captions = [];
        private float UnitX => Math.Max(1,Math.Min(Width-20,(Height-48)*2.6f))*scale/360;
        private float UnitY => Math.Max(1,Height-48)*scale/148;
        private PointF Middle => new(Width/2f,8+(Height-48)/2f);
        private PointF Project(PointF point) => Globe ? GlobePoint(point) : new(Middle.X+(point.X-center.X)*UnitX,Middle.Y-(point.Y-center.Y)*UnitY);
        private PointF Unproject(PointF point) => Globe ? GlobeLocation(point) : new(center.X+(point.X-Middle.X)/UnitX,center.Y-(point.Y-Middle.Y)/UnitY);
        private bool InView(PointF point) => point.X >= 0 && point.X < Width && point.Y >= 0 && point.Y < Height-40;

        private void Rebuild()
        {
            drawnStyle=-1;
            Invalidate();
        }

        public void SelectPlace(Country? place)
        {
            selected = place;
            Rebuild();
        }

        private void MoveTo(PointF next)
        {
            float x = 180*(1-1/scale), y = 74*(1-1/scale);
            center = Globe ? new(Wrap(next.X),Math.Clamp(next.Y,-90,90)) : new(Math.Clamp(next.X,-x,x),Math.Clamp(next.Y,14-y,14+y));
            Rebuild();
        }

        public void ResetView()
        {
            Interacting?.Invoke();
            scale = 1;
            MoveTo(new(0,14));
            ZoomChanged?.Invoke(scale);
        }

        public void Turn(float degrees)
        {
            Interacting?.Invoke();
            MoveTo(new(center.X+degrees,center.Y));
        }

        public void ZoomBy(float factor, PointF? anchor = null)
        {
            Interacting?.Invoke();
            var fixedPoint = Globe ? Middle : anchor ?? Middle;
            var before = Unproject(fixedPoint);
            scale = Math.Clamp(scale * factor, 1, 32);
            var after = Unproject(fixedPoint);
            MoveTo(new(center.X+before.X-after.X,center.Y+before.Y-after.Y));
            ZoomChanged?.Invoke(scale);
        }

        private Country? Hit(Point point)
        {
            if (!InView(point)) return null;
            foreach (var pair in captions)
                if (pair.Key.Contains(point)) return pair.Value;
            if (Globe && Math.Pow(point.X-Middle.X,2)+Math.Pow(point.Y-Middle.Y,2)>Radius*Radius) return null;
            Country? nearest = null;
            float best = 36;
            foreach (var flow in flows)
            {
                var pt = Project(flow.Target.Position);
                float dx = pt.X-point.X, dy = pt.Y-point.Y;
                float d = dx*dx+dy*dy;
                if (d < best) { best = d; nearest = flow.Target; }
            }
            if (nearest == null)
                foreach (var (points,target) in lines)
                    for (int i = 1; i < points.Length; i++)
                    {
                        // Distance from the click to this piece of the line.
                        float vx = points[i].X-points[i-1].X, vy = points[i].Y-points[i-1].Y;
                        float wx = point.X-points[i-1].X, wy = point.Y-points[i-1].Y;
                        float part = Math.Clamp((wx*vx+wy*vy)/Math.Max(.001f,vx*vx+vy*vy),0,1);
                        float px = wx-part*vx, py = wy-part*vy;
                        if (px*px+py*py < best) { best = px*px+py*py; nearest = target; }
                    }
            return nearest ?? World?.At(Unproject(point));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            // Zooming must not also scroll the page around the map.
            if (e is HandledMouseEventArgs wheel) wheel.Handled = true;
            ZoomBy(MathF.Pow(1.25f, e.Delta/120f),e.Location);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Interacting?.Invoke();
            Focus();
            pressed = e.Location;
            initialCenter = center;
            dragging = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed is Point start && e.Button == MouseButtons.Left)
            {
                int x = e.X-start.X, y = e.Y-start.Y;
                if (!dragging && Math.Abs(x)+Math.Abs(y) < 5) return;
                dragging = true;
                Cursor = Cursors.SizeAll;
                MoveTo(new(initialCenter.X-x/(Globe ? Radius*Rad : UnitX),initialCenter.Y+y/(Globe ? Radius*Rad : UnitY)));
                return;
            }
            Cursor = Hit(e.Location) != null ? Cursors.Hand : Globe || scale > 1 ? Cursors.SizeAll : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || pressed == null) return;
            pressed = null;
            Capture = false;
            if (!dragging) Picked?.Invoke(Hit(e.Location));
            dragging = false;
        }

        private void PaintCountries(Graphics bg, Brush fill, Pen border)
        {
            if (World == null) return;
            using var highlight = new SolidBrush(Color.FromArgb(29,108,106));
            using var outline = new Pen(Theme.Mint,1.4f);
            var tl = Unproject(new(0,0));
            var br = Unproject(new(Width,Height-40));
            var visible = RectangleF.FromLTRB(tl.X,br.Y,br.X,tl.Y);
            using var path = new GraphicsPath(FillMode.Alternate);
            foreach (var shape in World.Shapes)
            {
                if (!visible.IntersectsWith(shape.Bounds)) continue;
                bool active = selected != null && shape.Country == selected;
                if (!active && shape.Bounds.Width*UnitX < .7f && shape.Bounds.Height*UnitY < .7f) continue;
                path.Reset();
                foreach (var ring in shape.Rings)
                {
                    var points = new PointF[ring.Length];
                    for (int i = 0; i < ring.Length; ++i) points[i] = Project(ring[i]);
                    path.AddPolygon(points);
                }
                bg.FillPath(active ? highlight : fill, path);
                bg.DrawPath(active ? outline : border, path);
            }
        }
    }
}
