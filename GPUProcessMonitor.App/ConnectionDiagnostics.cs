using System.Net;
using System.Net.NetworkInformation;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed class ConnectionDiagnostics : Form
{
    private readonly IPAddress address;
    private readonly Label result=Theme.Label("Waiting for reply",12,true);
    private readonly ThemedGrid hops=new() { Dock=DockStyle.Fill, AllowUserToAddRows=false,
        AllowUserToDeleteRows=false, ReadOnly=true, RowHeadersVisible=false, BorderStyle=BorderStyle.None,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor=Theme.Panel, GridColor=Line,
        EnableHeadersVisualStyles=false, ColumnHeadersDefaultCellStyle=new(){BackColor=Raised,ForeColor=Ink},
        DefaultCellStyle=new(){BackColor=Theme.Panel,ForeColor=Ink,SelectionBackColor=Selected} };
    private readonly Button ping=Theme.Button("Ping (ms)"), trace=Theme.Button("Trace route"), stop=Theme.Button("Stop");
    private readonly CheckBox repeat=new(){Text="Every 3 seconds",Dock=DockStyle.Fill,ForeColor=Soft};
    private CancellationTokenSource? running;

    public static void Attach(DataGridView grid,Func<int,string?> getIp,Action<IPAddress> globe,Action<IPAddress,bool>? open=null)
    {
        var menu=new ContextMenuStrip { Renderer=new Dashboard.LayoutRenderer(),ShowImageMargin=false };
        grid.Disposed+=(_,_)=>menu.Dispose();
        IPAddress? selected=null;
        void Open(bool route)
        {
            if(selected==null) return;
            if(open!=null) { open(selected,route); return; }
            if(grid.TopLevelControl is not Form parent) return;
            var dialog=new ConnectionDiagnostics(selected,route);
            dialog.Show(parent);
        }
        menu.Items.Add("Ping (ms)…",null,(_,_)=>Open(false));
        menu.Items.Add("Trace route…",null,(_,_)=>Open(true));
        menu.Items.Add("Trace on 3D globe…",null,(_,_)=>{ if(selected!=null) globe(selected); });
        grid.CellMouseDown+=(_,e)=>{
            if(e.Button!=MouseButtons.Right || e.RowIndex<0 || !LiveLatency.Unicast(getIp(e.RowIndex),out var ip)) return;
            selected=ip;
            menu.Items[0].Text=$"Ping (ms)   {ip}";
            menu.Show(Cursor.Position);
        };
    }

    public ConnectionDiagnostics(IPAddress ip,bool route)
    {
        address=ip;
        Text="Connection diagnostics";
        StartPosition=FormStartPosition.CenterParent;
        ClientSize=new(685,470);
        MinimumSize=new(595,340);
        BackColor=Background;
        ForeColor=Ink;
        Font=Face(10);
        var layout=Theme.Layout([-1],40,46,42,-1,46);
        layout.Padding=new(12);
        layout.Controls.Add(Theme.Label(ip.ToString(),14,true));
        var tools=Theme.Layout([116,130,85,-1],-1);
        tools.Controls.Add(ping);
        tools.Controls.Add(trace);
        tools.Controls.Add(stop);
        tools.Controls.Add(repeat);
        layout.Controls.Add(tools);
        result.ForeColor=Mint;
        layout.Controls.Add(result);
        foreach(var title in new[]{"Hop","Responder IP","Time (ms)","Status"}) hops.Columns.Add(title,title);
        hops.Columns[0].FillWeight=36;
        hops.Columns[1].FillWeight=185;
        foreach(DataGridViewColumn c in hops.Columns) c.SortMode=DataGridViewColumnSortMode.NotSortable;
        layout.Controls.Add(hops);
        layout.Controls.Add(Theme.Label("ICMP round-trip times. A missing reply can mean ICMP is filtered. The application’s route may differ.",9));
        Controls.Add(layout);
        ping.Click+=async (_,_)=>await Run(false);
        trace.Click+=async (_,_)=>await Run(true);
        repeat.CheckedChanged+=async (_,_)=>{ if(repeat.Checked && running==null) await Run(false); };
        stop.Click+=(_,_)=>running?.Cancel();
        FormClosing+=(_,_)=>running?.Cancel();
        Shown+=async (_,_)=>{ Theme.DarkTitle(this); await Run(route); };
    }

    private async Task Run(bool route)
    {
        if(running!=null) return;
        using var cancel=new CancellationTokenSource();
        running=cancel;
        using var probe=new Ping();
        ping.Enabled=trace.Enabled=false;
        repeat.Enabled=!route;
        stop.Enabled=true;
        hops.Rows.Clear();
        try
        {
            int n=0;
            do
            {
                n++;
                if(route || n==1) result.Text=route?$"Tracing hop {n} of 30":"Measuring latency…";
                var started=System.Diagnostics.Stopwatch.StartNew();
                var answer=await probe.SendPingAsync(address,TimeSpan.FromMilliseconds(1500),
                    new byte[32],new PingOptions(route?n:128,false),cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                bool reached=answer.Status==IPStatus.Success;
                bool transit=answer.Status==IPStatus.TtlExpired;
                string time=transit ? $"~{started.Elapsed.TotalMilliseconds:F1}" : reached ?
                    (answer.RoundtripTime==0?"<1":answer.RoundtripTime.ToString()) : "—";
                string status=answer.Status==IPStatus.TimedOut?"No reply":transit?"Hop":answer.Status.ToString();
                if(hops.RowCount>=100) hops.Rows.RemoveAt(0);
                int index=hops.Rows.Add(route?n.ToString():"Ping",answer.Address?.ToString()??"—",time,status);
                hops.FirstDisplayedScrollingRowIndex=Math.Max(0,index-hops.DisplayedRowCount(false)+1);
                result.Text=reached?$"{time} ms   •   "+(route?$"Destination reached in {n} hops":"Round trip"):status;
                if(route)
                {
                    if(reached || !transit && answer.Status!=IPStatus.TimedOut) break;
                    if(n>=30) { result.Text="No destination reply within 30 hops"; break; }
                }
                else
                {
                    if(!repeat.Checked) break;
                    await Task.Delay(3000,cancel.Token);
                    if(!repeat.Checked) break;
                }
            } while(true);
        }
        catch(OperationCanceledException) { if(!IsDisposed) result.Text="Stopped"; }
        catch(Exception ex) when(ex is PingException or System.Net.Sockets.SocketException or InvalidOperationException)
        { if(!IsDisposed) result.Text=ex.GetBaseException().Message; }
        finally
        {
            running=null;
            if(!IsDisposed) { repeat.Checked=false; ping.Enabled=trace.Enabled=repeat.Enabled=true; stop.Enabled=false; }
        }
    }
}
