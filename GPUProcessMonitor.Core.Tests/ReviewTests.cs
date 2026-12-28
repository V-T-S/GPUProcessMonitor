namespace GPUProcessMonitor.Core.Tests;

public class ReviewTests
{
    [Fact]
    public void FlagsAreSeparateFromConfirmedThreats()
    {
        Assert.Null(GpuReview.Flag("editor.exe",@"C:\Apps\editor.exe","Valid"));
        Assert.StartsWith("Suspicious",GpuReview.Flag("xmrig.exe",null,"Unknown"));
        Assert.StartsWith("Suspicious",GpuReview.Flag("lsass.exe",@"C:\Apps\lsass.exe","Valid"));
        Assert.StartsWith("Suspicious",GpuReview.Flag("tool.exe",@"C:\Temp\tool.exe","NotSigned"));
        Assert.StartsWith("Suspicious",GpuReview.Flag("tool.exe",@"C:\Apps\tool.exe","HashMismatch"));
        Assert.StartsWith("Unidentified",GpuReview.Flag("tool.exe",@"C:\Apps\tool.exe","NotSigned"));
        Assert.StartsWith("Unidentified",GpuReview.Flag("System",null,"Unknown"));
    }

    [Fact]
    public void ReviewsProcessesWithoutGpuActivity()
    {
        var sample=new Snapshot(DateTimeOffset.UtcNow,[],[])
        {
            Ram=new(1000,500,[new(new(42,1),"xmrig.exe",100),new(new(43,2),"other.exe",100,@"C:\A\other.exe")])
        };
        var detector=new GpuReview();
        Assert.Equal(42,Assert.Single(detector.Check(sample)).Pid);
        Assert.Equal(2,detector.Check(sample,detected:new HashSet<string>{@"C:\A\other.exe"}).Length);
    }

    [Fact]
    public void DistinguishesNamesLoadAndReusedPids()
    {
        var detector = new GpuReview();
        var start = DateTimeOffset.UtcNow;
        Finding[] Sample(int second, string name, long created) => detector.Check(new(start.AddSeconds(second),
            [new(new(default, "GPU", null, null), null, null, [],
                [new(new(new(77, created), name, null), null, null, [new(new(0, "Compute_0"), 90)])])], []));
        Assert.Single(Sample(0, "xmrig.exe", 1));
        for (int i = 1; i <= 30; i++) Assert.Empty(Sample(i, "renderer.exe", 2));
        Assert.Single(Sample(31, "renderer.exe", 2));
        Assert.Empty(Sample(32, "other.exe", 3));
        Assert.Empty(Sample(100, "other.exe", 3));
    }

    [Fact]
    public void MatchesOnlyExactDefenderPath()
    {
        var review = new GpuReview();
        Snapshot sample = new(DateTimeOffset.UtcNow,
            [new(new(default, "GPU", null, null), null, null, [],
                [new(new(new(1, 2), "app.exe", @"C:\A\app.exe"), null, null, [])])], []);
        Assert.Empty(review.Check(sample, detected: new HashSet<string> { @"C:\B\app.exe" }));
        Assert.Single(review.Check(sample, detected: new HashSet<string> { @"C:\A\app.exe" }));
    }
}

