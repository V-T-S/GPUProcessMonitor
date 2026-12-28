using System.Globalization;
using System.Text;
using System.Text.Json;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public static class Export
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string Json(Snapshot data) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        units = new { downloadBps = "bytes/s", uploadBps = "bytes/s", utilization = "percent", percent = "percent", dedicated = "bytes", shared = "bytes",
            dedicatedCapacity = "bytes", sharedCapacity = "bytes", timestamp = "ISO 8601", createdFileTime = "Windows FILETIME UTC" },
        data.Timestamp, data.Diagnostics, data.Adapters, data.NetworkStatus, data.Network
    }, Format);

    private static string Field(object? value)
    {
        string s = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (value is string && s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    public static string Csv(Snapshot data)
    {
        var text = new StringBuilder("timestamp_utc,adapter_id,adapter_name,adapter_gpu_percent,adapter_dedicated_bytes,adapter_shared_bytes,pid,created_filetime,name,path,gpu_percent,dedicated_bytes,shared_bytes,engine_index,engine_type,engine_percent,tcp_established,download_bytes_s,upload_bytes_s\r\n");
        foreach (var a in data.Adapters)
        {
            foreach (var p in a.Processes.DefaultIfEmpty())
            {
                void Row(Load? engine)
                {
                    object?[] fields = [data.Timestamp.UtcDateTime.ToString("O"), a.Device.Id.ToString(), a.Device.Name,
                        a.Utilization, a.Dedicated, a.Shared, p?.Info.Key.Pid, p?.Info.Key.CreatedFileTime,
                        p?.Info.Name, p?.Info.Path, p?.Utilization, p?.Dedicated, p?.Shared, engine?.Engine.Index,
                        engine?.Engine.Type, engine?.Percent, p?.TcpConnections, p?.DownloadBps, p?.UploadBps];
                    text.AppendJoin(',', fields.Select(Field)).Append("\r\n");
                }
                if (p == null || p.Engines.IsEmpty) Row(null);
                else foreach (var engine in p.Engines) Row(engine);
            }
        }
        var gpuIds = data.Adapters.SelectMany(a => a.Processes).Select(p => p.Info.Key).ToHashSet();
        foreach (var p in data.Network.Where(p => !gpuIds.Contains(p.Info.Key)))
        {
            object?[] fields = [data.Timestamp.UtcDateTime.ToString("O"), null,null,null,null,null,
                p.Info.Key.Pid,p.Info.Key.CreatedFileTime,p.Info.Name,p.Info.Path,null,null,null,null,null,null,
                p.TcpConnections,p.DownloadBps,p.UploadBps];
            text.AppendJoin(',', fields.Select(Field)).Append("\r\n");
        }
        return text.ToString();
    }

    public static Task SaveAsync(string path, Snapshot data, bool json) => Task.Run(async () =>
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json ? Json(data) : Csv(data), new UTF8Encoding(!json));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    });
}

