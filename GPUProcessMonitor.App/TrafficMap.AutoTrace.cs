using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly CheckBox autoTrace=new(){Text="Auto trace all",Dock=DockStyle.Fill,
        FlatStyle=FlatStyle.Flat,ForeColor=Theme.Mint,AccessibleName="Auto trace all active connections"};
    private readonly Button routeDetails=Theme.Button("Hop details");
    private sealed record PathView(string Process,ProcessKey Key,string Ip,Color Color,RouteHop[] Hops,string State);
    private sealed class PathCache
    {
        public long LastSeen,Next;
        public bool Pending;
        public RouteHop[] Hops=[];
        public string State="Queued";
    }
    private readonly Dictionary<string,PathCache> paths=[];
    private readonly Dictionary<ProcessKey,Color> colors=[];
    private readonly Dictionary<(ProcessKey Key,string Ip),(string Name,long Last)> owners=[];
    private readonly System.Windows.Forms.Timer traceTimer=new(){Interval=500};
    private CancellationTokenSource? autoRun;
    private int nextColor,hopReplies;
    private Form? hopWindow;
    private Action? refreshDetails;

    private void SetupAutoTrace()
    {
        traceTimer.Tick+=(_,_)=>ScheduleRoutes();
        autoTrace.CheckedChanged+=(_,_)=>{
            if(autoTrace.Checked)
            {
                ClearTrace();
                if(country!=null) SelectCountry(null);
                if(links==null) ShowProcess(null);
                autoRun=new();
                routeDetails.Visible=true;
                SetTraceVisibility(true);
                if(!canvas.Motion) resumeMotion?.Invoke();
                RefreshLinks();
                traceTimer.Start();
                ScheduleRoutes();
            }
            else StopRoutes();
        };
        routeDetails.Visible=false;
        routeDetails.Click+=(_,_)=>ShowHops();
        Disposed+=(_,_)=>{ StopRoutes(); traceTimer.Dispose(); };
        grid.CellFormatting+=(_,e)=>{
            if(autoRun!=null && e.ColumnIndex==0 && e.RowIndex>=0 && e.RowIndex<rows.Length &&
               colors.TryGetValue(rows[e.RowIndex].Key,out var color) && e.CellStyle!=null)
                e.CellStyle.ForeColor=color;
        };
    }

    private void StopRoutes()
    {
        traceTimer.Stop();
        autoRun?.Cancel();
        autoRun?.Dispose();
        autoRun=null;
        paths.Clear(); owners.Clear(); colors.Clear(); nextColor=0;
        if(hopWindow is {IsDisposed:false}) hopWindow.Close();
        if(IsDisposed || Disposing) return;
        routeDetails.Visible=false;
        SetTraceVisibility(false);
        canvas.SetPaths(null);
        refreshDetails?.Invoke();
        grid.Invalidate();
    }

    private Color ProcessColor(ProcessKey key)
    {
        if(colors.TryGetValue(key,out var value)) return value;
        // Keep the strongest separation available, even as processes come and go.
        int best=-1;
        Color chosen=default;
        for(int i=0;i<36 || best<=0;i++)
        {
            double angle=nextColor++*2.39996323;
            int Channel(double offset)=>(int)(165+87*Math.Cos(angle+offset));
            var candidate=Color.FromArgb(Channel(0),Channel(-2*Math.PI/3),Channel(2*Math.PI/3));
            if(i>=36) candidate=Color.FromArgb(100+i%154,110+(i/154)%144,130+(i/22176)%124);
            int distance=colors.Values.Select(c=>Math.Abs(candidate.R-c.R)+Math.Abs(candidate.G-c.G)+Math.Abs(candidate.B-c.B))
                .DefaultIfEmpty(999).Min();
            if(distance>best) { chosen=candidate; best=distance; }
        }
        return colors[key]=chosen;
    }

    private void ObserveRoutes()
    {
        if(autoRun==null) return;
        long now=Environment.TickCount64;
        foreach(var r in rows)
        {
            if(!LiveLatency.Unicast(r.Ip.Ip,out _)) continue;
            if(!paths.TryGetValue(r.Ip.Ip,out var path)) paths[r.Ip.Ip]=path=new();
            path.LastSeen=now;
            owners[(r.Key,r.Ip.Ip)]=(r.Name,now);
            ProcessColor(r.Key);
        }
        // A single empty sample should not erase a completed route.
        bool filtered=country!=null || filter!=null || search.TextLength>0;
        foreach(var (key,owner) in owners.ToArray())
            if(now-owner.Last>30000 || filtered && owner.Last!=now) owners.Remove(key);
        foreach(var (ip,path) in paths.ToArray())
            if(!path.Pending && now-path.LastSeen>30000) paths.Remove(ip);
        var keys=owners.Keys.Select(k=>k.Key).ToHashSet();
        foreach(var key in colors.Keys.Where(k=>!keys.Contains(k)).ToArray()) colors.Remove(key);
        PublishPaths();
    }

    private void PublishPaths()
    {
        if(autoRun==null) return;
        var display=owners.Select(pair=>{
            var (key,ip)=pair.Key;
            var path=paths[ip];
            return new PathView(pair.Value.Name,key,ip,colors[key],path.Hops,
                path.Pending?"Tracing":path.State);
        }).ToArray();
        canvas.SetPaths(display);
        refreshDetails?.Invoke();
    }

    private void ScheduleRoutes()
    {
        if(autoRun==null || world==null || !canvas.Visible || InHistory) return;
        long now=Environment.TickCount64;
        var current=rows.Select(r=>r.Ip.Ip).ToHashSet();
        int available=2-paths.Values.Count(p=>p.Pending);
        foreach(var (ip,path) in paths.Where(p=>current.Contains(p.Key) && !p.Value.Pending && p.Value.Next<=now)
            .OrderBy(p=>p.Value.Next).ThenByDescending(p=>LiveLatency.Shared.Display(p.Key).EndsWith(" ms")).Take(available).ToArray())
        {
            if(!LiveLatency.Unicast(ip,out var address)) continue;
            path.Pending=true;
            _=RefreshPath(address,world,path,autoRun.Token);
        }
    }

    private async Task RefreshPath(System.Net.IPAddress address,WorldData geography,PathCache path,CancellationToken token)
    {
        var fresh=new List<RouteHop>();
        bool first=path.Hops.Length==0;
        try
        {
            await CollectRoute(address,geography,hop=>{
                fresh.Add(hop);
                hopReplies++;
                if(first) { path.Hops=fresh.ToArray(); PublishPaths(); }
            },token);
            if(token.IsCancellationRequested) return;
            bool reached=fresh.LastOrDefault()?.Address==address.ToString();
            bool retain=!first && !reached && (path.State is "Reached" or "Previous" || fresh.Count(h=>h.Address!="No reply")<path.Hops.Count(h=>h.Address!="No reply"));
            if(!retain) path.Hops=fresh.ToArray();
            path.State=reached?"Reached":retain?"Previous":"Partial";
        }
        catch(OperationCanceledException) { }
        catch(Exception e) when(e is System.Net.NetworkInformation.PingException or InvalidOperationException or System.Net.Sockets.SocketException)
        { path.State=path.Hops.Length==0?"Unavailable":"Previous"; }
        finally
        {
            path.Pending=false;
            path.Next=Environment.TickCount64+120000;
            if(!token.IsCancellationRequested) PublishPaths();
        }
    }

    private void ShowHops()
    {
        if(hopWindow!=null) { hopWindow.Activate(); return; }
        var form=hopWindow=new Form { Text="Active routes   /   Hop details",BackColor=Theme.Background,
            ForeColor=Theme.Ink,Size=new(960,540),StartPosition=FormStartPosition.CenterParent,Font=Theme.Face(10) };
        var table=new ThemedGrid { Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,RowHeadersVisible=false,BackgroundColor=Theme.Panel,
            EnableHeadersVisualStyles=false,GridColor=Theme.Line,BorderStyle=BorderStyle.None,
            ColumnHeadersDefaultCellStyle=new(){BackColor=Theme.Raised,ForeColor=Theme.Ink},
            DefaultCellStyle=new(){BackColor=Theme.Panel,ForeColor=Theme.Ink,SelectionBackColor=Theme.Selected},
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,VirtualMode=true };
        foreach(var title in new[]{"Process","PID","Destination","Hop","Responder","Time","Country estimate","Status"})
        {
            int i=table.Columns.Add(title,title);
            table.Columns[i].SortMode=DataGridViewColumnSortMode.NotSortable;
            table.Columns[i].FillWeight=i is 1 or 3?46:i is 2 or 4?150:105;
        }
        (PathView Path,RouteHop? Hop)[] items=[];
        table.CellValueNeeded+=(_,e)=>{
            if(e.RowIndex<0 || e.RowIndex>=items.Length) return;
            var (p,h)=items[e.RowIndex];
            e.Value=e.ColumnIndex switch {0=>p.Process,1=>p.Key.Pid,2=>p.Ip,3=>h?.Number,4=>h?.Address,
                5=>h?.Time,6=>h?.Place?.Name??"—",_=>p.State};
        };
        table.CellFormatting+=(_,e)=>{
            if(e.RowIndex>=0 && e.RowIndex<items.Length && e.ColumnIndex==0 && e.CellStyle!=null)
                e.CellStyle.ForeColor=items[e.RowIndex].Path.Color;
        };
        refreshDetails=()=>{
            items=(canvas.Paths??[]).SelectMany(p=>p.Hops.Cast<RouteHop?>().DefaultIfEmpty().Select(h=>(p,h))).ToArray();
            if(table.RowCount!=items.Length) table.RowCount=items.Length;
            table.Invalidate();
        };
        form.Controls.Add(table);
        form.Shown+=(_,_)=>Theme.DarkTitle(form);
        form.FormClosed+=(_,_)=>{ hopWindow=null; refreshDetails=null; };
        refreshDetails();
        form.Show((Form)canvas.TopLevelControl!);
    }
}
