using System.Text.Json;
using System.Threading.Channels;
using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Infrastructure;

public sealed class TrafficLog : IAsyncDisposable
{
    public static string Folder => Path.Combine(GPUProcessMonitor.Core.MonitorStorage.Root, "NetworkLogs");
    private readonly Channel<Snapshot> queue = Channel.CreateBounded<Snapshot>(8);
    private readonly Task writer;
    public volatile string? Error;
    public TrafficLog(string directory, int maxBytes = 16 * 1024 * 1024)
    {
        writer = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, "network.jsonl");
                await foreach (var sample in queue.Reader.ReadAllAsync())
                {
                    var json = JsonSerializer.Serialize(new
                    {
                        sample.Timestamp, sample.NetworkStatus,
                        network = sample.Network.Select(p => new {
                            p.Info.Key.Pid, p.Info.Key.CreatedFileTime, p.Info.Name,
                            p.TcpConnections, p.DownloadBps, p.UploadBps, p.Peers
                        })
                    }, JsonSerializerOptions.Web);
                    if (File.Exists(file) && new FileInfo(file).Length >= maxBytes)
                    {
                        for (int i = 2; i >= 0; --i)
                        {
                            var old = i == 0 ? file : file + "." + i;
                            if (File.Exists(old)) File.Move(old, file + "." + (i + 1), true);
                        }
                    }
                    await File.AppendAllTextAsync(file, json + Environment.NewLine);
                }
            }
            catch (Exception ex) { Error = ex.Message; queue.Writer.TryComplete(); }
        });
    }
    public void Record(Snapshot sample)
    {
        if (!queue.Writer.TryWrite(sample)) Error ??= "Network log queue full";
    }
    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        await writer;
    }
}


