using GPUProcessMonitor.Core;
namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    internal async Task CheckAllRoutes(bool verify)
    {
        livePing.Checked=true;
        autoTrace.Checked=verify;
        showRows?.Invoke(true);
        if(!verify) return;
        string folder=Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root,"MultiChecks",DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        void Log(string line)=>File.AppendAllText(Path.Combine(folder,"results.txt"),line+Environment.NewLine);
        var assigned=new Dictionary<ProcessKey,int>();
        int missing=0,conflicts=0,overlap=0,stale=0;
        int[] frames=new int[2];
        var previous=new HashSet<(ProcessKey,string)>();
        void Inspect(int ready,int segments,int dots,int markers,int drawn)
        {
            var list=canvas.Paths!;
            var complete=list.Where(p=>p.Hops.Length>0).ToArray();
            if(complete.Length==0) return;
            frames[canvas.Globe?1:0]++;
            if(ready!=complete.Length || dots!=ready || segments!=complete.Sum(p=>p.Hops.Length)) missing++;
            if(markers!=drawn) overlap++;
            if(list.Select(p=>p.Key).Distinct().Count()!=list.Select(p=>p.Color.ToArgb()).Distinct().Count()) conflicts++;
            foreach(var p in list)
            {
                if(assigned.TryGetValue(p.Key,out var old) && old!=p.Color.ToArgb()) conflicts++;
                assigned[p.Key]=p.Color.ToArgb();
            }
            var current=complete.Select(p=>(p.Key,p.Ip)).ToHashSet();
            foreach(var r in rows)
                if(previous.Contains((r.Key,r.Ip.Ip)) && !current.Contains((r.Key,r.Ip.Ip))) stale++;
            previous=current;

        }
        void Sample(string name)
        {
            using var shot=new Bitmap(canvas.Width,canvas.Height);
            canvas.DrawToBitmap(shot,canvas.ClientRectangle);
            shot.Save(Path.Combine(folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            var list=canvas.Paths??[];
            Log($"{name} {DateTime.Now:T} pairs={list.Length} IPs={paths.Count} PIDs={colors.Count} colors={colors.Values.Distinct().Count()} ping replies={paths.Keys.Count(k=>LiveLatency.Shared.Display(k).EndsWith(" ms"))} hops={list.Sum(p=>p.Hops.Length)} "+string.Join(" ",paths.Values.GroupBy(p=>p.Pending?"Running":p.State).Select(g=>$"{g.Key}={g.Count()}")));
            Log($"frames 2D={frames[0]} 3D={frames[1]} drawing failures={missing} overlaps={overlap} lost={stale} color conflicts={conflicts}");
        }
        async Task CheckToggle(string name)
        {
            var session=autoRun;
            int before=frames.Sum(),received=hopReplies;
            traceVisibility.PerformClick();
            Sample(name+"-hidden");
            for(int i=0;i<80 && !IsDisposed && screen!=null && autoTrace.Checked && canvas.TracesHidden;i++)
            {
                await Task.Delay(150);
                if(i>=12 && hopReplies>received) break;
            }
            if(IsDisposed || screen==null || !autoTrace.Checked || !canvas.TracesHidden) return;
            int hiddenDraws=frames.Sum()-before;
            int updates=hopReplies-received;
            traceVisibility.PerformClick();
            Sample(name+"-shown");
            Log($"{name}: hidden overlay draws={hiddenDraws}, new hops while hidden={updates}, same session={session!=null && session==autoRun}, ping={livePing.Checked}, rotation={rotating}, restored={!canvas.TracesHidden && frames.Sum()>before+hiddenDraws}");
        }
        try
        {
            Directory.CreateDirectory(folder);
            Log("Checking live map");
            canvas.InspectPaths=Inspect;
            var projection=rotation.Parent!.Controls.OfType<Button>().Single(b=>b.AccessibleName=="Map projection");
            for(int n=0;n<30;n++)
            {
                await Task.Delay(1000);
                if(IsDisposed || screen==null || !autoTrace.Checked || !rotating) return;
                if(n>=9 && paths.Values.Count(p=>p.State=="Reached")>=3) break;
            }
            Sample("globe");
            await CheckToggle("globe");
            if(IsDisposed || screen==null || !autoTrace.Checked) return;
            projection.PerformClick();
            await Task.Delay(12000);
            if(IsDisposed || screen==null || !autoTrace.Checked || canvas.Globe) return;
            Sample("flat");
            await CheckToggle("flat");
            if(IsDisposed || screen==null || !autoTrace.Checked) return;
            projection.PerformClick();
            if(!rotating) rotation.PerformClick();
            showRows?.Invoke(true);
            await Task.Delay(10000);
            if(IsDisposed || screen==null || !autoTrace.Checked) return;
            Sample("restored");
            Log($"Fullscreen={screen!=null} globe={canvas.Globe} rotate={rotating} livePing={livePing.Checked} autoTrace={autoTrace.Checked}");
            foreach(var p in (canvas.Paths??[]).DistinctBy(p=>p.Key))
                Log($"{p.Process} PID {p.Key.Pid} #{p.Color.ToArgb()&0xffffff:X6}");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { if(!IsDisposed) status.Text=ex.Message; }
        finally { canvas.InspectPaths=null; }
    }
}


