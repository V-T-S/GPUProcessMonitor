using System.Drawing.Drawing2D;
using static GPUProcessMonitor.App.Theme;

namespace GPUProcessMonitor.App;

internal enum ButtonLook { Normal, Primary, Danger, Navigation }

// Colors are read while painting, so a theme change needs no extra bookkeeping.
internal sealed class RoundButton : Button
{
    private bool hover;
    private ButtonLook look;
    private bool active;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ButtonLook Look { get => look; set { look = value; Invalidate(); } }
    // The current screen, theme or other chosen option.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Active
    {
        get => active;
        set
        {
            active = value;
            AccessibleDescription = value ? "Selected" : null;
            Invalidate();
        }
    }

    public RoundButton(string text, Action? click = null, ButtonLook look = ButtonLook.Normal)
    {
        Text = text;
        this.look = look;
        Font = Face(9.5f, look == ButtonLook.Primary);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
        Margin = new(0, 0, 6, 5);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        if (click != null) Click += (_, _) => click();
    }

    public override Size GetPreferredSize(Size proposed)
    {
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new(text.Width + LogicalToDeviceUnits(14), LogicalToDeviceUnits(30));
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var behind = Parent?.BackColor ?? Theme.Panel;
        g.Clear(behind);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool filled = active || look == ButtonLook.Primary;
        var fill = !Enabled ? Mix(Raised, behind, .5f) : filled ? (hover ? Mix(Mint, Ink, .2f) : Mint) : hover ? Line : Raised;
        var edge = !Enabled ? Line : filled ? fill : look == ButtonLook.Danger ? Orange : Mix(Line, Soft, .25f);
        var ink = !Enabled ? Mix(Soft, behind, .35f) : filled ? Theme.Background : look == ButtonLook.Danger ? Orange : Ink;
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Rounded(box, LogicalToDeviceUnits(7)))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(edge))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = Rounded(Rectangle.Inflate(box, -2, -2), LogicalToDeviceUnits(5));
            using var pen = new Pen(filled ? Theme.Background : Mint, 1.5f);
            g.DrawPath(pen, ring);
        }
        bool left = look == ButtonLook.Navigation;
        var area = left ? new Rectangle(LogicalToDeviceUnits(11), 0, Width - LogicalToDeviceUnits(14), Height) : ClientRectangle;
        TextRenderer.DrawText(g, Text, Font, area, ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter));
    }

    internal static Color Mix(Color a, Color b, float part) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

    internal static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

// A rounded section. Children inherit BackColor, and only the corners show what is behind.
internal sealed class Card : TableLayoutPanel
{
    public Card(float[] columns, params float[] rows)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        BackColor = Theme.Panel;
        Padding = new(14, 8, 14, 8);
        Margin = new(0, 0, 0, 10);
        ColumnCount = columns.Length;
        RowCount = rows.Length;
        foreach (float w in columns) ColumnStyles.Add(new(w < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(w)));
        foreach (float h in rows) RowStyles.Add(new(h < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(h)));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundButton.Rounded(new(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(10));
        using var brush = new SolidBrush(BackColor);
        using var pen = new Pen(Line);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
    }
}

// Asks the cache on every paint. The cache owns and may dispose its images, so none is kept here.
internal sealed class IconBox : Control
{
    private readonly Func<string?, Bitmap?> find;
    private string? file;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? File
    {
        get => file;
        set { if (file != value) { file = value; Invalidate(); } }
    }

    public IconBox(Func<string?, Bitmap?> find)
    {
        this.find = find;
        SetStyle(ControlStyles.Selectable, false);
        DoubleBuffered = true;
        TabStop = false;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        AccessibleRole = AccessibleRole.Graphic;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!Theme.ShowIcons) return;
        int size = Math.Min(Math.Min(Width, Height), LogicalToDeviceUnits(20));
        IconCache.Paint(e.Graphics, find(file), new(0, (Height - size) / 2, size, size));
    }
}

// The one prompt for anything that can lose work or break a program.
internal sealed class ConfirmDialog : Form
{
    internal sealed record Ways(bool Timed = false, string? OnlyProgram = null, bool AskScope = false, string? Option = null, bool OptionOn = true);
    /// <param name="Lasts">Null: until the user removes it.</param>
    internal sealed record Decision(TimeSpan? Lasts, bool EveryProgram, bool Option);
    private static readonly (string Text, TimeSpan? Lasts)[] Times = [("Choose how long…", null), ("10 minutes", TimeSpan.FromMinutes(10)), ("1 hour", TimeSpan.FromHours(1)),
        ("24 hours", TimeSpan.FromHours(24)), ("Until I remove it", null)];
    private readonly ComboBox? time, scope;
    private readonly CheckBox? option;

