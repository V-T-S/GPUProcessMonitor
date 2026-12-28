using System.Drawing.Imaging;
using GPUProcessMonitor.Core;
using SkiaSharp;

namespace GPUProcessMonitor.App;

internal sealed class HistoryPlot : Control
{
    private sealed record Request(PointInTime[] Points, int Seconds, bool Memory, bool Network, Size Size, float Scale);
    private Request? queued;
    private ScottPlot.Plot? renderer;
    private Bitmap? image;
    private bool drawing;
    public bool Rendered => image != null && message == null;
    private string? message;

    public HistoryPlot()
    {
        BackColor = Theme.Panel;
        Dock = DockStyle.Fill;
        Margin = new(0);
        DoubleBuffered = true;
    }

    public async void RefreshSeries(PointInTime[] points, int seconds, bool memory, bool network)
    {
        if (IsDisposed || Width < 80 || Height < 50) return;
        queued = new(points, seconds, memory, network, ClientSize, DeviceDpi / 96f);
        if (drawing) return;
        drawing = true;
        try
        {
            while (queued is { } request && !IsDisposed)
            {
                queued = null;
                Bitmap? next = null;
                try
                {
                    next = await Task.Run(() => Render(request));
                    message = null;
                }
                catch (Exception ex) { message = $"Chart unavailable · {ex.Message}"; }
                if (IsDisposed) { next?.Dispose(); return; }
                image?.Dispose();
                image = next;
                Invalidate();
            }
        }
        finally
        {
            drawing = false;
            if (IsDisposed) renderer?.Dispose();
        }
    }

    private Bitmap Render(Request r)
    {
        // Only one render task owns this plot, even while the UI coalesces changes.
        var plot = renderer ??= new ScottPlot.Plot();
        plot.Clear();
        plot.FigureBackground.Color = plot.DataBackground.Color = ScottPlot.Color.FromColor(Theme.Panel);
        plot.Axes.Color(ScottPlot.Color.FromColor(Theme.Soft));
        plot.Grid.MajorLineColor = ScottPlot.Color.FromColor(Theme.Line);
        plot.Grid.MinorLineColor = ScottPlot.Colors.Transparent;
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            LabelFormatter = x => DateTime.FromOADate(x).ToString(r.Seconds > 900 ? "HH:mm" : "HH:mm:ss"),
            TargetTickCount = 6
        };
        plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic
        {
            LabelFormatter = x => (r.Memory || r.Network) ? $"{x:0.##}" : $"{x:0.#}%", TargetTickCount = 4
        };
        double max = (r.Memory || r.Network) ? 1 : 5;
        var end = r.Points.LastOrDefault().Timestamp;
        if (r.Points.Length == 0) end = DateTimeOffset.Now;
        // Use UTC instants on the axis, shifted by the current offset to keep ticks monotonic across DST.
        double right = end.LocalDateTime.ToOADate();
        void Series(Func<PointInTime, double?> select, Color color)
        {
            List<double> x = [], y = [];

            void Flush()
            {
                if (x.Count == 0) return;
                var line = plot.Add.Scatter(x.ToArray(), y.ToArray());
                line.Color = ScottPlot.Color.FromColor(color);
                line.LineWidth = 2 * r.Scale;
                line.MarkerSize = x.Count == 1 ? 5 * r.Scale : 0;
                x.Clear();
                y.Clear();
            }
            foreach (var point in r.Points)
            {
                if (point.BreakBefore) Flush();

                double? value = select(point);
                if (value == null) { Flush(); continue; }
                max = Math.Max(max, value.Value * 1.1);
                x.Add(right - (end - point.Timestamp).TotalDays);
                y.Add(value.Value);
            }
            Flush();
        }
        if (r.Network)
        {
            Series(s => s.Down / 1024, Theme.Blue);
            Series(s => s.Up / 1024, Theme.Purple);
        }
        else if (r.Memory)
        {
            Series(s => s.Dedicated / 1048576d, Theme.Blue);
            Series(s => s.Shared / 1048576d, Theme.Purple);
        }
        else
        {
            Series(s => s.Utilization, Theme.Mint);
            Series(s => s.Process, Theme.Blue);
        }
        plot.Axes.SetLimits(right - r.Seconds / 86400d, right, -max * .025, max);
        plot.ScaleFactor = r.Scale;
        var bitmap = new Bitmap(r.Size.Width, r.Size.Height, PixelFormat.Format32bppPArgb);
        try
        {
            var memory = bitmap.LockBits(new Rectangle(Point.Empty, r.Size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try
            {
                using var surface = SKSurface.Create(new SKImageInfo(r.Size.Width, r.Size.Height,
                    SKColorType.Bgra8888, SKAlphaType.Premul), memory.Scan0, memory.Stride);
                plot.Render(surface);
                surface.Canvas.Flush();
            }
            finally { bitmap.UnlockBits(memory); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (image != null) e.Graphics.DrawImage(image, ClientRectangle);
        else TextRenderer.DrawText(e.Graphics, message ?? "Waiting for samples…", Font, ClientRectangle, Theme.Soft);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            image?.Dispose();
            if (!drawing) renderer?.Dispose();
        }
        base.Dispose(disposing);
    }
}

