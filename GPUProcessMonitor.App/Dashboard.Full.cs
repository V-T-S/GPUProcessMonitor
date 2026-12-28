using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

public sealed partial class Dashboard
{
    private readonly System.Windows.Forms.Panel pages = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Button fullButton = Theme.Button("Full dashboard");
    private bool inFull;
    private TableLayoutPanel? fullPage;
    private CompareWindow? fullResources;
    private TrafficMap? fullMap;
    private Label? hardwareSummary;
    private FormWindowState priorState;

    internal async Task OpenAllRoutes(bool verify)
    {
        await OpenOrbit(false);
        await fullMap!.CheckAllRoutes(verify);
    }

    internal async Task OpenLiveRoutes(bool verify)
    {
        await OpenOrbit(false);
        await fullMap!.LiveRoutes(verify);
    }

    internal Task OpenOrbit(bool check)
    {
        OpenGlobe();
        return fullMap!.OpenOrbit(check);
    }

    internal void OpenGlobe()
    {
        OpenFullDashboard();
        fullMap!.RestoreView(fullMap.ReadView() with { Globe=true });
    }

    public void OpenFullDashboard()
    {
        if (!inFull) ToggleFull();
    }

    private void ToggleFull()
    {
        if (inFull)
        {
            inFull = false;
            fullPage!.Hide();
            pages.Controls["Standard"]!.Show();
            fullButton.Text = "Full dashboard";
            if (ShowInTaskbar && priorState == FormWindowState.Normal) WindowState = priorState;
            PresentRows();
            return;
        }
        priorState = WindowState;
        if (ShowInTaskbar) WindowState = FormWindowState.Maximized;
        if (fullPage == null) BuildFull();
        inFull = true;
        fullButton.Text = "GPU view";
        pages.Controls["Standard"]!.Hide();
        fullPage!.Show();
        fullPage.BringToFront();
        if (snapshot != null)
        {
            fullResources!.Present(snapshot,board);
            fullMap!.Present(snapshot);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (modern) return base.ProcessCmdKey(ref msg,keyData);
        if (keyData == Keys.F11 || keyData == Keys.Escape && inFull)
        {
            ToggleFull();
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    private void UpdateHardwareSummary()
    {
        if (hardwareSummary == null) return;
        var items = engines.Items.Cast<string>().Select(s => s.Replace("\t","  ")).ToArray();
        hardwareSummary.Text = string.Join("     •     ",items.Take(5));
        hints.SetToolTip(hardwareSummary,string.Join(Environment.NewLine,items));
    }

    private void BuildFull()
    {
        var main = fullPage = Theme.Layout([-1], 44, -1);
        main.Visible = false;
        pages.Controls.Add(main);
        var nav = Theme.Layout([178,155,104,112,85,95,-1,102],-1);
        main.Controls.Add(nav);
        nav.Controls.Add(Theme.Label("Full dashboard",15,true));
        var view = Theme.Combo("Dashboard layout","Automatic","Side by side","Stacked","Resources only","Map & history");
        nav.Controls.Add(view);
        var layouts = Theme.Button("Layouts…");
        nav.Controls.Add(layouts);
        var peersButton = Theme.Button("Connections");
        peersButton.Click += (_,_) => ShowPeers("");
        nav.Controls.Add(peersButton);
        var save = Theme.Button("Export…");
        save.Click += (_,_) => ExportSnapshot();
        nav.Controls.Add(save);
        var hardware = new CheckBox { Text = "Sensors", Dock = DockStyle.Fill, Checked = sensorSwitch.Checked,
            FlatStyle = FlatStyle.Flat, ForeColor = Soft, Margin = new(15,0,0,0) };
        hardware.CheckedChanged += (_,_) => sensorSwitch.Checked = hardware.Checked;
        sensorSwitch.CheckedChanged += (_,_) => hardware.Checked = sensorSwitch.Checked;
        nav.Controls.Add(hardware);
        hardwareSummary = Theme.Label("",9);
        hardwareSummary.ForeColor = Mint;
        hardwareSummary.Cursor = Cursors.Hand;
        hardwareSummary.Click += (_,_) => MessageBox.Show(this, string.Join(Environment.NewLine,
            engines.Items.Cast<string>()), sensorSwitch.Checked ? "Hardware sensors" : "GPU engines");
        UpdateHardwareSummary();
        nav.Controls.Add(hardwareSummary);
        var reset = Theme.Button("Reset view");
        nav.Controls.Add(reset);
        var viewport = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            AutoScroll = true, BackColor = Theme.Background };
        ThemedGrid.DarkScroll(viewport);
        main.Controls.Add(viewport);
        var panes = new SplitContainer { Size = new(1660,800), Margin = Padding.Empty, SplitterWidth = 8,
            SplitterDistance = 970, BackColor = Theme.Line, TabStop = false, AccessibleName = "Resources and map" };
        viewport.Controls.Add(panes);
        bool first=false;
        fullMap = new TrafficMap(archive,true);
        fullResources = new CompareWindow(overview,ShowPeers,settingsFile != null,FocusMap,true,OpenBehavior);

        void Embed(Form child, SplitterPanel host)
        {
            child.TopLevel = false;
            child.FormBorderStyle = FormBorderStyle.None;
            child.MinimumSize = Size.Empty;
            child.Dock = DockStyle.Fill;
            child.ShowInTaskbar = false;
            host.BackColor = Theme.Background;
            host.Controls.Add(child);
            child.Show();
        }
        Embed(fullResources,panes.Panel1);
        Embed(fullMap,panes.Panel2);
        FormClosed += (_,_) => fullResources.SaveEmbeddedLayout?.Invoke();
        void FocusMap(ProcessKey? key)
        {
            if (view.SelectedIndex == 3) view.SelectedIndex = 4;
            fullMap.ShowProcess(key);
            if (panes.Orientation == Orientation.Horizontal)
                viewport.AutoScrollPosition = new(0,first ? 0 : panes.SplitterDistance);
            fullMap.Focus();
        }

        bool resizing = false;
        double widthRatio = .59, heightRatio = .53;
        void Arrange()
        {
            if (resizing || !main.Visible || viewport.ClientSize.Width < 100) return;
            resizing = true;
            viewport.SuspendLayout();
            try
            {
                int Px(int n) => LogicalToDeviceUnits(n);
                int mode = view.SelectedIndex;
                int w = viewport.Width;
                int h = viewport.Height;
                bool stacked = mode == 2 || mode == 0 && w < Px(1510);
                int minW = mode == 4 ? 590 : stacked || mode == 3 ? 890 : 1480;
                int minH = stacked ? 1240 : 600;
                bool verticalScroll = h < Px(minH) || w < Px(minW) && h < Px(minH) + SystemInformation.HorizontalScrollBarHeight;
                int width = Math.Max(Px(minW),w - (verticalScroll ? SystemInformation.VerticalScrollBarWidth : 0));
                int height = Math.Max(Px(minH),h - (width > w ? SystemInformation.HorizontalScrollBarHeight : 0));
                viewport.AutoScroll = verticalScroll || width > w;
                viewport.AutoScrollPosition = Point.Empty;
                panes.Location = Point.Empty;
                panes.Panel1MinSize = panes.Panel2MinSize = 1;
                panes.Panel1Collapsed = false;
                panes.Panel2Collapsed = false;
                panes.Size = new(width,height);
                panes.Orientation = stacked ? Orientation.Horizontal : Orientation.Vertical;
                if (mode is 3 or 4)
                {
                    panes.Panel1Collapsed = (mode==3)==first;
                    panes.Panel2Collapsed = !panes.Panel1Collapsed;
                }
                else
                {
                    int length = (stacked ? height : width) - panes.SplitterWidth;
                    int min1 = Px(stacked ? 620 : 880), min2 = Px(stacked ? 540 : 570);
                    if(first) (min1,min2)=(min2,min1);
                    double ratio=stacked ? heightRatio : widthRatio;
                    panes.SplitterDistance = Math.Clamp((int)Math.Round(length*(first ? 1-ratio : ratio)),min1,length-min2);
                    panes.Panel1MinSize = min1;
                    panes.Panel2MinSize = min2;
                }
            }
            finally { viewport.ResumeLayout(true); resizing = false; }
        }
        panes.SplitterMoved += (_,_) =>
        {
            if (resizing || panes.Panel1Collapsed || panes.Panel2Collapsed) return;
            if (panes.Orientation == Orientation.Vertical)
                widthRatio = (first ? panes.Panel2.Width : panes.Panel1.Width) / (double)Math.Max(1,panes.Width-panes.SplitterWidth);
            else heightRatio = (first ? panes.Panel2.Height : panes.Panel1.Height) / (double)Math.Max(1,panes.Height-panes.SplitterWidth);
        };
        view.SelectedIndexChanged += (_,_) => { viewport.AutoScrollPosition = Point.Empty; Arrange(); };
        main.VisibleChanged += (_,_) => Arrange();
        viewport.SizeChanged += (_,_) => Arrange();
        void Place(bool mapFirst)
        {
            if(first==mapFirst) return;
            first=mapFirst;
            panes.Panel1.Controls.Add(first ? fullMap : fullResources);
            panes.Panel2.Controls.Add(first ? fullResources : fullMap);
            Arrange();
        }
        void Drag(Label grip,Form other)
        {
            grip.Cursor=Cursors.SizeAll;
            hints.SetToolTip(grip,"Drag onto the other section to swap positions");
            grip.MouseDown+=(_,e)=>{ if(e.Button==MouseButtons.Left) grip.Capture=true; };
            grip.MouseUp+=(_,e)=>{
                grip.Capture=false;
                if(e.Button==MouseButtons.Left && other.Visible &&
                    other.ClientRectangle.Contains(other.PointToClient(grip.PointToScreen(e.Location)))) Place(!first);
            };
        }
        Drag(fullMap.Grip,fullResources);
        Drag(fullResources.Grip,fullMap);
        ConfigureProfiles(layouts,()=>new(view.SelectedIndex,widthRatio,heightRatio,first,
            fullResources.CaptureLayout(),fullMap.ReadView(),WindowState==FormWindowState.Normal ? Bounds : RestoreBounds,
            WindowState!=FormWindowState.Normal),p=>{
                widthRatio=Math.Clamp(p.Width,.05,.95);
                heightRatio=Math.Clamp(p.Height,.05,.95);
                Place(p.MapFirst);
                view.SelectedIndex=Math.Clamp(p.View,0,4);
                Arrange();
                fullResources.RestoreLayout(p.Resources);
                fullMap.RestoreView(p.Map);
            },()=>Place(!first));
        reset.Click += (_,_) =>
        {
            widthRatio = .59;
            heightRatio = .53;
            view.SelectedIndex = 0;
            viewport.AutoScrollPosition = Point.Empty;
            Place(false);
            fullMap.RestoreView(new());
            fullResources.ResetPanels();
            Arrange();
        };
    }
}
