using System.Threading.Channels;

namespace GPUProcessMonitor.App;

// Serial extraction avoids launching one shell worker per visible row.
internal sealed class IconCache : IDisposable
{
    private readonly Dictionary<string, Bitmap?> images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<string> queue = Channel.CreateBounded<string>(128);
    private readonly Control owner;
    private bool closed;
    public event Action? Loaded;
    public IconCache(Control owner)
    {
        this.owner = owner;
        _ = Load();
    }

    public Bitmap? Get(string? path)
    {
        if (closed || path == null || path.StartsWith(@"\\") || !Path.IsPathFullyQualified(path)) return null;
        if (images.TryGetValue(path, out var existing)) return existing;
        if (queue.Writer.TryWrite(path)) images.Add(path, null);
        return null;
    }



    private async Task Load()
    {
        await foreach (var path in queue.Reader.ReadAllAsync())
        {
            if (closed) break;
            var bmp = await Task.Run(() =>
            {
                try
                {
                    if (new DriveInfo(path[..1]).DriveType != DriveType.Fixed) return null;
                    using var icon = Icon.ExtractAssociatedIcon(path);
                    return icon?.ToBitmap();
                }
                catch (Exception) { return null; }
            });
            if (closed) { bmp?.Dispose(); break; }
            images[path] = bmp;
            if (images.Count > 256)
            {
                var oldest = images.First();
                images.Remove(oldest.Key);
                oldest.Value?.Dispose();
            }
            if (bmp != null) { RefreshIcons(owner); Loaded?.Invoke(); }
        }
    }
    // Programs without an icon of their own, or whose file cannot be read, get the plain Windows one.
    public static void Paint(Graphics g, Bitmap? image, Rectangle bounds)
    {
        if (image == null) { g.DrawIcon(SystemIcons.Application, bounds); return; }
        var mode = g.InterpolationMode;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(image, bounds);
        g.InterpolationMode = mode;
    }
    private static void RefreshIcons(Control control)
    {
        if(!control.Visible) return;
        if(control is DataGridView grid)
        {
            if(grid.ColumnCount>0) grid.InvalidateColumn(0);
            return;
        }
        foreach(Control child in control.Controls) RefreshIcons(child);
    }
    public void Dispose()
    {
        closed = true;
        queue.Writer.TryComplete();
        foreach (var image in images.Values) image?.Dispose();
        images.Clear();
    }
}
