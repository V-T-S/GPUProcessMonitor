# Architecture

* **Core** defines immutable snapshots, counter keys, aggregation, history and alert state. Sampling owns one ICollector, runs it serially on a background task, and publishes a latest snapshot with volatile reads. Exceptions produce diagnostics. Cancellation disposes the collector. A slow UI skips obsolete frames.
* **Infrastructure** implements Windows PDH, D3DKMT and process access. A bounded native array buffer and two generations of instance caches handle churn. Per-process paths are cached against creation time. Only restricted names need a shared Tool Help process list. ProcessActions uses limited query rights plus only the requested operation. Destructive calls act on verified handles. Settings and exports replace complete files through local temporary files.
* **Sensors** owns a separate, opt-in LibreHardwareMonitor worker. Only GPU discovery is enabled. It polls at about three seconds. Sensor devices are listed under their own names because matching multiple identical adapters by name is ambiguous. Monitoring never requests elevation.
* **App** runs a WinForms message loop, checks for new snapshots every 200 ms, and feeds the virtual grid, charts and tray alerts. Each plot request supersedes any pending request. ScottPlot renders into a SkiaSharp surface backed by a Windows bitmap on a worker. Old bitmaps are disposed. Only visible rows request icons through a bounded channel. Minimizing continues sampling and history while skipping redraws.
* **Core.Tests** exercises fixtures, including multiple adapters and rapidly recycled PIDs. **IntegrationTests** runs Windows providers, an offscreen STA dashboard, temporary-file exports and disposable child-process checks.

## Data lifetime

At most 3,601 timestamped frames retain GPU and memory levels plus verified client rates, with a one-hour cutoff. Memory grows with the number of monitored clients in that window. The window starts at launch and is discarded on exit. No history is automatically written to disk. An export captures the latest displayed sample when the dialog opens. The user chooses the destination. No network service or telemetry is used.

## Failure behavior

The collector accepts partial data with diagnostics and waits for a second rate sample after opening a query. A failed collection closes the query and retries next cycle. Individual failed paths are retried and the query is rebuilt after a cooldown. Missing hardware metadata leaves raw counter IDs available. Stale PIDs cannot authorize actions or historical joins. Tree termination uses a point-in-time descendant list. A failed preflight stops the request. Windows can still deny a later operation, or a process may create children after enumeration. Termination cannot be rolled back.
