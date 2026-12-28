namespace GPUProcessMonitor.Core;

public static class MonitorStorage
{
    public static bool Pocket => File.Exists(Path.Combine(AppContext.BaseDirectory,"pocket.mode"));
    public static string Root => Pocket ? Path.Combine(AppContext.BaseDirectory,"Data") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GPUProcessMonitor");
}
