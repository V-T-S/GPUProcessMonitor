namespace GPUProcessMonitor.App;

internal sealed class MenuRenderer : ToolStripProfessionalRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush=new SolidBrush(Theme.Raised);
        e.Graphics.FillRectangle(brush,e.AffectedBounds);
    }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        using var pen=new Pen(Theme.Mint,2);
        var r=e.ImageRectangle;
        e.Graphics.DrawLines(pen,new Point[]{new(r.Left+2,r.Top+7),new(r.Left+6,r.Top+11),new(r.Left+14,r.Top+3)});
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        using var brush=new SolidBrush(e.Item.Selected ? Theme.Selected : Theme.Raised);
        e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor=Theme.Ink;
        base.OnRenderItemText(e);
    }
}
