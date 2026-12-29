using System.Runtime.InteropServices;
using GPUProcessMonitor.Core;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

/// <param name="Publisher">Null when Windows does not trust a signature of the file.</param>
internal sealed record NewProgram(BlockedConnection Connection, string? Publisher, string Why)
{
    public string Name => Path.GetFileName(Connection.Program);
}

/// <summary>A small window in the corner. It never takes the keyboard away from the program in use.</summary>
internal sealed class NewProgramNotice : Form
{
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    /// <summary>A game, video or presentation fills the screen.</summary>
    public static bool ScreenBusy => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000008; return p; } }

    public NewProgramNotice(NewProgram item, int more, Action<bool> decide, Action later)
    {
        Text = "New program";
        AccessibleName = "New program notification";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Blue;
        Padding = new(2);
        ClientSize = new(LogicalToDeviceUnits(420), LogicalToDeviceUnits(236));
        var body = Theme.Layout([-1], 30, 40, 22, 38, 22, 34, -1);
        body.BackColor = Theme.Panel;
        body.Padding = new(12, 8, 12, 8);
        Label Line(string text, float size = 9.5f, bool bold = false, Color? color = null)
        {
            var label = Theme.Label(text, size, bold);
            label.ForeColor = color ?? Ink;
            body.Controls.Add(label);
            return label;
        }
        var c = item.Connection;
        Line(item.Name + (item.Publisher == null ? "  ·  Not signed" : "  ·  Signed"), 11, true, item.Publisher == null ? Orange : Ink);
        Line("Tried to connect out and was blocked, because no rule allows it.");
        Line($"To {c.Address}" + (c.Port > 0 ? $", port {c.Port}" : "") + $" ({c.Protocol})");
        Line("File: " + c.Program, 9, false, Soft);
        Line("Publisher: " + (item.Publisher ?? "unknown"), 9, false, Soft);
        Line(item.Why, 9, false, Soft);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        buttons.Controls.Add(new RoundButton("Allow…", () => { Close(); decide(false); }, ButtonLook.Primary) { AutoSize = true });
        buttons.Controls.Add(new RoundButton("Block…", () => { Close(); decide(true); }, ButtonLook.Danger) { AutoSize = true });
        buttons.Controls.Add(new RoundButton(more > 0 ? $"Not now ({more} more)" : "Not now", () => { Close(); later(); }) { AutoSize = true });
        body.Controls.Add(buttons);
        Controls.Add(body);
    }

    public void Place(bool visible)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = visible ? new(area.Right - Width - 16, area.Bottom - Height - 16) : new(-15000, -15000);
    }
}
