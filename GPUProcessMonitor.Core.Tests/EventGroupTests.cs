using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Core.Tests;

public class EventGroupTests
{
    private static OperationEvent Event(int second, string operation, int pid = 1, long created = 2, string evidence = "", string? reason = null) =>
        new(Guid.NewGuid(), DateTimeOffset.UnixEpoch.AddSeconds(second), pid, created, "a.exe", OperationCategory.File, "Test", operation, evidence,
            Severity: reason == null ? "Info" : "Review", Reason: reason);

    [Fact]
    public void GroupsRepeatsOfOneProcessLifetimeNewestFirst()
    {
        OperationEvent[] events = [Event(9, "Read"), Event(8, "Write"), Event(7, "Read"), Event(6, "Read", created: 3), Event(5, "Read", reason: "x"), Event(4, "Read")];
        var groups = EventGroup.Of(events);
        Assert.Equal([3, 1, 1, 1], groups.Select(g => g.Events.Length));
        Assert.Same(events[0], groups[0].Latest);
        Assert.Equal(events.Length, groups.Sum(g => g.Events.Length));
    }

    [Theory]
    [InlineData("Protocol=TCP; Remote=192.0.2.1; Port=443", "192.0.2.1")]
    [InlineData("ProcessID=4; FileName=C:\\a=b.txt", "C:\\a=b.txt")]
    [InlineData("CPU=3%", null)]
    [InlineData("", null)]
    public void TargetComesFromTheEvidence(string evidence, string? expected) => Assert.Equal(expected, EventGroup.Target(Event(1, "Read", evidence: evidence)));
}
