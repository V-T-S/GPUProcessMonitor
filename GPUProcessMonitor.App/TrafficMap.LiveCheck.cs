using System.Net;
using System.Net.NetworkInformation;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private CheckBox livePing=null!;

    internal async Task LiveRoutes(bool verify)
    {
        livePing.Checked=true;
        showRows?.Invoke(true);
        if(!verify) return;
        string folder=Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root,"RouteChecks",DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        void Report(string line)=>File.AppendAllText(Path.Combine(folder,"results.txt"),line+Environment.NewLine);
        try
        {
            Directory.CreateDirectory(folder);
            var tested=new HashSet<string>();
            var processes=new HashSet<string>();
            for(int n=1;n<=2;n++)
            {
                await Task.Delay(4500);
                if(IsDisposed || screen==null || !rotating || !livePing.Checked) return;
                var established=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                    .Where(c=>c.State==TcpState.Established).Select(c=>c.RemoteEndPoint.Address.ToString()).ToHashSet();
                var row=rows.OrderBy(r=>processes.Contains(r.Name)).FirstOrDefault(r=>r.Place!=null && !tested.Contains(r.Ip.Ip)
                    && established.Contains(r.Ip.Ip) && LiveLatency.Shared.Display(r.Ip.Ip).EndsWith(" ms"));
                if(row==null) { Report("No additional responding active endpoint"); break; }
                string ip=row.Ip.Ip;
                tested.Add(ip);
                processes.Add(row.Name);
                Report($"Route {n} {row.Name} {LiveLatency.Shared.Display(ip)}");
                TraceGlobe(IPAddress.Parse(ip));
                var seen=new Dictionary<int,PointF>();
                var motion=new HashSet<int>();
                var captured=new HashSet<int>();
                var deadline=Environment.TickCount64+95000;
                while(!IsDisposed && screen!=null && clearTrace.Visible && Environment.TickCount64<deadline)
                {
                    await Task.Delay(140);
                    if(IsDisposed || screen==null || !clearTrace.Visible || rotating || !canvas.Motion) return;
                    if(canvas.HopCount==0 && traceRequest!=null) continue;
                    if(traceRequest==null && captured.Count==canvas.HopCount && motion.Count==canvas.HopCount) break;
                    using var shot=new Bitmap(canvas.Width,canvas.Height);
                    string? info=null;
                    int number=0;
                    canvas.InspectHop=(hop,label,points,dot)=>{
                        number=hop.Number;
                        if(seen.TryGetValue(number,out var prior) && Math.Abs(prior.X-dot.X)+Math.Abs(prior.Y-dot.Y)>1) motion.Add(number);
                        seen[number]=dot;
                        bool bounds=points.All(p=>p.X>=10 && p.X<canvas.Width-10 && p.Y>=40 && p.Y<canvas.Height-10);
                        bool distinct=points.SelectMany((p,i)=>points.Take(i).Select(q=>Math.Pow(p.X-q.X,2)+Math.Pow(p.Y-q.Y,2))).All(d=>d>=441);
                        bool fits=TextRenderer.MeasureText(label,canvas.Font).Width<canvas.Width-8;
                        info=$"{label} | markers={points.Count} bounds={bounds} separate={distinct} fits={fits}";
                    };
                    try { canvas.DrawToBitmap(shot,canvas.ClientRectangle); }
                    finally { canvas.InspectHop=null; }
                    if(info!=null && captured.Add(number))
                    {
                        shot.Save(Path.Combine(folder,$"route-{n}-hop-{number:00}.png"),System.Drawing.Imaging.ImageFormat.Png);
                        Report(info);
                    }
                }
                if(IsDisposed || screen==null || !clearTrace.Visible) return;
                Report($"Hops={canvas.HopCount} captured={captured.Count} animated={motion.Count}");
                ClearTrace();
                rotation.PerformClick();
                showRows?.Invoke(true);
            }
            Report($"Full screen={screen!=null} rotating={rotating} ping={livePing.Checked}");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NetworkInformationException or System.Runtime.InteropServices.ExternalException)
        {
            if(!IsDisposed) status.Text=ex.Message;
        }
    }
}

