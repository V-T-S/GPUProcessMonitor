using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed class SettingsFile(string path)
{
    public static SettingsFile Local() => new(Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root, "settings.json"));

    public Preferences Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var settings = doc.Deserialize<Preferences>()?.Normalize() ?? new();
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("DashboardVersion",out _)
                ? settings : settings with { StartFull = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(Preferences settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings.Normalize(), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

