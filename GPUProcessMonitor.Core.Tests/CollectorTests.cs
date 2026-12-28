using GPUProcessMonitor.Core;

namespace GPUProcessMonitor.Core.Tests;

public class CollectorTests
{
    [Theory]
    [InlineData("pid_74_luid_0xFFFFFFFF_0x0a_phys_2_eng_3_engtype_Compute_0#1", 74, "Compute_0")]
    [InlineData("PID_74_LUID_0xFFFFFFFF_0x0a_PHYS_2", 74, null)]
    [InlineData("luid_0xFFFFFFFF_0x0a_phys_2", null, null)]
    public void CounterForms(string name, int? pid, string? type)
    {
        var data = Instance.Parse(name)!.Value;
        Assert.Equal(new AdapterId(0xFFFFFFFF0000000a, 2), data.Adapter);
        Assert.Equal(pid, data.Pid);
        Assert.Equal(type, data.Engine?.Type);
    }

    [Theory]
    [InlineData("_Total")]
    [InlineData("pid_4_luid_0x1_0x2_phys_")]
    [InlineData("pid_999999999999_luid_0x1_0x2_phys_0")]
    [InlineData("luid_0x1_0x2_phys_0_eng_4_engtype_3D")]
    public void RejectsMalformed(string name) => Assert.Null(Instance.Parse(name));

    private static readonly AdapterId A = new(123, 0), B = new(123, 1);
    private static Reading Load(int pid, int engine, double percent, AdapterId id) =>
        new(new(id, pid, new(engine, "3D")), Metric.Utilization, percent);
    private static Snapshot Build(params Reading[] items) =>
        Aggregation.Build(DateTimeOffset.UtcNow, [], items, pid => new(new(pid, 10), "client", null), []);

    [Fact]
    public void OnlyAddsContributionsOnSameHardwareEngine()
    {
        var snap = Build(Load(2, 0, 45, A), Load(2, 1, 80, A), Load(3, 0, 50, A), Load(2, 0, 72, B));
        Assert.Equal(2, snap.Adapters.Length);
        Assert.Equal(95, snap.Adapters[0].Utilization);
        Assert.Equal(80, snap.Adapters[0].Processes[0].Utilization);
        Assert.Equal(72, snap.Adapters[1].Utilization);
    }

    [Fact]
    public void MemoryIsIndependentAndZeroIsMeasured()
    {
        var adapter = Build(new(new(A, 4, null), Metric.Dedicated, 500),
            new(new(A, null, null), Metric.Dedicated, 300), Load(4, 0, 0, A)).Adapters.Single();
        Assert.Equal(300, adapter.Dedicated);
        Assert.Null(adapter.Shared);
        Assert.Equal(0, adapter.Utilization);
        Assert.Equal(500, adapter.Processes.Single().Dedicated);
    }

    [Fact]
    public void VanishedClientsAndReusedPidsDoNotInheritIdentity()
    {
        var load = Load(42, 0, 33, A);
        var old = Build(load).Adapters.Single().Processes.Single();
        var next = Aggregation.Build(DateTimeOffset.Now, [], [load, Load(3, 0, 1, A)],
            pid => pid == 3 ? null : new(new(pid, 99), "other", null), []);
        Assert.NotEqual(old.Info.Key, next.Adapters.Single().Processes.Single().Info.Key);
        Assert.False(new ProcessKey(42, null).Verified);
    }

    [Fact]
    public void MissingAndInvalidDataStayUnknown()
    {
        var snap = Aggregation.Build(DateTimeOffset.Now, [new(A, "gpu", null, null)],
            [Load(2, 1, double.NaN, A), Load(2, 1, -1, A)], _ => null, ["No counters"]);
        Assert.Single(snap.Diagnostics);
        Assert.Null(snap.Adapters.Single().Utilization);
        Assert.Empty(snap.Adapters.Single().Processes);
    }

    private sealed class Failing : ICollector
    {
        public int Calls;
        public bool Closed;
        public Snapshot Sample(CancellationToken token) => ++Calls == 1
            ? throw new IOException("driver") : new(DateTimeOffset.Now, [], []);
        public void Dispose() => Closed = true;
    }

    [Fact]
    public async Task RecoversAndCancels()
    {
        var fake = new Failing();
        var sampler = new Sampling(fake);
        using var cts = new CancellationTokenSource(5000);
        var task = sampler.RunAsync(cts.Token);
        while (sampler.Latest == null) await Task.Delay(20, cts.Token);
        Assert.Contains("driver", sampler.Latest.Diagnostics);
        while (sampler.Latest.Diagnostics.Length > 0) await Task.Delay(20, cts.Token);
        cts.Cancel();
        await task;
        Assert.True(fake.Closed);
    }
}
