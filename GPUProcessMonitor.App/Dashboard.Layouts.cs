using System.Text.Json;
using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

// Named layouts: window, Compare panels, world map and Monitor columns.
public sealed partial class Dashboard
{
    // Layouts saved by earlier versions have no Columns, MapOpen and MapHeight.
    private sealed record WindowLayout(CompareWindow.Workspace? Resources, TrafficMap.View? Map, Rectangle Bounds, bool Maximized,
        int? Columns = null, bool? MapOpen = null, int MapHeight = UsualMap);
    private sealed class LayoutStore
    {
        // The last view of the old dashboard stays in the file.
        public JsonElement? Last { get; set; }
        public Dictionary<string, WindowLayout>? Named { get; set; }
    }
    private readonly ComboBox layoutList = Combo("Saved layout", "Load layout…"), startList = Combo("Start screen", "Monitor", "Compare");
    private readonly RoundButton deleteLayout = new("Delete layout") { AutoSize = true, Enabled = false };
    private string? layoutFile;

    private void AddLayoutChoices(FlowLayoutPanel flow)
    {
        layoutFile = ownData ? Path.Combine(MonitorStorage.Root, "dashboard-layouts.json") : null;
        flow.Controls.Add(new RoundButton("Save layout as…", () => Guard(AskLayoutName)) { AutoSize = true });
        layoutList.Anchor = AnchorStyles.Left;
        layoutList.Width = LogicalToDeviceUnits(190);
        flow.Controls.Add(layoutList);
        flow.Controls.Add(deleteLayout);
        flow.Controls.Add(new RoundButton("Reset view", ResetView) { AutoSize = true });
        layoutList.DropDown += (_, _) => Guard(() => ListLayouts(layoutList.SelectedIndex > 0 ? layoutList.Text : null));
        layoutList.SelectionChangeCommitted += (_, _) => Guard(() =>
        {
            deleteLayout.Enabled = layoutList.SelectedIndex > 0;
            if (layoutList.SelectedIndex > 0 && ReadLayouts().Named!.TryGetValue(layoutList.Text, out var saved)) UseLayout(saved);
        });
        deleteLayout.Click += (_, _) => Guard(() =>
        {
            string name = layoutList.Text;
            if (!ConfirmDialog.Ask(this, $"Delete the layout “{name}”?", "Only the saved layout is deleted. The window stays as it is.", "This cannot be undone.", "Delete")) return;
            RemoveLayout(name);
        });
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { ShowError(e); }
    }

    // A damaged file is reported and never overwritten.
    private LayoutStore ReadLayouts()
    {
        var store = layoutFile != null && File.Exists(layoutFile) ? JsonSerializer.Deserialize<LayoutStore>(File.ReadAllText(layoutFile)) ?? new() : new();
        store.Named ??= [];
        return store;
    }

    private void WriteLayouts(LayoutStore store)
    {
        if (layoutFile == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(layoutFile)!);
        string temp = layoutFile + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(store));
        File.Move(temp, layoutFile, true);
    }

    private void ListLayouts(string? selected)
    {
        var names = ReadLayouts().Named!.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        layoutList.Items.Clear();
        layoutList.Items.Add("Load layout…");
        layoutList.Items.AddRange([.. names]);
        layoutList.SelectedIndex = selected == null ? 0 : Array.IndexOf(names, selected) + 1;
        deleteLayout.Enabled = layoutList.SelectedIndex > 0;
    }

    private void AskLayoutName()
    {
        var known = ReadLayouts().Named!;
        using var dialog = new NameDialog("Save layout as", "Keeps the window size, the panels on Compare, the world map and the columns on Monitor.");
        if (!ShowInTaskbar) (dialog.StartPosition, dialog.Location) = (FormStartPosition.Manual, Location);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (known.ContainsKey(dialog.Value) && !ConfirmDialog.Ask(this, $"Replace the layout “{dialog.Value}”?", "The layout saved under this name is overwritten.", "This cannot be undone.", "Replace")) return;
        KeepLayout(dialog.Value);
    }

    private void KeepLayout(string name)
    {
        PrepareCompare();
        var store = ReadLayouts();
        store.Named![name] = new(compare!.CaptureLayout(), trafficMap?.ReadView() ?? mapView, WindowState == FormWindowState.Normal ? Bounds : RestoreBounds,
            WindowState == FormWindowState.Maximized, preferences.MonitorColumns, mapOpen, mapHeight);
        WriteLayouts(store);
        ListLayouts(name);
    }

    private void RemoveLayout(string name)
    {
        var store = ReadLayouts();
        store.Named!.Remove(name);
        WriteLayouts(store);
        ListLayouts(null);
    }

    private void UseLayout(WindowLayout saved)
    {
        if (saved.Bounds is { Width: > 0, Height: > 0 } bounds)
        {
            // The screen it was saved on may be gone.
            var area = ShowInTaskbar ? System.Windows.Forms.Screen.FromRectangle(bounds).WorkingArea : bounds;
            int w = Math.Min(area.Width, bounds.Width), h = Math.Min(area.Height, bounds.Height);
            WindowState = FormWindowState.Normal;
            Bounds = new(Math.Clamp(bounds.X, area.Left, area.Right - w), Math.Clamp(bounds.Y, area.Top, area.Bottom - h), w, h);
            if (saved.Maximized) WindowState = FormWindowState.Maximized;
        }
        PrepareCompare();
        if (saved.Resources != null) compare!.RestoreLayout(saved.Resources);
        if (saved.Columns is { } columns)
        {
            ApplyPreferences(CurrentPreferences() with { MonitorColumns = columns });
            ShowColumnChoice();
        }
        if (saved.Map != null)
        {
            mapView = saved.Map;
            trafficMap?.RestoreView(saved.Map);
        }
        if (saved.MapOpen is not { } open) return;
        mapHeight = Math.Clamp(saved.MapHeight, LowestMap, 1400);
        if (open) OpenMap(false);
        else CloseMap();
        ArrangeStage();
    }

    private void ResetView()
    {
        PrepareCompare();
        compare!.ResetLayout();
        var usual = SizeFromClientSize(LogicalToDeviceUnits(new Size(1340, 930)));
        UseLayout(new(null, new(), new(Location, usual), false, 0, false));
        layoutList.SelectedIndex = 0;
        deleteLayout.Enabled = false;
    }
}

internal sealed class NameDialog : Form
{
    private readonly TextBox name = new() { AccessibleName = "Name", MaxLength = 60, BackColor = Raised, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill };
    public string Value => name.Text.Trim();

    public NameDialog(string title, string about)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Face(10);
        BackColor = Theme.Panel;
        ForeColor = Ink;
        ClientSize = new(440, 168);
        Padding = new(20, 14, 20, 14);
        var root = Theme.Layout([-1], 48, 34, 10, 42);
        var note = Theme.Label(about, 9);
        note.ForeColor = Soft;
        root.Controls.Add(note, 0, 0);
        root.Controls.Add(name, 0, 1);
        var save = new RoundButton("Save", look: ButtonLook.Primary) { Dock = DockStyle.Fill, DialogResult = DialogResult.OK, Enabled = false };
        var cancel = new RoundButton("Cancel") { Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
        var buttons = Theme.Layout([-1, 110, 110], -1);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(save, 2, 0);
        root.Controls.Add(buttons, 0, 3);
        Controls.Add(root);
        name.TextChanged += (_, _) => save.Enabled = Value.Length > 0;
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = name;
        Shown += (_, _) => DarkTitle(this);
    }
}
