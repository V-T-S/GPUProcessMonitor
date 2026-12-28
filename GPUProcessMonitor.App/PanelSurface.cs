namespace GPUProcessMonitor.App;

// Positions are independent of resource IDs. A drag moves a resource between slots.
internal sealed class PanelSurface : System.Windows.Forms.Panel
{
    private readonly Control[] tiles = new Control[8];
    private readonly Label[] titles = new Label[8];
    private readonly bool graphs;
    private int[] order = [];
    private double[] weights = Enumerable.Repeat(1d, 8).ToArray();
    private double fraction = .5;
    private int resize = -1;
    private int hover = -1;
    private int Gap => LogicalToDeviceUnits(9);
    private int Rows => order.Length > 4 ? 2 : 1;
    private int First => (order.Length + Rows - 1) / Rows;
    public int[] Order => [.. order];
    public double[] Weights => [.. weights];
    public double Fraction => fraction;
    public event Action? Rearranged;

    public PanelSurface(bool graphs)
    {
        this.graphs = graphs;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Background;
    }

    public void Register(int id, Control tile, Label title)
    {
        tiles[id] = tile;
        titles[id] = title;
        tile.Dock = DockStyle.None;
        tile.Visible = false;
        Controls.Add(tile);
        title.Cursor = Cursors.SizeAll;
        title.Text = "  ⠿  " + title.Text.Trim();
        title.AccessibleDescription = "Drag to move within this group";
        title.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) title.Capture = true;
        };
        title.MouseMove += (_, e) =>
        {
            if (!title.Capture || e.Button != MouseButtons.Left) return;
            var point = PointToClient(title.PointToScreen(e.Location));
            Hover(Array.FindIndex(order, n => tiles[n].Bounds.Contains(point)));
        };
        title.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var point = PointToClient(title.PointToScreen(e.Location));
            int target = Array.FindIndex(order, n => tiles[n].Bounds.Contains(point));
            Hover(-1);
            if (target < 0 || order[target] == id) return;
            var list = order.ToList();
            list.Remove(id);
            list.Insert(target, id);
            order = list.ToArray();
            Arrange();
            Rearranged?.Invoke();
        };
        title.MouseCaptureChanged += (_, _) => { if (!title.Capture) Hover(-1); };
    }

    private void Hover(int index)
    {
        if (hover == index) return;
        if (hover >= 0 && hover < order.Length) titles[order[hover]].BackColor = Color.Transparent;
        hover = index;
        if (index >= 0) titles[order[index]].BackColor = Theme.Selected;
    }

    public void Configure(int[] ids, double[]? widths = null, double ratio = .5)
    {
        Hover(-1);
        order = [.. ids];
        weights = widths is { Length: 8 } && widths.All(x => x is > 0 and <= 8) ?
            [.. widths] : Enumerable.Repeat(1d, 8).ToArray();
        fraction = ratio is >= .05 and <= .95 ? ratio : .5;
        for (int i = 0; i < tiles.Length; i++) tiles[i].Visible = order.Contains(i);
        Arrange();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    private int MinHeight => Math.Min(Math.Max(0, (Height - Gap) / 2), LogicalToDeviceUnits(graphs ? 113 : 98));
    private int MinWidth(int count) => Math.Min(LogicalToDeviceUnits(225), Math.Max(0, (Width - Gap * (count - 1)) / count));
    private void Arrange()
    {
        if (order is not { Length: > 0 } || Width <= 0 || Height <= 0) return;
        int available = Math.Max(0, Height - Gap);
        int h = Rows == 1 ? Height : Math.Clamp((int)(available * fraction), MinHeight, available - MinHeight);
        for (int r = 0; r < Rows; r++)
        {
            int start = r * First, count = Math.Min(First, order.Length - start);
            int minimum = MinWidth(count);
            int spare = Math.Max(0, Width - Gap * (count - 1) - minimum * count);
            double total = weights.Skip(start).Take(count).Sum();
            int left = 0;
            for (int j = 0; j < count; j++)
            {
                int index = start + j;
                int width = j == count - 1 ? Width - left : minimum + (int)(spare * weights[index] / total);
                tiles[order[index]].SetBounds(left, r == 0 ? 0 : h + Gap, Math.Max(0, width), r == 0 ? h : available - h);
                left += width + Gap;
            }
        }
        Invalidate();
    }

    private IEnumerable<(int Index, Rectangle Rect)> Dividers()
    {
        if (Rows == 2) yield return (8, new(0, tiles[order[0]].Bottom, Width, Gap));
        for (int i = 0; i + 1 < order.Length; i++)
        {
            if (i + 1 == First) continue;
            var tile = tiles[order[i]];
            yield return (i, new(tile.Right, tile.Top, Gap, tile.Height));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Soft, 2);
        foreach (var (index, rect) in Dividers())
        {
            int x = rect.Left + rect.Width / 2, y = rect.Top + rect.Height / 2;
            if (index == 8) e.Graphics.DrawLine(pen, x-18, y, x+18, y);
            else e.Graphics.DrawLine(pen, x, y-12, x, y+12);
        }
    }

    private int Hit(Point point) => Dividers().Where(d => d.Rect.Contains(point)).Select(d => d.Index).DefaultIfEmpty(-1).First();
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && (resize = Hit(e.Location)) >= 0) Capture = true;
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) resize = -1;
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        resize = -1;
        base.OnMouseUp(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (resize < 0)
        {
            Cursor = Hit(e.Location) switch { 8 => Cursors.HSplit, -1 => Cursors.Default, _ => Cursors.VSplit };
            return;
        }
        if (resize == 8)
            fraction = Math.Clamp((e.Y - Gap / 2d) / Math.Max(1, Height - Gap), .05, .95);
        else
        {
            int min = MinWidth(resize < First ? First : order.Length - First);
            var a = tiles[order[resize]];
            var b = tiles[order[resize+1]];
            double available = a.Width + b.Width - 2 * min;
            if (available < 1) return;
            double ratio = Math.Clamp((e.X - a.Left - Gap / 2d - min) / available, .01, .99);
            double sum = weights[resize] + weights[resize+1];
            weights[resize] = sum * ratio;
            weights[resize+1] = sum * (1-ratio);
        }
        Arrange();
    }
}
