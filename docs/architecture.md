# Architecture

* **Core** defines immutable snapshots, counter keys, aggregation, history and alert state. Sampling owns one ICollector, runs it serially on a background task, and publishes a latest snapshot with volatile reads. Exceptions produce diagnostics. Cancellation disposes the collector. A slow UI skips obsolete frames.
* **Infrastructure** implements Windows PDH, D3DKMT and process access. A bounded native array buffer and two generations of instance caches handle churn. Per-process paths are cached against creation time. Only restricted names need a shared Tool Help process list. ProcessActions uses limited query rights plus only the requested operation. Destructive calls act on verified handles. Settings and exports replace complete files through local temporary files.
* **Sensors** owns a separate, opt-in LibreHardwareMonitor worker. Only GPU discovery is enabled. It polls at about three seconds. Sensor devices are listed under their own names because matching multiple identical adapters by name is ambiguous. Sensors never request elevation.
* **App** runs a WinForms message loop, checks for new snapshots every 200 ms, and feeds the virtual grid, charts and tray alerts. Each plot request supersedes any pending request. ScottPlot renders into a SkiaSharp surface backed by a Windows bitmap on a worker. Old bitmaps are disposed. Only visible rows request icons through a bounded channel. Minimizing continues sampling and history while skipping redraws.
* **Core.Tests** exercises fixtures, including multiple adapters and rapidly recycled PIDs. **IntegrationTests** runs Windows providers, an offscreen STA dashboard, temporary-file exports and disposable child-process checks.

* **ReleaseTool** signs a package for publication. It is not part of the app.

## The window

`Dashboard` is one window. Its parts are files named after what they do: `Dashboard.Window.cs` builds the menu and screens, `Dashboard.Monitor.cs`, `.Pages.cs`, `.Scan.cs`, `.Rules.cs` and `.Settings.cs` the screens, `.Map.cs` the fold-out map and `.Layouts.cs` the saved layouts. Compare and the world map are forms that are placed inside the window. A page such as process details covers the current screen until it is closed. Dialogs are used only for confirmations, names and file selection.

## Changes to the PC

The app runs with the rights of the user. A change that needs more starts a second, short-lived copy with administrator rights. Windows asks for approval, and the copy accepts only the one request whose SHA-256 it was started with, through a private pipe. It checks the request again before it changes anything.

* Firewall rules are created through the Windows Firewall interface in the group "GPU Process Monitor". A timed rule has a scheduled task that removes it with the firewall command of Windows. A backup of all rules is saved before a rule of another program is changed.
* The background helper is a Windows service. It reports blocked programs to the signed-in user and installs updates whose signature is correct. It has no function that changes firewall rules.
* Updates: `update.json` names the version, size and SHA-256 of the package. It is signed with ECDSA; the public key is part of the app. The private key is not in this repository. The installer checks the signature and checksum again with administrator rights, keeps the previous version, and refuses older ones except when the user goes back.

## Data lifetime

At most 3,601 timestamped frames retain GPU and memory levels plus verified client rates, with a one-hour cutoff. Memory grows with the number of monitored clients in that window. The window starts at launch and is discarded on exit. This chart history is not written to disk. Settings, activity and map history are separate files with their own limits, see the README. An export captures the latest displayed sample when the dialog opens. The user chooses the destination. No telemetry is used.

## Failure behavior

The collector accepts partial data with diagnostics and waits for a second rate sample after opening a query. A failed collection closes the query and retries next cycle. Individual failed paths are retried and the query is rebuilt after a cooldown. Missing hardware metadata leaves raw counter IDs available. Stale PIDs cannot authorize actions or historical joins. Tree termination uses a point-in-time descendant list. A failed preflight stops the request. Windows can still deny a later operation, or a process may create children after enumeration. Termination cannot be rolled back.
