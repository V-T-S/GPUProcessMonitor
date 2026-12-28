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
    private ConfirmDialog(string title, string risk, string undo, string action)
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
        ClientSize = new(540, 290);
        Padding = new(20, 16, 20, 14);
        var root = Theme.Layout([-1], 48, 92, 42, 38, 42);
        root.Controls.Add(Theme.Label(title, 13, true));
        var harm = Theme.Label("What can go wrong: " + risk, 10);
        harm.TextAlign = ContentAlignment.TopLeft;
        root.Controls.Add(harm);
        var after = Theme.Label(undo, 10);
        after.ForeColor = Soft;
        after.TextAlign = ContentAlignment.TopLeft;
        root.Controls.Add(after);
        var understood = new CheckBox { Text = "I understand these effects", Dock = DockStyle.Fill, ForeColor = Ink };
        root.Controls.Add(understood);
        var cancel = new RoundButton("Cancel") { Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
        var go = new RoundButton(action, look: ButtonLook.Danger) { Dock = DockStyle.Fill, DialogResult = DialogResult.OK, Enabled = false };
        var buttons = Theme.Layout([-1, 110, 170], -1);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(go, 2, 0);
        root.Controls.Add(buttons);
        Controls.Add(root);
        understood.CheckedChanged += (_, _) => go.Enabled = understood.Checked;
        CancelButton = cancel;
        ActiveControl = cancel;
        Shown += (_, _) => DarkTitle(this);
    }

    public static bool Ask(Form owner, string title, string risk, string undo, string action)
    {
        using var dialog = new ConfirmDialog(title, risk, undo, action);
        if (!owner.ShowInTaskbar)
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = owner.Location;
        }
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}
