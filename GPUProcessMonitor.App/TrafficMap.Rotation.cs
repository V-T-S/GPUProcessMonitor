namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly Button rotationOptions;
    private static readonly int[] laps=[160,80,40,20,10];
    private int lapSeconds=40, startMode;
    private bool westward, spinOnExpand;
    private readonly List<Action> rotationChecks=[];

    private void SyncRotationOptions()
    {
        rotationOptions.Text=(links==null?"":"Rotation options: ")+$"{40d/lapSeconds:0.##}× ▾";
        rotationOptions.AccessibleDescription=$"{lapSeconds} seconds per revolution, {(westward?"west":"east")}";
        foreach(var update in rotationChecks) update();
    }

    private void SetupRotationOptions()
    {
        rotationOptions.AccessibleName="Rotation options";
        var menu=new ContextMenuStrip { ShowImageMargin=false,ShowCheckMargin=true,
            Renderer=new Dashboard.LayoutRenderer() };
        rotationOptions.ContextMenuStrip=menu;
        rotation.ContextMenuStrip=menu;
        Disposed+=(_,_)=>menu.Dispose();
        void Choice(string label, Func<bool> selected, Action change)
        {
            var item=new ToolStripMenuItem(label);
            item.Click+=(_,_)=>{ change(); SyncRotationOptions(); };
            rotationChecks.Add(()=>item.Checked=selected());
            menu.Items.Add(item);
        }
        foreach(int lap in laps)
            Choice($"{40d/lap:0.##}×     {lap} seconds per turn",()=>lapSeconds==lap,()=>lapSeconds=lap);
        menu.Items.Add(new ToolStripSeparator());
        Choice("Eastward",()=>!westward,()=>westward=false);
        Choice("Westward",()=>westward,()=>westward=true);
        menu.Items.Add(new ToolStripSeparator());
        Choice("Restore last rotation state",()=>startMode==0,()=>startMode=0);
        Choice("Start rotating on layout load",()=>startMode==1,()=>startMode=1);
        Choice("Start still on layout load",()=>startMode==2,()=>startMode=2);
        menu.Items.Add(new ToolStripSeparator());
        Choice("Rotate when entering full screen",()=>spinOnExpand,()=>spinOnExpand=!spinOnExpand);
        rotationOptions.Click+=(_,_)=>menu.Show(rotationOptions,0,rotationOptions.Height);
    }
}
