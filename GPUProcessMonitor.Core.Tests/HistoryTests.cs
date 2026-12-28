namespace GPUProcessMonitor.Core.Tests;

public class HistoryTests
{
    [Fact]
    public void TimeAndIdentityArePreservedAndOldFramesAreEvicted()
    {
        var start = DateTimeOffset.UtcNow;
        var id = new AdapterId(1, 1);
        History history = new();
        for (int i = 0; i <= 4000; ++i)
        {
            var key = new ProcessKey(77, i == 4000 ? 100 : 99);
            var process = new GpuProcess(new(key, "test", null), 4, null, [new(new(0, "3D"), 72)]);
            history.Add(new(start.AddSeconds(i), [new(new(id, "demo", null, null), 8, null, [], [process])], []));
        }
        Assert.Equal(3601, history.Count);
        var last = history.Read(id, new(77, 100), start.AddSeconds(3999));
        Assert.Equal(2, last.Length);
        Assert.Null(last[0].Process);
        Assert.Equal(72, last[1].Process);
        Assert.Equal(start.AddSeconds(4000), last[1].Timestamp);
        Assert.Null(history.Read(id, new(77, null), last[1].Timestamp).Single().Process);
        history.Add(Snapshot.Failure("clock moved back") with { Timestamp = start.AddSeconds(-1) });
        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void GapsStayWithTheirOriginalSamplingInterval()
    {
        History h = new();
        var start = DateTimeOffset.Now;
        h.Add(new(start, [], []), 10000);
        h.Add(new(start.AddSeconds(10), [], []), 10000);
        h.Add(new(start.AddSeconds(20), [], []), 1000);
        Assert.Equal([false, false, true], h.Read(default, null, start).Select(s => s.BreakBefore));
    }
}
