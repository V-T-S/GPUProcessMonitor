using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

public class MapHistoryTests
{
    internal static Snapshot Frame(DateTimeOffset at, long bytes, long lifetime = 33) =>
        new Snapshot(at,[],[])
        {
            NetworkSeconds = 1,
            Network = [new GpuProcess(new(new(44,lifetime),"sample.exe","private-path"),null,null,[])
            {
                Peers = [
                    new("TCP","8.8.8.8",443,"dns.google",bytes,7,999,999),
                    new("UDP","8.8.8.8",53,"dns.google",10,3,999,999),
                    new("TCP","8.8.4.4",443,"shared.test, other.test",50,12,999,999),
                    new("UDP","127.0.0.1",80,null,1,0,999,999),
                    new("TCP","192.0.2.10",443,null,null,null,null,null)]
            }]
        };

    [Fact]
    public void WindowsPersistAndRespectGapsIdentityAndByteDeltas()
    {
        var dir = Directory.CreateTempSubdirectory("MapTests");
        try
        {
            var end = DateTimeOffset.UtcNow;
            using (var archive = new MapArchive(dir.FullName))
            {
                archive.Record(Frame(end.AddDays(-8),20000));
                archive.Record(Frame(end.AddDays(-6),4000));
                archive.Record(Frame(end.AddHours(-2),2000));
                archive.Record(Frame(end.AddMinutes(-10),500));
                archive.Record(Frame(end.AddMinutes(-5),1000,44));
                archive.Record(Frame(end.AddMinutes(-5),1000,44));
                archive.Record(Frame(end.AddMinutes(-3),6000) with { NetworkSeconds = null });
                archive.Enabled = false;
                archive.Record(Frame(end.AddMinutes(-1),6000));
                Assert.Equal(1622,archive.Read(end,1).Total.Bytes.Values.Sum(v => v.Down));
            }
            using var restored = new MapArchive(dir.FullName);
            foreach (var (hours,down,samples) in new[] { (1,1622,2),(24,3683,3),(168,7744,4) })
            {
                var period = restored.Read(end,hours);
                Assert.Equal(down,period.Total.Bytes.Values.Sum(v => v.Down));
                Assert.Equal(samples*22,period.Total.Bytes.Values.Sum(v => v.Up));
                Assert.Equal(samples,period.Total.Missing);
                Assert.Equal(samples,period.Total.ObservedSeconds);
                Assert.Equal(2,period.Total.Bytes.Keys.Select(k => k.Process).Distinct().Count());
                Assert.Equal(down,period.Frames.Sum(f => f.Bytes.Values.Sum(v => v.Down)));
                Assert.Contains(period.Frames,f => f.First == null);
                Assert.Equal(0,period.DamagedBlocks);
            }
            var recent = dir.GetFiles("*.maplog").OrderBy(f => f.Name).Last();
            using (var file = new FileStream(recent.FullName,FileMode.Append)) file.WriteByte(1);
            var partial = restored.Read(end,1);
            Assert.Equal(1,partial.DamagedBlocks);
            Assert.Equal(1622,partial.Total.Bytes.Values.Sum(v => v.Down));
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }
}
