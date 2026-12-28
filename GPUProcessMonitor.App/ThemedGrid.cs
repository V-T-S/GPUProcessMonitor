using System.Runtime.InteropServices;

namespace GPUProcessMonitor.App;

internal sealed record ColumnLayout(float[] Weights,int[] Positions)
{
    public static ColumnLayout Read(DataGridView g) => new(
        g.Columns.Cast<DataGridViewColumn>().Select(c=>c.FillWeight).ToArray(),
        g.Columns.Cast<DataGridViewColumn>().Select(c=>c.DisplayIndex).ToArray());
    public void Apply(DataGridView grid)
    {
        int n=grid.ColumnCount;
        if(Weights?.Length!=n || Positions?.Length!=n || !Positions.Order().SequenceEqual(Enumerable.Range(0,n))
            || Weights.Any(w=>w<=0 || w>65535) || Weights.Sum()>65535) return;
        foreach(int i in Enumerable.Range(0,n).OrderBy(i=>Positions[i]))
        {
            grid.Columns[i].DisplayIndex=Positions[i];
            grid.Columns[i].FillWeight=Weights[i];
        }
    }
}

internal class ThemedGrid : DataGridView
{
    [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)]
    private static extern int SetWindowTheme(nint window,string app,string? id);
    internal static void DarkScroll(Control c) =>
        c.HandleCreated += (_,_)=>SetWindowTheme(c.Handle,"DarkMode_Explorer",null);

    public ThemedGrid()
    {
        DoubleBuffered=true;
        _=new ScrollSkin(VerticalScrollBar);
        _=new ScrollSkin(HorizontalScrollBar);
    }
    // The grid adjusts shared widths step by step, so after many resizes, or one while hidden,
    // columns can be wider than the grid or lose their share. Divide the width again instead.
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FitColumns(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); FitColumns(); }
    private void FitColumns()
    {
        if(!Visible || !IsHandleCreated) return;
        var shared=Columns.Cast<DataGridViewColumn>().FirstOrDefault(c=>c.Visible &&
            c.InheritedAutoSizeMode==DataGridViewAutoSizeColumnMode.Fill && c.Width>c.MinimumWidth);
        if(shared==null) return;
        // Setting a share makes the grid divide the width again.
        float weight=shared.FillWeight;
        shared.FillWeight=weight+1;
        shared.FillWeight=weight;
    }
    // Keep native hit testing, track paging, keyboard and accessibility.
    private sealed class ScrollSkin : NativeWindow
    {
        private readonly ScrollBar bar;
        public ScrollSkin(ScrollBar target)
        {
            bar=target;
            bar.HandleCreated+=(_,_)=>AssignHandle(bar.Handle);
            bar.HandleDestroyed+=(_,_)=>ReleaseHandle();
            bar.ValueChanged+=(_,_)=>bar.Invalidate();
            bar.MouseLeave+=(_,_)=>bar.Invalidate();
            if(bar.IsHandleCreated) AssignHandle(bar.Handle);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if(Handle==0 || m.Msg is not (15 or 0x317 or 0x318 or 0x200 or 0x201 or 0x202 or 0xe9 or 0xe0)) return;
            bool vertical=bar is VScrollBar;
            int length=vertical?bar.Height:bar.Width, width=vertical?bar.Width:bar.Height;
            if(length<3*width || width<5) return;
            using var g=m.Msg is 0x317 or 0x318 ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle);
            using var trackBrush=new SolidBrush(Theme.Panel);
            g.FillRectangle(trackBrush,bar.ClientRectangle);
            int track=length-2*width, total=Math.Max(1,bar.Maximum-bar.Minimum+1);
            int size=Math.Clamp((int)((double)track*bar.LargeChange/total),width,track);
            int start=width+(int)((track-size)*(double)(bar.Value-bar.Minimum)/Math.Max(1,total-bar.LargeChange));
            using var brush=new SolidBrush(bar.ClientRectangle.Contains(bar.PointToClient(System.Windows.Forms.Cursor.Position))?Theme.Mint:Theme.Soft);
            int pad=width/4;
            g.FillRectangle(brush,vertical?new Rectangle(pad,start,width-2*pad,size):new Rectangle(start,pad,size,width-2*pad));
            using var pen=new Pen(brush,1.5f);
            foreach(int sign in new[]{-1,1})
            {
                int mid=width/2, edge=sign<0?mid:length-mid;
                Point At(int offset,int delta)=>vertical?new(mid+offset,edge+delta*sign):new(edge+delta*sign,mid+offset);
                g.DrawLines(pen,new Point[]{At(-pad,-1),At(0,2),At(pad,-1)});
            }
        }
    }
}
