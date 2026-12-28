namespace GPUProcessMonitor.App;

internal sealed partial class TrafficMap
{
    internal async Task OpenOrbit(bool check)
    {
        if(screen==null) expand.PerformClick();
        if(!rotating) rotation.PerformClick();
        if(!check) return;
        string path=Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root,"orbit-check.txt");
        var log=new List<string>();
        try
        {
            for(int i=0;i<60 && !IsDisposed && screen!=null && rotating;i++)
            {
                await Task.Delay(250);
                if(data?.NetworkSeconds!=null && rows.Any(r=>r.Place!=null && r.Ip.Down+r.Ip.Up>0)) break;
            }
            if(IsDisposed || screen==null || !rotating) return;
            var target=rows.FirstOrDefault(r=>r.Place!=null && r.Ip.Down+r.Ip.Up>0)?.Place
                ?? rows.FirstOrDefault(r=>r.Place!=null)?.Place;
            if(target==null) { log.Add("No mapped connections"); return; }
            canvas.Restore(canvas.ReadView(1) with { X=target.Position.X-6,Y=0 });
            await Task.Delay(700);
            if(IsDisposed || screen==null || !rotating) return;
            canvas.ClickMarker(target);
            bool picked=country==target && !rotating && grid.Visible && grid.RowCount>0
                && rows.All(r=>r.Place==target) && grid.Columns[7].Visible && grid.Columns[8].Visible;
            log.Add($"Country={target.Name} picked={picked} rows={grid.RowCount} stopped={!rotating}");
            var initial=data?.Timestamp;
            await Task.Delay(2600);
            if(IsDisposed || screen==null || country!=target) return;
            log.Add($"Fresh sample={data?.Timestamp!=initial} stopped={!rotating} rows={grid.RowCount} processes={totals.Count}");
            if(grid.RowCount>0)
                log.Add($"Process={grid[0,0].Value} IP={grid[3,0].Value} DNS={grid[4,0].Value} down={grid[5,0].Value} up={grid[6,0].Value}");
            rotation.PerformClick();
            int paints=0,blank=0,changes=0;
            float start=canvas.ReadView(1).X;
            using var image=new Bitmap(canvas.Width,canvas.Height);
            long previous=0;
            for(int i=0;i<28;i++)
            {
                await Task.Delay(100);
                if(IsDisposed || screen==null || !rotating || canvas.Size!=image.Size) break;
                canvas.DrawToBitmap(image,canvas.ClientRectangle);
                long hash=17;
                int contrast=0;
                var background=image.GetPixel(3,3);
                for(int y=10;y<image.Height-40;y+=31)
                for(int x=10;x<image.Width;x+=31)
                {
                    int pixel=image.GetPixel(x,y).ToArgb();
                    if(pixel!=background.ToArgb()) contrast++;
                    hash=unchecked(hash*31+pixel);
                }
                if(contrast<10) blank++;
                if(paints>0 && hash!=previous) changes++;
                previous=hash;
                paints++;
            }
            log.Add($"Full screen={screen!=null} rotating={rotating} longitude change={canvas.ReadView(1).X-start:F1} frames={paints} blank={blank} changes={changes}");
        }
        catch(Exception ex) { log.Add(ex.Message); }
        finally
        {
            try { File.WriteAllLines(path,log); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed partial class MapCanvas
    {
        internal void ClickMarker(Country target)
        {
            var point=Point.Round(GlobePoint(target.Position));
            var click=new MouseEventArgs(MouseButtons.Left,1,point.X,point.Y,0);
            OnMouseDown(click);
            OnMouseUp(click);
        }
    }
}

