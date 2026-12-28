using System.Diagnostics;

namespace GPUProcessMonitor.Core;

public sealed class Sampling(ICollector collector)
{
    private volatile int interval = 1000;
    private volatile bool paused;
    private volatile Snapshot? latest;
    public event Action<Snapshot>? Sampled;
    public Snapshot? Latest => latest;
    public bool Paused { get => paused; set => paused = value; }
    public int Interval { get => interval; set => interval = Math.Clamp(value, 1000, 30000); }

    // Single writer. Readers can skip frames without causing a backlog on the UI thread.
    public Task RunAsync(CancellationToken stop) => Task.Run(async () =>
    {
        using (collector)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (paused)
                    {
                        while (paused) await Task.Delay(150, stop);
                        collector.ResetRates();
                    }
                    long start = Stopwatch.GetTimestamp();
                    try { latest = collector.Sample(stop); }
                    catch (Exception ex) when (!stop.IsCancellationRequested) { latest = Snapshot.Failure(ex.Message); }
                    Sampled?.Invoke(latest);
                    while (!paused)
                    {
                        int left = interval - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (left <= 0) break;
                        await Task.Delay(Math.Min(left, 200), stop);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    });
}
