using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;
using System.Text.Json;

namespace GPUProcessMonitor.IntegrationTests;

public class HistoryLogTests
{
    [Fact]
    public async Task RotatesRedactedLogsAndKeepsIdentity()
    {
        var directory = Directory.CreateTempSubdirectory("TrafficTests");
        History history = new();
        var time = DateTimeOffset.Now;
        await using (var log = new TrafficLog(directory.FullName, 1))
        {
            for (int i = 0; i < 6; i++)
            {
                var client = new GpuProcess(new(new(50, i + 1), "app.exe", "private"), null, null, [])
                    { DownloadBps = 1024, UploadBps = 10 };
                var frame = new Snapshot(time.AddSeconds(i), [], []) { Network = [client] };
                history.Add(frame);
                log.Record(frame);
            }
        }
        var points = history.Read(default, new(50,6), time);
        Assert.Null(points[4].Down);
        Assert.Equal(1024, points[5].Down);
        Assert.Equal(10, points[5].Up);
        Assert.Equal(4, Directory.GetFiles(directory.FullName).Length);
        string text = File.ReadAllText(Path.Combine(directory.FullName, "network.jsonl"));
        Assert.DoesNotContain("private", text);
        using var data = JsonDocument.Parse(text);
        foreach (var file in directory.GetFiles()) file.Delete();
        directory.Delete();
        Assert.Equal(1024, data.RootElement.GetProperty("network")[0].GetProperty("downloadBps").GetInt32());
    }
}