    private ConfirmDialog(string title, string risk, string undo, string action, Ways ways)
    {
        Text = "Confirm";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Face(10);
        BackColor = Theme.Panel;
        ForeColor = Ink;
        float scopeRow = ways.AskScope ? 42 : 0, timeRow = ways.Timed ? 64 : 0, optionRow = ways.Option != null ? 32 : 0;
        ClientSize = new(540, 308 + (int)(scopeRow + timeRow + optionRow));
        Padding = new(20, 16, 20, 14);
        var root = Theme.Layout([-1], 48, 110, 42, scopeRow, timeRow, optionRow, 38, 42);
        root.Controls.Add(Theme.Label(title, 13, true), 0, 0);
        var harm = Theme.Label("What can go wrong: " + risk, 10);
        harm.TextAlign = ContentAlignment.TopLeft;
        root.Controls.Add(harm, 0, 1);
        var after = Theme.Label(undo, 10);
        after.ForeColor = Soft;
        after.TextAlign = ContentAlignment.TopLeft;
        root.Controls.Add(after, 0, 2);
        if (ways.AskScope)
        {
            var row = Theme.Layout([120, -1], -1);
            row.Controls.Add(Theme.Label("Applies to"));
            // Without a known program file only the address can be named.
            row.Controls.Add(scope = Combo("Applies to", ways.OnlyProgram == null ? ["Every program"] : ["Only " + ways.OnlyProgram, "Every program"]));
            root.Controls.Add(row, 0, 3);
        }
        if (ways.Timed)
        {
            var row = Theme.Layout([120, -1], 38, 24);
            row.Controls.Add(Theme.Label("Lasts"), 0, 0);
            row.Controls.Add(time = Combo("Duration", [.. Times.Select(t => t.Text)]), 1, 0);
            var ends = Theme.Label("A timed rule ends on time even if the monitor is closed.", 9);
            ends.ForeColor = Soft;
            row.Controls.Add(ends, 0, 1);
            row.SetColumnSpan(ends, 2);
            root.Controls.Add(row, 0, 4);
        }
        if (ways.Option != null) root.Controls.Add(option = new CheckBox { Text = ways.Option, Checked = ways.OptionOn, Dock = DockStyle.Fill, ForeColor = Ink }, 0, 5);
        var understood = new CheckBox { Text = "I understand these effects", Dock = DockStyle.Fill, ForeColor = Ink };
        root.Controls.Add(understood, 0, 6);
        var cancel = new RoundButton("Cancel") { Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
        var go = new RoundButton(action, look: ButtonLook.Danger) { Dock = DockStyle.Fill, DialogResult = DialogResult.OK, Enabled = false };
        var buttons = Theme.Layout([-1, 110, 170], -1);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(go, 2, 0);
        root.Controls.Add(buttons, 0, 7);
        Controls.Add(root);
        void Ready() => go.Enabled = understood.Checked && time?.SelectedIndex != 0;
        understood.CheckedChanged += (_, _) => Ready();
        if (time != null) time.SelectedIndexChanged += (_, _) => Ready();
        CancelButton = cancel;
        ActiveControl = cancel;
        Shown += (_, _) => DarkTitle(this);
    }

    public static bool Ask(Form owner, string title, string risk, string undo, string action) => Decide(owner, title, risk, undo, action, new()) != null;

    /// <returns>What the user chose, or null after Cancel.</returns>
    public static Decision? Decide(Form? owner, string title, string risk, string undo, string action, Ways ways)
    {
        using var dialog = new ConfirmDialog(title, risk, undo, action, ways);
        if (owner == null)
        {
            dialog.StartPosition = FormStartPosition.CenterScreen;
            dialog.ShowInTaskbar = true;
        }
        else if (!owner.ShowInTaskbar)
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = owner.Location;
        }
        if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
        return new(dialog.time == null ? null : Times[dialog.time.SelectedIndex].Lasts, dialog.scope?.Text == "Every program", dialog.option?.Checked == true);
    }
}
