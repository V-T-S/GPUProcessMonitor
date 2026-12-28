using GPUProcessMonitor.Core;
using System.Net;
using System.Net.NetworkInformation;

namespace GPUProcessMonitor.App;

// All consumers and continuations run on the dashboard UI thread.
internal sealed class LiveLatency
{
    [ThreadStatic] private static LiveLatency? current;
    internal static LiveLatency Shared=>current??=new();
    private readonly Dictionary<string,(long Last,string Text)> readings=[];
    private readonly HashSet<string> pending=[];
    private HashSet<string> active=[];
    private CancellationTokenSource? run;
    private System.Windows.Forms.Timer? timer;
    private event Action? Changed;
    private bool Enabled=>run!=null;

    public static bool Unicast(string? text,out IPAddress address)
    {
        address=IPAddress.None;
        if(!IPAddress.TryParse(text,out var ip)) return false;
        if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
        if(ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Any) ||
            ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && ip.GetAddressBytes()[0] is 0 or >=224) return false;
        address=ip;
        return true;
    }
    public void Observe(Snapshot frame)
    {
        active=frame.Network.SelectMany(p=>p.Peers).Select(p=>p.Ip).ToHashSet();
        foreach(var ip in readings.Keys.Where(ip=>!active.Contains(ip)).ToArray()) readings.Remove(ip);
    }
    public string Display(string ip)
    {
        if(!Enabled || !active.Contains(ip)) return ip;
        if(readings.TryGetValue(ip,out var entry)) return $"{ip}  ·  {entry.Text}";
        return Unicast(ip,out _)?ip+"  ·  …":ip;
    }
    public static string Label(IpTraffic ip)=>Shared.Display(ip.Ip)+ip.Label[ip.Ip.Length..];
    public CheckBox Toggle(DataGridView grid)
    {
        var check=new CheckBox { Text="Live ping",AccessibleName="Live ping",AutoSize=false,
            Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,ForeColor=Theme.Mint,Checked=Enabled };
        void Sync()
        {
            if(grid.IsDisposed || check.IsDisposed) return;
            check.Checked=Enabled;
            if(grid.Visible && grid.ColumnCount>3) grid.InvalidateColumn(3);
        }
        Changed+=Sync;
        check.Disposed+=(_,_)=>Changed-=Sync;
        check.CheckedChanged+=(_,_)=>{
            if(check.Checked==Enabled) return;
            if(!check.Checked) { Stop(); return; }
            run=new();
            timer=new(){Interval=250};
            timer.Tick+=(_,_)=>Tick();
            timer.Start();
            Tick();
            Changed?.Invoke();
        };
        return check;
    }
    private void Tick()
    {
        if(run==null || pending.Count>=4) return;
        long now=Environment.TickCount64;
        foreach(string ip in active.Where(ip=>!pending.Contains(ip) && now-readings.GetValueOrDefault(ip).Last>=3000)
            .OrderBy(ip=>readings.GetValueOrDefault(ip).Last))
        {
            if(!Unicast(ip,out var address)) continue;
            pending.Add(ip);
            _=Measure(ip,address,run.Token);
            if(pending.Count>=4) break;
        }
    }
    private async Task Measure(string ip,IPAddress address,CancellationToken token)
    {
        string text;
        try
        {
            using var ping=new Ping();
            var reply=await ping.SendPingAsync(address,TimeSpan.FromMilliseconds(1200),new byte[32],null,token);
            text=reply.Status==IPStatus.Success?(reply.RoundtripTime==0?"<1 ms":$"{reply.RoundtripTime} ms"):"No reply";
        }
        catch(OperationCanceledException) { return; }
        catch(Exception e) when(e is PingException or InvalidOperationException or System.Net.Sockets.SocketException)
        { text="Unavailable"; }
        finally { if(!token.IsCancellationRequested) pending.Remove(ip); }
        if(token.IsCancellationRequested || !active.Contains(ip)) return;
        readings[ip]=(Environment.TickCount64,text);
        Changed?.Invoke();
    }
    public void Stop()
    {
        timer?.Dispose(); timer=null;
        run?.Cancel(); run?.Dispose(); run=null;
        pending.Clear(); readings.Clear();
        Changed?.Invoke();
    }
}
