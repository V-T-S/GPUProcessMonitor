namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly Button rotation=Theme.Button("Auto rotate");
    private readonly Button expand=Theme.Button("Full screen");
    private readonly Button connections=Theme.Button("Connections");
    private Presentation? screen;
    private float originalRatio;
    private bool rotating;
    private long lastTick;
    private Action<bool>? showRows;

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

    private void SetupPresentation(TableLayoutPanel layout,Control lower,Button animate,Action<float> split,Func<float> ratio)
    {
        canvas.Interacting+=()=>Rotate(false);
        rotation.Click+=(_,_)=>{
            if(rotating) { Rotate(false); return; }
            if(!canvas.Motion) animate.PerformClick();
            SelectCountry(null);
            ShowProcess(null);
            canvas.OrbitStart();
            Rotate(true);
        };
        bool rowsShown=true;
        showRows=visible=>{
            if(screen==null) return;
            rowsShown=visible;
            layout.SuspendLayout();
            lower.Visible=visible;
            layout.RowStyles[5].SizeType=visible?SizeType.Percent:SizeType.Absolute;
            float share=autoTrace.Checked?24:38;
            layout.RowStyles[5].Height=visible?share:0;
            layout.RowStyles[3].Height=visible?100-share:100;
            connections.Text=visible?"Hide details":"Connections";
            layout.ResumeLayout(true);
        };
        connections.Click+=(_,_)=>showRows(!rowsShown);
        expand.Click+=(_,_)=>{
            if(screen!=null) { screen.Close(); return; }
            if(!canvas.Globe) RestoreView(ReadView() with { Globe=true });
            var owner=(Form)TopLevelControl!;
            var bounds=Screen.FromControl(this).Bounds;
            if(!owner.ShowInTaskbar) bounds=new Rectangle(owner.Location,new Size(1600,900));
            var window=screen=new Presentation {
                Text="GPU Monitor   /   Full screen globe", FormBorderStyle=FormBorderStyle.None,
                StartPosition=FormStartPosition.Manual, Bounds=bounds, BackColor=Theme.Background,
                Font=Font, ShowInTaskbar=false, AutoScaleMode=AutoScaleMode.None
            };
            originalRatio=ratio();
            var padding=layout.Padding;
            var formerTitle=Grip.Text;
            Grip.Text="Globe";
            layout.SuspendLayout();
            window.Controls.Add(layout);
            layout.Padding=Padding.Empty;
            connections.Visible=true;
            expand.Text="Exit full";
            showRows(country!=null);
            layout.ResumeLayout(true);
            window.FormClosing+=(_,_)=>{
                screen=null;
                if(IsDisposed || Disposing) return;
                layout.SuspendLayout();
                Controls.Add(layout);
                layout.Padding=padding;
                Grip.Text=formerTitle;
                layout.RowStyles[5].SizeType=SizeType.Percent;
                lower.Visible=true;
                connections.Visible=false;
                expand.Text="Full screen";
                split(originalRatio);
                layout.ResumeLayout(true);
            };
            window.Show(owner);
            if(spinOnExpand && !rotating) rotation.PerformClick();
            canvas.Focus();
        };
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
