using System.Runtime.InteropServices;

namespace GPUProcessMonitor.App;

internal static partial class Theme
{
    public static Color Background = Color.FromArgb(15, 19, 26),
        Panel = Color.FromArgb(23, 29, 39), Raised = Color.FromArgb(33, 41, 54),
        Line = Color.FromArgb(47, 57, 72), Ink = Color.FromArgb(237, 242, 250),
        Soft = Color.FromArgb(161, 177, 199), Mint = Color.FromArgb(78, 226, 186),
        Blue = Color.FromArgb(109, 175, 255), Purple = Color.FromArgb(188, 155, 255),
        Orange = Color.FromArgb(255, 193, 110), Selected = Color.FromArgb(30, 65, 71);

    // One preference for every process table.
    public static bool ShowIcons = true;

    public static Font Face(float points, bool bold = false) =>
        new("Segoe UI", points, bold ? FontStyle.Bold : FontStyle.Regular);

    public static Label Label(string text, float points = 10, bool bold = false) => new()
    {
        Text = text, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        Font = Face(points, bold), Margin = Padding.Empty, ForeColor = Ink, UseMnemonic = false
    };
    public static RoundButton Button(string name) => new(name) { Dock = DockStyle.Fill, Margin = new(3, 5, 3, 5) };

    public static ComboBox Combo(string accessible, params string[] items)
    {
        var box = new PaletteCombo { AccessibleName = accessible, ForeColor = Ink, BackColor = Raised,
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new(4), IntegralHeight = true, Font = Face(10.5f) };
        box.Items.AddRange(items);
        if (items.Length > 0) box.SelectedIndex = 0;
        return box;
    }

    private sealed class BufferedTable : TableLayoutPanel
    {
        public BufferedTable() { DoubleBuffered=true; }
    }

    // Negative sizes share spare space proportionally. Other dimensions are logical pixels.
    public static TableLayoutPanel Layout(float[] columns, params float[] rows)
    {
        var table = new BufferedTable { Dock = DockStyle.Fill, ColumnCount = columns.Length,
            RowCount = rows.Length, Margin = Padding.Empty };
        foreach (float w in columns) table.ColumnStyles.Add(new(w < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(w)));
        foreach (float h in rows) table.RowStyles.Add(new(h < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(h)));
        return table;
    }

    public static string Rate(double? value) => value.HasValue ? $"{value:N1}%" : "—";
    public static string Memory(long? bytes) => bytes.HasValue ? $"{bytes / 1048576d:N1} MiB" : "—";

    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    public static void DarkTitle(Form window)
    {
        int value = 1;
        if (DwmSetWindowAttribute(window.Handle, 20, ref value, 4) != 0)
            DwmSetWindowAttribute(window.Handle, 19, ref value, 4);
    }

    public static Icon Logo() => new(typeof(Theme), "Monitor.ico");
}
internal sealed class MetricCard : Control
{
    private readonly Font large = Theme.Face(18, true), small = Theme.Face(9);
    private string value = "—", note = "";
    public MetricCard(string text)
    {
        Text = text;
        Dock = DockStyle.Fill;
        BackColor = Theme.Panel;
        Margin = new(4, 6, 4, 6);
        DoubleBuffered = true;
    }

    public void ShowValue(string number, string detail)
    {
        if (value == number && note == detail) return;
        (value, note) = (number, detail);
        AccessibleName = $"{Text} {number} {detail}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int Px(int n) => LogicalToDeviceUnits(n);
        int x = Px(16), width = Width - x * 2;
        void Draw(string s, Font f, Color c, int y, int h) => TextRenderer.DrawText(e.Graphics, s, f,
            new Rectangle(x, Px(y), width, Px(h)), c, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        using var path = RoundButton.Rounded(new(0, 0, Width - 1, Height - 1), Px(10));
        using var back = new SolidBrush(Theme.Panel);
        using var edge = new Pen(Theme.Line);
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.FillPath(back, path);
        e.Graphics.DrawPath(edge, path);
        Draw(Text, small, Theme.Soft, 6, 18);
        int left = x + TextRenderer.MeasureText(Text, small).Width;
        TextRenderer.DrawText(e.Graphics, note, small, new Rectangle(left, Px(6), Math.Max(0, Width - left - x), Px(18)), Theme.Soft,
            TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
        Draw(value, large, Theme.Ink, 23, 30);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { large.Dispose(); small.Dispose(); }
        base.Dispose(disposing);
    }
}
