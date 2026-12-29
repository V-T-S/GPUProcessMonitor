using System.Text.Json;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.App;

// The world map folds out below every screen.
public sealed partial class Dashboard
{
    private sealed class Stage : System.Windows.Forms.Panel
    {
        // Clicking something that is partly visible must not move the page under the pointer.
        protected override Point ScrollToControl(Control active) =>
            ClientRectangle.IntersectsWith(RectangleToClient(active.RectangleToScreen(active.ClientRectangle))) ? DisplayRectangle.Location : base.ScrollToControl(active);
    }

    private sealed record MapMemory(bool Open, int Height, TrafficMap.View? View);
    // The screens are laid out for at least this height. Lower windows scroll between the screen and the map.
    private const int Gutter = 18, LowestScreen = 528, LowestMap = 400, UsualMap = 460;
    private readonly Stage stage = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly System.Windows.Forms.Panel stageBody = new() { Margin = Padding.Empty };
    private readonly System.Windows.Forms.Panel mapGrip = new() { Cursor = Cursors.HSplit, Visible = false, AccessibleName = "Resize the map" };
    private RoundButton? foldButton;
    private int mapHeight = UsualMap, seenHeight;
    private bool mapOpen, arranging;
    private TrafficMap.View? mapView;
    private (long Alerts, int Reviews) countedMapAlerts = (-1, -1);
    private HashSet<(ProcessKey Key, string Ip)> mapAlerts = [];
    private static string MapFile => Path.Combine(MonitorStorage.Root, "map-view.json");

    private Control BuildStage()
    {
        ThemedGrid.DarkScroll(stage);
        host.Dock = DockStyle.None;
        foldButton = new RoundButton("▸ World map", () => OpenMap(), ButtonLook.Navigation);
        stageBody.Controls.Add(host);
        stageBody.Controls.Add(foldButton);
        stageBody.Controls.Add(mapGrip);
        stage.Controls.Add(stageBody);
        stage.SizeChanged += (_, _) => ArrangeStage();
        mapGrip.Paint += (_, e) =>
        {
            using var brush = new SolidBrush(Theme.Soft);
            e.Graphics.FillRectangle(brush, mapGrip.Width / 2 - 22, mapGrip.Height / 2 - 1, 44, 2);
        };
        mapGrip.MouseMove += (_, e) =>
        {
            if (!mapGrip.Capture || e.Button != MouseButtons.Left) return;
            // Measured from the bottom edge, which stays where it is.
            int height = stage.Height - stage.PointToClient(mapGrip.PointToScreen(e.Location)).Y - mapGrip.Height / 2;
            mapHeight = Math.Clamp(height * 96 / DeviceDpi, LowestMap, 1400);
            ArrangeStage(true);
        };
        mapGrip.DoubleClick += (_, _) => { mapHeight = UsualMap; ArrangeStage(true); };
        hints.SetToolTip(mapGrip, "Drag to resize the map. Double-click for the usual size.");
        return stage;
    }

    private void ArrangeStage(bool reveal = false)
    {
        if (arranging || stage.Width < 50 || stage.Height < 50) return;
        arranging = true;
        try
        {
            int Px(int n) => LogicalToDeviceUnits(n);
            // The scrollbar uses the empty margin at the right, so opening the map never makes the screens narrower.
            int width = stage.Width - Px(Gutter), height = stage.Height;
            if (!mapOpen)
            {
                stage.AutoScroll = false;
                stageBody.SetBounds(0, 0, width, height);
                host.SetBounds(0, 0, width, height - Px(44));
                foldButton!.SetBounds(0, height - Px(40), width, Px(36));
                return;
            }
            int grip = Px(12), map = Math.Clamp(Px(mapHeight), Px(LowestMap), Math.Max(Px(LowestMap), height - grip));
            int top = Math.Max(Px(LowestScreen), height - grip - map), total = top + grip + map;
            // A map that was completely visible stays visible when the window changes its size.
            int before = -stage.AutoScrollPosition.Y;
            bool scroll = total > height, atEnd = reveal || seenHeight > 0 && before >= stageBody.Height - seenHeight - 2;
            seenHeight = height;
            stage.AutoScroll = scroll;
            stageBody.SetBounds(0, stage.AutoScrollPosition.Y, width, total);
            host.SetBounds(0, 0, width, top);
            mapGrip.SetBounds(0, top, width, grip);
            trafficMap?.SetBounds(0, top + grip, width, map);
            if (scroll) stage.AutoScrollPosition = new(0, atEnd ? total : before);
        }
        finally { arranging = false; }
    }

