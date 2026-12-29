namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly Button rotation;
    private readonly Button expand;
    private Presentation? screen;
    private bool rotating;
    private long lastTick;

    private sealed class Presentation : Form
    {
        public Presentation() { DoubleBuffered=true; }
        protected override bool ProcessCmdKey(ref Message msg,Keys key)
        {
            if(key is Keys.Escape or Keys.F11) { Close(); return true; }
            return base.ProcessCmdKey(ref msg,key);
        }
    }

    private void Rotate(bool enabled)
    {
        rotating=enabled && canvas.Globe;
        rotationOptions.Enabled=rotation.Enabled=canvas.Globe;
        rotation.Text=rotating?"Stop rotation":"Auto rotate";
        rotation.ForeColor=rotating?Theme.Mint:Theme.Ink;
        lastTick=Environment.TickCount64;
    }

    private void MotionTick()
    {
        long now=Environment.TickCount64;
        float seconds=Math.Clamp(now-lastTick,0,100)/1000f;
        lastTick=now;
        if(!canvas.Visible || (canvas.TopLevelControl as Form)?.WindowState==FormWindowState.Minimized) return;
        if(rotating) canvas.Advance(seconds,(westward?-360f:360f)/lapSeconds);
        else if(canvas.Active || Theme.Style==2) canvas.Invalidate();
    }

    private sealed partial class MapCanvas
    {
        public event Action? Interacting;
        public void OrbitStart()
        {
            scale=1;
            MoveTo(new(center.X,0));
            ZoomChanged?.Invoke(scale);
        }
        public void Advance(float seconds,float degreesPerSecond)
        {
            if(Globe && pressed==null && seconds>0)
                MoveTo(new(center.X+seconds*degreesPerSecond,0));
        }
    }
}
