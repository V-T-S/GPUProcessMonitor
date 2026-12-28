using System.Diagnostics;
using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

public sealed class BehaviorTests
{
    [Fact]
    public void MemoryMetadataChecksIdentityAndNeverReadsContents()
    {
        using var child = Process.GetCurrentProcess();
        var key = new ProcessKey(child.Id, child.StartTime.ToFileTimeUtc());
        var wrong = MemoryRegions.Read(key with { CreatedFileTime = key.CreatedFileTime - 1 });
        Assert.Empty(wrong.Regions);
        var map = MemoryRegions.Read(key);
        Assert.NotEmpty(map.Regions);
        Assert.All(map.Regions, r => Assert.True(r.Size > 0));
        Assert.True(map.Regions.Zip(map.Regions.Skip(1), (a,b) => a.Base < b.Base).All(x => x));
    }
    [Fact]
    public void PolicyAlertAndLocalHistoryUseVerifiedLifetime()
    {
        string path = Path.Combine(Path.GetTempPath(), "gpu-behavior-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var key = new ProcessKey(4321, DateTime.UtcNow.AddMinutes(-1).ToFileTimeUtc());
            var info = new ProcessInfo(key, "fixture.exe", null);
            var peer = new Peer("TCP", "192.0.2.5", 443, null, 0, 0, 0, 0);
            var snapshot = new Snapshot(DateTimeOffset.UtcNow, [], []) { Network = [
                new GpuProcess(info, null, null, []) { Peers = [peer] }
            ] };
            using (var monitor = new BehaviorMonitor(new BehaviorOptions(RestrictedIps: "192.0.2.5"), directory: path))
            {
                monitor.ObserveSnapshot(snapshot);
                monitor.ObserveSnapshot(snapshot);
                var alert = Assert.Single(monitor.SnapshotEvents());
                Assert.Equal("High", alert.Severity);
                Assert.Equal(key, alert.Key);
                Assert.Equal(1, monitor.AlertCount);
                monitor.Configure(new BehaviorOptions(Categories: OperationCategory.None));
                monitor.ObserveSnapshot(snapshot);
                Assert.Single(monitor.SnapshotEvents());
            }
            using var reopened = new BehaviorMonitor(new BehaviorOptions(Persist: false), directory: path);
            Assert.Single(reopened.ReadHistory());
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
