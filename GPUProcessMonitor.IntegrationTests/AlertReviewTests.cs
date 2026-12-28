using GPUProcessMonitor.Core;
using GPUProcessMonitor.Infrastructure;

namespace GPUProcessMonitor.IntegrationTests;

public sealed class AlertReviewTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("gpu-monitor-test-").FullName;
    private string Store => Path.Combine(folder, "alert-review.json");
    private string Program => Path.Combine(folder, "tool.exe");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    public AlertReviewTests() => File.WriteAllText(Program, "version 1");
    public void Dispose() => Directory.Delete(folder, true);

    private static OperationEvent Alert(string? path, int second = 0, string reason = "Reason A", string name = "tool.exe") =>
        new(Guid.NewGuid(), Now.AddSeconds(second), 10, 20, name, OperationCategory.File, "Test", "Read", "FileName=x", Severity: "Review", Reason: reason, Path: path);

    [Fact]
    public void ReviewCoversOneProgramAndReasonUntilItHappensAgain()
    {
        var reviews = new AlertReviews(Store);
        var first = Alert(Program);
        Assert.Equal(AlertState.None, reviews.State(first with { Severity = "Info" }));
        reviews.Review(first, first.Time);
        Assert.Equal(AlertState.Reviewed, reviews.State(first));
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program, 1)));
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program, 0, "Reason B")));
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Path.Combine(folder, "other", "tool.exe"))));
        var later = Alert(Program, 5);
        reviews.Review(later, later.Time);
        reviews = new AlertReviews(Store);
        Assert.Equal(AlertState.Reviewed, reviews.State(later));
        reviews.UndoReview(later);
        Assert.Equal(AlertState.ToReview, reviews.State(later));
        Assert.Equal(AlertState.Reviewed, reviews.State(first));
        reviews.UndoReview(first);
        Assert.Equal(AlertState.ToReview, new AlertReviews(Store).State(first));
    }

    [Fact]
    public void IgnoreEndsWhenTheProgramFileChanges()
    {
        var reviews = new AlertReviews(Store);
        Assert.Null(reviews.Ignore(Alert(Program)));
        Assert.Equal(AlertState.Ignored, reviews.State(Alert(Program, 100)));
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program, 0, "Reason B")));
        // Same name somewhere else is a different program.
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Path.Combine(folder, "copy", "tool.exe"))));
        // After a restart the file is compared before anything is hidden.
        reviews = new AlertReviews(Store);
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program)));
        reviews.CheckFiles();
        Assert.Equal(AlertState.Ignored, reviews.State(Alert(Program)));
        // A new time stamp alone is not a change of the program.
        File.SetLastWriteTimeUtc(Program, DateTime.UtcNow.AddDays(-3));
        reviews.CheckFiles();
        Assert.Equal(AlertState.Ignored, reviews.State(Alert(Program)));
        File.WriteAllText(Program, "version 2");
        reviews.CheckFiles();
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program)));
        Assert.Single(reviews.Ended);
        Assert.Empty(new AlertReviews(Store).Ignored);
    }

    [Fact]
    public void IgnoreEndsForAReplacementWithTheSameSizeAndTimeAfterRestart()
    {
        Assert.Null(new AlertReviews(Store).Ignore(Alert(Program)));
        var time = File.GetLastWriteTimeUtc(Program);
        File.WriteAllText(Program, "version 2");
        File.SetLastWriteTimeUtc(Program, time);
        var reviews = new AlertReviews(Store);
        reviews.CheckFiles();
        Assert.Empty(reviews.Ignored);
    }

    [Fact]
    public void UndoAndUnknownFilesKeepAlertsVisible()
    {
        var reviews = new AlertReviews(Store);
        Assert.NotNull(reviews.Ignore(Alert(null)));
        Assert.NotNull(reviews.Ignore(Alert(Path.Combine(folder, "missing.exe"))));
        Assert.Empty(reviews.Ignored);
        Assert.Null(reviews.Ignore(Alert(Program)));
        reviews.StopIgnoring(Assert.Single(reviews.Ignored));
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program)));
        Assert.Null(reviews.Ignore(Alert(Program)));
        File.Delete(Program);
        reviews.CheckFiles();
        Assert.Equal(AlertState.ToReview, reviews.State(Alert(Program)));
        File.WriteAllText(Store, "{ not json");
        Assert.Empty(new AlertReviews(Store).Ignored);
    }

    [Fact]
    public void AlertsRememberTheProgramFile()
    {
        var info = new ProcessInfo(new(10, DateTime.UtcNow.AddMinutes(-1).ToFileTimeUtc()), "tool.exe", Program);
        var frame = new Snapshot(DateTimeOffset.UtcNow, [], []) { Network = [new GpuProcess(info, null, null, []) { Peers = [new("TCP", "192.0.2.5", 443, null, 0, 0, 0, 0)] }] };
        using var monitor = new BehaviorMonitor(new BehaviorOptions(RestrictedIps: "192.0.2.5"), persistent: false);
        monitor.ObserveSnapshot(frame);
        Assert.Equal(Program, Assert.Single(monitor.AlertsAfter(0)).Path);
        Assert.Empty(monitor.AlertsAfter(1));
    }
}
