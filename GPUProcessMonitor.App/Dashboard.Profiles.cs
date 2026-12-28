using System.Text.Json;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly string? profilePath;
    private sealed record Profile(int View,double Width,double Height,bool MapFirst,
        CompareWindow.Workspace Resources,TrafficMap.View Map,Rectangle Bounds,bool Maximized);
    private sealed class Profiles
    {
        public Profile? Last {get;set;}
        public Dictionary<string,Profile> Named {get;set;} = new();
    }

    internal sealed class LayoutRenderer : ToolStripProfessionalRenderer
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

    private void ConfigureProfiles(Button button,Func<Profile> capture, Action<Profile> restore, Action swap)
    {
        string path = profilePath ?? Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root,"dashboard-layouts.json");
        var profiles=new Profiles();
        bool persist=settingsFile!=null || profilePath!=null;
        if(persist && File.Exists(path))
        {
            try
            {
                profiles=JsonSerializer.Deserialize<Profiles>(File.ReadAllText(path)) ?? new();
                profiles.Named ??= new();
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
            {
                persist=false;
                MessageBox.Show(this,"Could not load layouts. The file will be preserved. "+ex.Message);
            }
        }
        void Save()
        {
            if(!persist) return;
            var temp=path+"."+Guid.NewGuid()+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp,JsonSerializer.Serialize(profiles));
                File.Move(temp,path,true);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            { MessageBox.Show(this,"Could not save layouts. "+ex.Message); }
        }
        void Load(Profile? p)
        {
            if(p?.Resources==null || p.Map==null) return;
            if(ShowInTaskbar && p.Bounds.Width>0 && p.Bounds.Height>0)
            {
                var area=Screen.FromRectangle(p.Bounds).WorkingArea;
                int w=Math.Min(area.Width,p.Bounds.Width),h=Math.Min(area.Height,p.Bounds.Height);
                WindowState=FormWindowState.Normal;
                Bounds=new(Math.Clamp(p.Bounds.X,area.Left,area.Right-w),Math.Clamp(p.Bounds.Y,area.Top,area.Bottom-h),w,h);
                if(p.Maximized) WindowState=FormWindowState.Maximized;
            }
            restore(p);
        }
        Load(profiles.Last);
        Profile? previous=null;
        fullPage!.VisibleChanged+=(_,_)=>{ if(!inFull && !fullPage.Visible) previous=capture(); };
        FormClosing+=(_,_)=>{
            profiles.Last=inFull || previous==null ? capture() : previous;
            Save();
        };
        var menu=new ContextMenuStrip { BackColor=Theme.Raised, ForeColor=Theme.Ink,
            ShowImageMargin=false, Renderer=new LayoutRenderer() };
        Disposed+=(_,_)=>menu.Dispose();
        button.Click+=(_,_)=>{
            while(menu.Items.Count>0) menu.Items[0].Dispose();
            menu.Items.Add("Swap map and resources",null,(_,_)=>swap());
            menu.Items.Add("Save layout as…",null,(_,_)=>{
                string name=Microsoft.VisualBasic.Interaction.InputBox("Enter a layout name","Save dashboard layout").Trim();
                if(name.Length==0) return;
                if(profiles.Named.ContainsKey(name) && MessageBox.Show(this,"Replace “"+name+"”?","Layouts",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                profiles.Named[name]=capture();
                profiles.Last=profiles.Named[name];
                Save();
            });
            if(profiles.Named.Count>0)
            {
                menu.Items.Add(new ToolStripSeparator());
                var delete=new ToolStripMenuItem("Delete layout");
                foreach(var (name,p) in profiles.Named.OrderBy(k=>k.Key))
                {
                    string label=name.Replace("&","&&");
                    menu.Items.Add(label,null,(_,_)=>Load(p));
                    delete.DropDownItems.Add(label,null,(_,_)=>{
                        if(MessageBox.Show(this,"Delete “"+name+"”?","Layouts",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                        profiles.Named.Remove(name);
                        Save();
                    });
                }
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(delete);
            }
            menu.Show(button,0,button.Height);
        };
    }
}