    private TrafficMap OpenMap(bool reveal = true)
    {
        bool opening = !mapOpen;
        if (trafficMap == null)
        {
            trafficMap = new TrafficMap(archive, new(CloseMap, key => OpenBehavior(key), ip => ShowPing(ip, false), MapAlerts, AlertAddress, BlockAddress))
                { TopLevel = false, FormBorderStyle = FormBorderStyle.None, MinimumSize = Size.Empty, ShowInTaskbar = false, Visible = false };
            stageBody.Controls.Add(trafficMap);
            if (mapView != null) trafficMap.RestoreView(mapView);
        }
        if (opening)
        {
            mapOpen = true;
            foldButton!.Visible = false;
            mapGrip.Visible = true;
            ArrangeStage(reveal);
            trafficMap.Show();
            FollowMap();
            trafficMap.Unfold(lastSample);
        }
        if (reveal) stage.AutoScrollPosition = new(0, stageBody.Height);
        return trafficMap;
    }

    internal void StartMap(string look)
    {
        ShowMap(null);
        if (look != "--map") trafficMap!.Start(look != "--globe", look is "--orbit-ping" or "--orbit-all");
    }

    private void CloseMap()
    {
        if (!mapOpen) return;
        trafficMap!.Fold();
        trafficMap.Hide();
        mapOpen = false;
        seenHeight = 0;
        mapGrip.Visible = false;
        foldButton!.Visible = true;
        ArrangeStage();
        foldButton.Focus();
    }

    // The map shows the process of the current screen. Screens without one show all processes.
    private void FollowMap()
    {
        if (!mapOpen || trafficMap == null) return;
        var (key, name) = CurrentScreen switch
        {
            "Monitor" => (table.Selected?.Info.Key, table.Selected?.Info.Name),
            "Activity & evidence" => (activityScreen!.Subject, null),
            "Connections" => (connectionScope?.Key, connectionScope?.Name),
            _ => (null, null)
        };
        if (key is not { Verified: true }) key = null;
        trafficMap.Follow(key, name ?? (key is { } k ? NameOf(k) : ""));
    }

    private string NameOf(ProcessKey key) => EntryFor(key)?.Name ?? ProcessWith(key.Pid)?.Name ?? "Process";

    private HashSet<(ProcessKey Key, string Ip)> MapAlerts()
    {
        if (behavior is not { } monitor) return mapAlerts;
        var now = (monitor.AlertCount, reviews.Version);
        if (now == countedMapAlerts) return mapAlerts;
        countedMapAlerts = now;
        return mapAlerts = [.. monitor.SnapshotEvents().Where(e => e.Severity == "High" && reviews.State(e) == AlertState.ToReview)
            .Select(e => (e.Key, EventGroup.Target(e) ?? ""))];
    }

    private void RestoreMap()
    {
        if (!ownData) return;
        try
        {
            if (!File.Exists(MapFile) || JsonSerializer.Deserialize<MapMemory>(File.ReadAllText(MapFile)) is not { } saved) return;
            mapHeight = Math.Clamp(saved.Height, LowestMap, 1400);
            mapView = saved.View;
            if (saved.Open) OpenMap(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SaveMap()
    {
        if (!ownData) return;
        try
        {
            Directory.CreateDirectory(MonitorStorage.Root);
            string temp = MapFile + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new MapMemory(mapOpen, mapHeight, trafficMap?.ReadView() ?? mapView)));
            File.Move(temp, MapFile, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
