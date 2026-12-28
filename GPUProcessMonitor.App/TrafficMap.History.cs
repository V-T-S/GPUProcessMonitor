using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    private readonly MapArchive? archive;
    private readonly ComboBox period = Combo("Map period","Live","Last hour","Last 24 hours","Last 7 days");
    private readonly ComboBox grouping = Combo("Group history","IP and domain","By process","By country","By IP","By domain");
    private readonly ComboBox speed = Combo("Replay speed","1×","2×","4×","8×");
    private readonly Button play, summary, reload;
    private readonly TrackBar timeline = new() { Dock = DockStyle.Fill, TickStyle = TickStyle.None,
        Minimum = 0, Maximum = 1, AccessibleName = "Replay timeline", Margin = new(6,10,6,0) };
    private readonly Label timeText = Theme.Label("",9);
    private readonly System.Windows.Forms.Timer replay = new() { Interval = 1000 };
    private CancellationTokenSource? reading;
    private MapPeriod? recorded;
    private int position = -1;
    private bool InHistory => period.SelectedIndex > 0;
    private sealed record HistoricRow(string Name, ProcessKey Key, string Place, string Ip, string Dns, Transfer Bytes);
    private HistoricRow[] historical = [];
    private string[] liveHeaders = [];
    private static readonly int[] Hours = [0,1,24,168];

    private Control HistoryBar(bool embedded)
    {
        var line = embedded ? Theme.Layout([-1],40,40) : Theme.Layout([132,143,79,69,64,-1,165,76], -1);
        var head = embedded ? Theme.Layout([126,-1,78,72,66,79], -1) : line;
        var help = Theme.Label(embedded ? "   Select a period for replay and totals." : "   Select a time range for totals and animated replay.",9);
        help.ForeColor = Soft;
        if (embedded)
        {
            var bottom = Theme.Layout([-1,170], -1);
            line.Controls.Add(head);
            line.Controls.Add(bottom);
            bottom.Controls.Add(timeline,0,0);
            bottom.Controls.Add(timeText,1,0);
        }
        Control[] items = embedded ? [period,grouping,play,summary,speed,reload] :
            [period,grouping,play,summary,speed,timeline,timeText,reload];
        for (int i = 0; i < items.Length; i++) head.Controls.Add(items[i],i,0);
        head.Controls.Add(help,1,0);
        head.SetColumnSpan(help,5);
        WireHistory();
        period.SelectedIndexChanged += (_, _) => help.Visible = !InHistory;
        return line;
    }

    private void WireHistory()
    {
        SetHistoryControls(false);
        period.SelectedIndexChanged += async (_, _) => await LoadHistory();
        reload.Click += async (_, _) => await LoadHistory();
        grouping.SelectedIndexChanged += (_, _) => DrawHistory();
        speed.SelectedIndexChanged += (_, _) => replay.Interval = 1000 >> Math.Max(0,speed.SelectedIndex);
        summary.Click += (_, _) => { StopReplay(); position = -1; DrawHistory(); };
        timeline.Scroll += (_, _) => { StopReplay(); Seek(timeline.Value); };
        play.Click += (_, _) =>
        {
            if (recorded == null || replay.Enabled) { StopReplay(); return; }
            if (position < 0 || position == timeline.Maximum) Seek(timeline.Minimum);
            play.Text = "Pause";
            replay.Start();
        };
        replay.Tick += (_, _) =>
        {
            if (recorded == null || position >= timeline.Maximum) { StopReplay(); return; }
            Seek(position+1);
        };
        Disposed += (_, _) => { reading?.Cancel(); replay.Dispose(); };
    }

    private void SetHistoryControls(bool available)
    {
        foreach (var item in new Control[] { grouping,summary,play,speed,timeline,reload }) item.Visible = InHistory;
        grouping.Enabled = summary.Enabled = play.Enabled = speed.Enabled = timeline.Enabled = available;
        timeText.ForeColor = Soft;
        reload.Enabled = InHistory;
        timeText.Text = InHistory ? "" : archive == null || !archive.Enabled ? "Recording off" : "Live  •  7-day history";
        if (links != null) ShowHistoryRows();
    }

    private void StopReplay() { replay.Stop(); play.Text = "Replay"; }

    private void Seek(int i)
    {
        position = timeline.Value = i;
        DrawHistory();
    }

    private async Task LoadHistory()
    {
        autoTrace.Checked=false;
        autoTrace.Enabled=!InHistory;
        ClearTrace();
        reading?.Cancel();
        StopReplay();
        recorded = null;
        position = -1;
        SetHistoryControls(false);
        if (liveHeaders.Length == 0) liveHeaders = grid.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText).ToArray();
        if (!InHistory)
        {
            for (int i = 0; i < grid.ColumnCount; i++)
            {
                grid.Columns[i].HeaderText = liveHeaders[i];
                grid.Columns[i].Visible = i switch { 2 => country == null, 7 or 8 => country != null, _ => true };
            }
            canvas.ReplayStart = null;
            if (data != null) Present(data);
            return;
        }
        historical = [];
        if (links == null) grid.RowCount = 0;
        else ShowPast();
        canvas.UpdateLinks([]);
        status.Text = "Reading local history…";
        if (archive == null) { status.Text = "No map archive in this session."; return; }
        using var request = new CancellationTokenSource();
        reading = request;
        try
        {
            int hours = Hours[period.SelectedIndex];
            var end = DateTimeOffset.UtcNow;
            var result = await Task.Run(() => archive.Read(end,hours,request.Token),request.Token);
            if (request.IsCancellationRequested || IsDisposed) return;
            recorded = result;
            bool any = result.Total.First.HasValue;
            if (any)
            {
                timeline.Minimum = 0;
                timeline.Maximum = Array.FindLastIndex(result.Frames,f => f.First.HasValue);
                timeline.Minimum = Array.FindIndex(result.Frames,f => f.First.HasValue);
                timeline.Value = timeline.Minimum;
            }
            SetHistoryControls(any);
            DrawHistory();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!IsDisposed && !request.IsCancellationRequested) status.Text = ex.Message; }
        finally { if (reading == request) reading = null; }
    }

    private static string Amount(long bytes)
    {
        string[] units = ["B","KiB","MiB","GiB","TiB","PiB"];
        int i = 0;
        double value = bytes;
        while (value >= 1024 && i < units.Length-1) { value /= 1024; i++; }
        return i == 0 ? $"{bytes:N0} B" : $"{value:N2} {units[i]}";
    }

    private static string HistoryTip(HistoricRow row)
    {
        var start = row.Key.CreatedFileTime is long t && t is > 0 and <= 2650467743999999999
            ? DateTime.FromFileTime(t).ToString("G") : "Unknown";
        return $"{row.Name}   PID {row.Key.Pid}   •   Started {start}\n" +
            $"{row.Bytes.Down:N0} bytes received   •   {row.Bytes.Up:N0} bytes sent\n" +
            string.Join("   ·   ",new[] {row.Place,row.Ip,row.Dns}.Where(s => s.Length > 0));
    }

    private object HistoryCell(int index, int column)
    {
        var r = historical[index];
        return column switch
        {
            0 => r.Name, 1 => r.Key.Pid, 2 => r.Place, 3 => r.Ip, 4 => r.Dns,
            5 => Amount(r.Bytes.Down), 6 => Amount(r.Bytes.Up), _ => ""
        };
    }

    private void DrawHistory()
    {
        if (recorded == null || world == null || !InHistory) return;
        canvas.ReplayStart = position < 0 ? null : Environment.TickCount64;
        canvas.ReplayInterval = replay.Interval;
        var slice = position < 0 ? recorded.Total : recorded.Frames[position];
        int mode = grouping.SelectedIndex;
        bool[] visible = [true,true,mode is 0 or 2 or 3,mode is 0 or 3,mode is 0 or 4,true,true,false,false];
        string[] titles = ["Process","PID","Country","Remote IP","DNS candidates","Downloaded","Uploaded"];
        for (int i = 0; i < grid.ColumnCount; i++)
        {
            if (i < titles.Length && grid.Columns[i].HeaderText != titles[i]) grid.Columns[i].HeaderText = titles[i];
            if (grid.Columns[i].Visible != visible[i]) grid.Columns[i].Visible = visible[i];
        }
        var hosts = new Dictionary<string,Country?>();
        var routes = new Dictionary<Country,Transfer>();
        var groups = new Dictionary<(string Name,ProcessKey Key,string Place,string Ip,string Dns),Transfer>();
        var term = search.Text.Trim();
        Transfer total = default;
        foreach (var (k,bytes) in slice.Bytes)
        {
            if (filter.HasValue && filter != k.Process) continue;
            if (!hosts.TryGetValue(k.Ip,out var place)) hosts[k.Ip] = place = world.Locate(k.Ip);
            if (country != null && country != place) continue;
            string location = place?.Name ?? "Local / unknown";
            string dns = k.Dns.Length == 0 ? "Unknown" : k.Dns.Contains(',') ? "Shared · " + k.Dns : k.Dns;
            if (term.Length > 0 && !$"{k.Name} {k.Process.Pid} {location} {k.Ip} {dns}".Contains(term,StringComparison.OrdinalIgnoreCase)) continue;
            if (place != null) routes[place] = routes.GetValueOrDefault(place)+bytes;
            var id = (k.Name,k.Process,visible[2] ? location : "",visible[3] ? k.Ip : "",visible[4] ? dns : "");
            groups[id] = groups.GetValueOrDefault(id)+bytes;
            total += bytes;
        }
        historical = groups.Select(k => new HistoricRow(k.Key.Name,k.Key.Key,k.Key.Place,k.Key.Ip,k.Key.Dns,k.Value))
            .OrderByDescending(r => r.Bytes.Down+r.Bytes.Up).ThenBy(r => r.Name).ToArray();
        if (links == null)
        {
            grid.RowCount = historical.Length;
            grid.ClearSelection();
            grid.Invalidate();
        }
        else ShowPast();
        canvas.UpdateLinks(routes.Select(r => new Link("",default,new IpTraffic("","","",r.Value.Down,r.Value.Up),r.Key)).ToArray());
        string warning = slice.Missing > 0 || recorded.DamagedBlocks > 0 ? "   •   Partial data" : "";
        if (archive?.Error != null) warning = "   •   " + archive.Error;
        timeText.Text = position < 0 ? $"Totals to {slice.End.LocalDateTime:MMM d HH:mm}" :
            $"{slice.Start.LocalDateTime:dd MMM HH:mm:ss}   +{(slice.End-slice.Start).TotalSeconds:0}s";
        var duration = TimeSpan.FromSeconds(Math.Min(slice.ObservedSeconds,(slice.End-slice.Start).TotalSeconds));
        status.Text = slice.First == null ? (position < 0 ?
            (archive?.Error ?? (archive?.Enabled == false ? "Recording is off in Settings." : "No recorded samples. Run elevated and refresh.")) :
            "No samples recorded during this interval.") :
            $"↓ {Amount(total.Down)}    ↑ {Amount(total.Up)}    •    {(int)duration.TotalHours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2} recorded" +
            (archive?.Enabled == false ? "   •   Recording off" : "") + warning;
    }
}
