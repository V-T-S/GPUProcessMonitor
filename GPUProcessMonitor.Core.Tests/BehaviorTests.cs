namespace GPUProcessMonitor.Core.Tests;

public sealed class BehaviorTests
{
    private static OperationEvent Event(OperationCategory category) =>
        new(Guid.NewGuid(), DateTimeOffset.UtcNow, 1234, 123, "sample.exe", category, "fixture", "Observed", "Metadata");
    [Fact]
    public void DefaultCategoriesAndIndividualRuntimeFlags()
    {
        var defaults = new BehaviorOptions();
        Assert.All(Enum.GetValues<OperationCategory>().Where(v => v != OperationCategory.None), v => Assert.True(defaults.Enabled(v)));
        Assert.True(defaults.Persist);
        Assert.True(defaults.AutomaticProtection);
        var config = defaults with { Categories = OperationCategory.Network | OperationCategory.Memory };
        Assert.True(config.Enabled(OperationCategory.Network));
        Assert.False(config.Enabled(OperationCategory.Privilege));
    }
    [Fact]
    public void RestrictedNetworkAndResourcePoliciesAreExact()
    {
        var settings = new BehaviorOptions(RestrictedIps: "2001:db8::1;192.0.2.5;invalid", RestrictedResources: @"C:\Fixture\Private");
        Assert.Equal("High", BehaviorRules.Assess(Event(OperationCategory.Network), null, null, "192.0.2.5", settings).Severity);
        Assert.Equal("High", BehaviorRules.Assess(Event(OperationCategory.Network), null, null, "2001:0db8:0:0:0:0:0:1", settings).Severity);
        Assert.False(BehaviorRules.Assess(Event(OperationCategory.Network), null, null, "192.0.2.50", settings).Alert);
        Assert.True(BehaviorRules.Assess(Event(OperationCategory.File), @"C:\Fixture\Private\a.txt", null, null, settings).Alert);
        Assert.False(BehaviorRules.Assess(Event(OperationCategory.File), @"C:\Fixture\PrivateOther\a.txt", null, null, settings).Alert);
    }
    [Fact]
    public void SensitiveAccessRequiresRelevantRightsAndIsNotProof()
    {
        var e = Event(OperationCategory.CrossProcess);
        Assert.False(BehaviorRules.Assess(e, @"C:\Windows\System32\lsass.exe", "0x1000", null, new()).Alert);
        var alert = BehaviorRules.Assess(e, @"C:\Windows\System32\lsass.exe", "0x10", null, new());
        Assert.Equal("High", alert.Severity);
        Assert.Contains("not proof", alert.Reason!);
    }
    [Fact]
    public void MetadataRedactionAndExports()
    {
        var e = Event(OperationCategory.File) with { Process = "=1+2", Evidence = BehaviorRules.Metadata("token=fixture-value folder=a") };
        Assert.DoesNotContain("fixture-value", e.Evidence);
        Assert.Contains("[redacted]", e.Evidence);
        var csv = BehaviorRules.Csv([e]);
        Assert.Contains("TimestampUtc", csv);
        Assert.Contains("\"'=1+2\"", csv);
        Assert.Contains(e.Id.ToString(), csv);
        var md = BehaviorRules.Markdown([e]);
        Assert.Contains($"[View evidence](#event-{e.Id:N})", md);
        Assert.Contains($"## Event {e.Id:N}", md);
        Assert.DoesNotContain("fixture-value", md);
        Assert.Equal("\"a\"\"b\"", BehaviorRules.CsvCell("a\"b"));
    }
}
