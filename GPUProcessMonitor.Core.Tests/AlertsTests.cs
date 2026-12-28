namespace GPUProcessMonitor.Core.Tests;

public class AlertsTests
{
    static Snapshot Sample(double load, long? dedicated = 90, long? capacity = 100) =>
        new(DateTimeOffset.UtcNow, [new(new(new(1, 0), "card", capacity, null),
            dedicated, null, [new(new(0, "engine"), load)], [])], []);

    [Fact]
    public void AlertsHaveHysteresisAndRespectMissingData()
    {
        var alerts = new Alerts();
        var config = new Preferences(GpuThreshold: 80, MemoryThreshold: 90);
        Assert.Empty(alerts.Check(Sample(99), new()));
        Assert.Empty(alerts.Check(Sample(0, 100, null), config));
        Assert.Equal(2, alerts.Check(Sample(80), config).Count());
        Assert.Empty(alerts.Check(Sample(79, null), config));
        Assert.Empty(alerts.Check(Sample(81), config));
        Assert.Empty(alerts.Check(Sample(60), config));
        Assert.Single(alerts.Check(Sample(90), config));
    }
}
