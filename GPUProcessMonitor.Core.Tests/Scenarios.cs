namespace GPUProcessMonitor.Core.Tests;

public class Scenarios
{
    [Theory]
    [InlineData("3D", 1)]
    [InlineData("VideoDecode", 2)]
    [InlineData("VideoEncode", 1)]
    [InlineData("Compute_0", 4)]
    public void WorkloadFixturesSeparateDevicesAndPreserveEngineType(string type, int count)
    {
        var devices = Enumerable.Range(1, count).Select(i =>
            new Device(new((ulong)i, 0), $"Node {i}", i == 1 ? 0 : 4L << 30, 8L << 30)).ToArray();
        var metrics = devices.SelectMany((device, i) => new Reading[]
        {
            new(new(device.Id, 600, new(0, type)), Metric.Utilization, 35 + i),
            new(new(device.Id, 600, null), Metric.Shared, 2048),
            new(new(device.Id, null, null), Metric.Dedicated, 0)
        });
        var data = Aggregation.Build(DateTimeOffset.UtcNow, devices, metrics, id => new(new(id, 1), "app", null), []);
        Assert.Equal(count, data.Adapters.Length);
        for (int i = 0; i < count; i++)
        {
            var a = data.Adapters[i];
            Assert.Equal(35 + i, a.Utilization);
            Assert.Equal(type, a.Engines.Single().Engine.Type);
            Assert.Null(a.Processes.Single().Dedicated);
            Assert.Equal(2048, a.Processes.Single().Shared);
        }
    }

    [Fact]
    public void RapidChurnWithOverlappingPidsKeepsOldSnapshotsImmutable()
    {
        var device = new Device(new(1, 0), "integrated", 0, 8L << 30);
        Snapshot? original = null;
        for (int cycle = 1; cycle <= 200; cycle++)
        {
            var data = Aggregation.Build(DateTimeOffset.UtcNow, [device], Enumerable.Range(1, 128)
                .Select(pid => new Reading(new(device.Id, pid, null), Metric.Shared, cycle)),
                pid => pid % 2 == 0 ? new(new(pid, cycle), "test", null) : null, []);
            original ??= data;
            Assert.Equal(64, data.Adapters[0].Processes.Length);
            Assert.Equal(cycle, data.Adapters[0].Processes[0].Info.Key.CreatedFileTime);
        }
        Assert.Equal(1, original!.Adapters[0].Processes[0].Shared);
    }

    [Fact]
    public void CounterlessSnapshotsAndUnlinkedMemory()
    {
        var none = Aggregation.Build(DateTimeOffset.UtcNow, [], [], _ => null, ["PDH unavailable"]);
        Assert.Empty(none.Adapters);
        Assert.Single(none.Diagnostics);
        var data = Aggregation.Build(DateTimeOffset.UtcNow, [new(new(5, 0), "iGPU", 0, 8L << 30)],
            [new(new(new(5, 0), null, null), Metric.Shared, 9000)], _ => null, []);
        Assert.Null(data.Adapters.Single().Utilization);
        Assert.Equal(9000, data.Adapters[0].Shared);
    }
}
