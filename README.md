# GPU Process Monitor

A local Windows 10 and 11 x64 desktop monitor for GPU clients, engines, memory and optional hardware sensors. C# and .NET 10 WinForms. No account, service, database or automatic upload.

## Run

Extract the entire `GPUProcessMonitor-win-x64.zip` to a writable local folder and start **GPUProcessMonitor.App.exe**. Keep the DLLs and runtime folders beside the executable. The self-contained release needs no SDK or runtime installation. The executable is locally built and unsigned. Ordinary monitoring runs as the current user.

A WDDM driver exposing the Windows GPU performance counters is required for utilization and memory. Allow two samples for the first engine rate. Click the status line for diagnostics if a counter is missing. A dash means unavailable. Small measured rates can round to 0.0%.

## Use

- Pick a GPU in the header. Adapter memory and utilization come from Windows. The busiest engine determines GPU utilization. A raw adapter ID means Windows exposed counter instances without matching device metadata.
- Set the collection interval to 1, 2, 5 or 10 seconds. Pause freezes the current display. Resume starts a new rate interval. No process is suspended.
- Switch between utilization and dedicated/shared memory. Choose 60 seconds, 5 minutes, 15 minutes or 60 minutes. History starts at launch. The selected verified process appears alongside the GPU trace. The vertical scale adapts to recent activity.
- Check **Sensors** to replace the engine list with the available device readings. Temperature, power, fan speed and clocks vary by driver. Hardware is listed by its own reported name. Uncheck to release the optional sensor provider.
- Search by executable, PID or engine. Click a column to sort or filter for activity, memory or verified identity. Double-click a row for all its engines. Right-click or use **Process actions** to copy the PID or path, open Explorer, set priority or end a process.
- Windows can withhold metadata or reject operations. The app blocks critical processes, its own process and unverified identities. A termination can lose unsaved work. Ending a tree also targets its descendants. Windows can change the tree during the operation. There is no undo.
- In **Settings**, set GPU and dedicated-memory percentage alerts. Zero disables each threshold. Alerts cover all adapters, require a known capacity for VRAM and rearm after usage falls below the threshold with a small margin. Windows notification settings control delivery. Minimize-to-tray is optional. Double-click the tray icon to restore, or right-click to pause or exit.
- **Export** captures all adapters and processes in the current snapshot, including executable paths when available. Search filters only change the table. Review exports before sharing them. CSV uses one row per process engine, repeats totals and leaves missing fields blank. Do not sum repeated columns. JSON schema version 1 keeps nested adapter, process and engine records, explicit units, timestamps and nulls. Sensor values are displayed separately from the counter snapshot.

Preferences are stored at `%LOCALAPPDATA%\GPUProcessMonitor\settings.json`. Remove that file while the app is closed to reset them. Closing the app discards in-memory history.

## Build and verify

From the source directory, use Windows x64, PowerShell and .NET SDK 10. The build script prefers a local `.dotnet` SDK if present. The first restore uses NuGet.org. Later builds can use the cached package versions.

```powershell
.\scripts\build.ps1 -Publish
.\scripts\build.ps1 -Offline -Live -Publish
.\scripts\diagnose.ps1 -Samples 180
```

The first command builds, tests and creates `artifacts\win-x64` and `artifacts\GPUProcessMonitor-win-x64.zip`. The second additionally requires live counters and opts into the hardware sensor probe. It needs a populated local package cache. Tests use offscreen windows and their own short-lived PowerShell children. Test results are under `artifacts\tests`. An optional workload test runs with `GPU_OBSERVE_PROCESS` set to an active workload's executable name, including .exe.

The diagnostics script enumerates local counter sets and writes a uniquely named JSON report in the current folder. For the portable app alone, use `GPUProcessMonitor.App.exe --diagnose sample.json 30 1000` with a new output filename, sample count and interval in milliseconds. Exit code 3 indicates no measured engine. A second option, `--check-window 90`, runs an offscreen dashboard for 90 seconds with settings and tray disabled. It exits with code 4 if no snapshot or chart arrives.

See [architecture](docs/architecture.md), [GPU counters](docs/counters.md), [test results and limitations](docs/validation.md) and [third-party notices](THIRD-PARTY-NOTICES.md).

## Local AI access and suspicious GPU use

Click Review for all adapters. Indicators include miner names, system names outside System32, GPU activity of at least 25% in Temp or Downloads, and verified process activity of at least 75% on compute or 3D engines for 30 seconds. The local Defender Operational log is checked for matching file paths in up to 256 event 1116 detections over seven days. Log access and process paths can be restricted. A prior detection may have been remediated. This is triage only. Legitimate workloads may trigger alerts and renamed or intermittent malware can be missed. No automatic process actions occur.

Use GPUProcessMonitor.App.exe --api with redirected stdout for one JSON report. Percentages are 0–100, memory is in bytes and null means unavailable. Each invocation starts a new observation period, so use the GUI or keep the MCP session open for sustained-load detection.

For an MCP client that supports stdio, merge this entry into its local configuration. Adjust the absolute path after moving the release.

    {
      "mcpServers": {
        "gpu-monitor": {
          "command": "D:\\GPTCode\\my-gpu\\artifacts\\win-x64\\GPUProcessMonitor.App.exe",
          "args": ["--mcp"]
        }
      }
    }

Call gpu_report with {}. The client receives process names, PIDs, readings, review reasons and coverage status. Executable paths and raw Defender events are excluded. Treat names as untrusted data. No network listener, AI provider or credentials are required. A connected client may send results to its model provider. Review client privacy settings before connecting.

## Network usage

Choose **Network · all PIDs** in the process filter to see system-wide active clients, including browsers whose networking process differs from their GPU process. The normal GPU table also shows the process-wide TCP, Down and Up columns. Click a header to sort. TCP counts established IPv4 and IPv6 connections. It does not measure throughput.

On a standard account, TCP counts work without elevation. Windows kernel network tracing requires elevated permissions. When available, Down and Up show TCP and UDP send/receive event bytes per second, including local traffic. No packet contents are stored. A dash indicates missing access, unverified identity, warmup or lost events. Short-lived processes may disappear between samples. The bottom status line shows coverage. Use Enable rates to explicitly restart in Network mode through Windows UAC. Cancelling keeps the current session open. A restart clears in-memory history. The --network switch opens this view directly. Recently active processes remain visible for up to 30 seconds while still running. Select Network in the chart or filter to see the rate columns without GPU-only fields. Connections shows live rates and observed byte totals. --check-network runs an offscreen check and returns 5 if no nonzero network rates appeared in the table.

The MCP and API report includes networkStatus and network, with tcpConnections, downloadBps and uploadBps (bytes per second). GPU rows also include these fields. CSV includes extra network-only rows without an adapter. Count each PID once across engines and adapters.

## Network history and logs

Choose Network in the chart selector and select a process. Use the Network · all PIDs table filter to include applications without GPU activity. The graph tracks download and upload in KiB/s for the selected verified process lifetime for up to one hour. Unknown measurements and sampling gaps remain blank.

In Settings enable Save local network logs for future sessions. Open network logs opens %LOCALAPPDATA%\GPUProcessMonitor\NetworkLogs. The app rotates network.jsonl through three backups at about 16 MiB each. It records timestamp, status, name, PID, creation time, connection counts and available byte rates. Logs include remote IPs, ports and matching DNS cache names. Packet contents and executable paths are excluded. Logging is off by default. Turning it off leaves existing files intact.

For a dedicated five-minute capture run python -I -S scripts/watch-network.py from an administrator PowerShell in the source directory after publishing. This starts the local stdio MCP client, checks for rate availability, and creates a timestamped folder under artifacts/measurements. Check status.txt before using the results. Use python scripts/network-summary.py followed by the path to samples.jsonl or network.jsonl to generate a per-process CSV. Byte totals are estimates based on rates and observed intervals. Missing rates are blank. Incomplete coverage and traffic from VPNs or loopback can affect totals.


## Connections

Click Connections to review the most recent 5,000 process and endpoint combinations in the current session. Use the filter to narrow by process name, PID, address, protocol, port or DNS candidate. Right-click a process and choose Connections to prefill its PID. The same remote address can appear under multiple processes or ports. Down and Up are observed bytes since the entry was first seen, including local and VPN traffic. Partial means one or more intervals were unavailable. Unknown totals stay blank.

Standard access lists established TCP peers. With administrator privileges, kernel network events also report active TCP and UDP peers, including traffic on sockets that closed between table samples. Very short-lived processes can disappear before attribution. No external DNS lookups or reputation uploads are performed. Windows DNS cache A/AAAA matches are refreshed about every 15 seconds. Candidates are machine-wide, can change or be absent because of DNS caching, language settings and browser DNS. A shared IP cannot identify a specific domain or divide bytes across hostnames. Treat all names as untrusted.

MCP gpu_report, --api, snapshot JSON and optional local JSONL logs include network[].peers[]. Each peer reports protocol, ip, port, dnsCandidates, receivedBytes and sentBytes for the latest interval plus downloadBps and uploadBps in bytes per second. Use scripts/peer-summary.py followed by a JSONL file to create a deduplicated .peers.csv with observed totals. A skipped interval contributes no bytes. Review the file before sharing because it contains network destinations.


## Compare

Click Compare on the dashboard for Network, GPU memory, GPU activity and System RAM. Choose Four tables for independent rankings or One table for a joined view. Search by process name or PID, sort by column or select a verified process to highlight matches. GPU panels follow the dashboard adapter. The range selector covers up to one hour of this session. Gray traces show upload, shared GPU memory and Copy activity.

RAM in use is total physical memory minus available memory. Working sets include shared resident pages, so adding process rows will not reproduce the system total. Network rates cover measured processes. Use Enable rates on the dashboard if Windows requires elevated tracing.

In Compare, select a row and click Details, double-click it or press Enter. The timestamped snapshot includes Overview, GPU engines and Endpoints. Right-click to copy a PID or path or open connection history by PID. PID history may include an earlier process that used the same number. Protected processes may show a generic icon. Launch with --compare to open the four tables directly.

### CPU and disk

Use the panel selector in Compare or launch with --all for all eight panels. The CPU + disk preset includes threads and handles. The mixed preset shows CPU, RAM, disk and GPU. Disk rows initially rank by combined read and write speed. Click a header to rank by one direction. Run elevated for per-process disk and network rates. The total covers all physical disks, including SSDs.

### Arrange Compare

Open Panels to check any one to eight resources. Drag a chart or process table by its colored title to move it. Drag the grips between neighbors or rows to resize. The center grip between charts and Processes changes the space for graphs. Double-click it for the default height. Match tables to charts synchronizes the orders and proportions. Reset layout restores the original four. On closing Compare, the app saves panel choices, order, proportions and table mode in LocalAppData/GPUProcessMonitor/compare-layout.json.

Drag column headers to reorder fields and drag header edges to resize. In Compare, drag a process name to the header to pin it first or onto another pinned row to reorder pins. An amber stripe marks pins. Right-click to pin or unpin. Pins are temporary and require a verified process lifetime.

Network rows show current remote IPs ordered by combined traffic. Hover for the full list or right-click in Compare to copy addresses. Search by IP, name or PID. A dash means no observed address. Open Details for ports and DNS candidates, or PID history for earlier connections.

### Live IP traffic and world map

Choose Network in the dashboard, or use Compare. Click + beside a process or press Space to expand its current remote IPs. Each row adds together TCP and UDP transfer rates across ports for one IP in the current sampling interval. Dashes mean no reliable rate. Use the elevated monitor for rates. Established TCP endpoints can appear while idle. Short UDP activity can disappear on the next sample. Use Connections for session history.

Possible names come from the local Windows DNS cache. Shared addresses may match multiple domains. Missing entries, encrypted DNS and private browser caches can leave names unknown. No reverse DNS or external geolocation requests are made.

World map opens from the dashboard and Compare or with --map. Use the Compare row menu or double-click a map table row to isolate a process. Search by name, PID, IP, country or domain. Green dots move toward This PC for downloads, orange dots move outward for uploads. Pause motion stops animation while readings keep updating. This PC is a diagram anchor. The map uses estimated country labels and illustrative curves. VPNs, proxies, CDNs and IP allocation changes can affect location estimates. Unmapped and local IPs stay in the table.

### Explore a country

Scroll over the map to zoom around the pointer, or use the − and + buttons (1× to 32×). Drag to pan and choose Fit map to restore the world view. Click a country, marker or visible country label to highlight it and show all matching processes. This resets the text and process filters. Click the country button or open water to clear the country filter.

IP ↓ and IP ↑ show each address’s current transfer rates. Process ↓ and Process ↑ show the sum for the matching addresses within the country, once on the first row of each PID. The summary above the table totals the filtered rows. Unknown measurements remain unavailable. The locations are country estimates. DNS candidates can include several possible names for the same address.

### World map history and replay

The desktop monitor records local map history by default when elevated tracing provides valid samples. Turn it off under Settings → Record local map history. This is separate from optional JSONL network logs. The monitor must be running and sampling. Earlier traffic cannot be reconstructed. History is read from compressed files under %LOCALAPPDATA%\GPUProcessMonitor\MapHistory. Only one monitor writes to the archive per profile. The data includes timestamps, executable name, PID and creation time, IP, DNS candidates and measured byte deltas. No packet payloads or executable paths are stored.

On the map, switch Live to Last hour, Last 24 hours or Last 7 days. The initial table shows totals for the selected window at the time of loading. Refresh advances that window. Group by process, country, IP, domain or IP and domain. Click a country, double-click a process or search to narrow the view. Hover over a history row for exact bytes and process start time. Separate launches are distinct even when Windows reuses a PID.

Replay steps through 10-second, 5-minute or 30-minute frames respectively. 1× advances one frame per second. Use 2×, 4× or 8×, pause or scrub the timeline. Totals returns to the full window. The slider spans the first to last recorded frame. Internal gaps have no sample data. The recorded duration counts measured intervals, and missing endpoints or unreadable blocks can result in partial totals. Idle addresses without transferred bytes do not appear in totals. Shared DNS matches are grouped together once. They do not identify the specific domain responsible for traffic. Country names are offline estimates.

Files rotate by UTC hour. While recording, complete hourly files older than the seven-day window expire. Disabling recording preserves existing files. The last buffered block (normally about 15 seconds) can be lost on a crash. Close the monitor before manually removing saved map history.

### Full dashboard

Full dashboard opens by default, including on upgrade. Clear Start in Full dashboard in Settings to start in GPU view. Use F11 or launch GPUProcessMonitor.App.exe --full to open it explicitly. F11, Escape or GPU view returns to the original GPU dashboard and process actions.

Full dashboard uses one sampler and one map archive. It opens with all eight resource panels, process rankings and the interactive traffic map. Select Automatic, Side by side, Stacked, Resources only or Map & history. Automatic stacks on narrower windows. Drag the divider to resize. The Map button in Resources focuses the selected verified process on the map. Use the PID button to clear the filter. The map supports live data, country selection and replay. The toolbar provides engine or optional sensor readings, Connections, Export, Review and Settings. Click the readings to see the longer list.

Drag the dotted Resources or World map heading onto the other section to swap them, or use Layouts → Swap map and resources. Drag panel titles within charts or rankings, drag column headers to reorder, and drag gaps to resize. The horizontal handle directly above the IP table adjusts the map height. Double-click that handle to reset the split.

Select 3D globe to rotate the Earth by dragging. Scroll to zoom around the center, click a visible country to filter its traffic, and use Fit map to recenter. The globe hides destinations on its far side. Rotate it or choose 2D map to see those destinations. The connection list covers both hemispheres. Both projections use the same offline data and support replay.

Layouts → Save layout as… creates a named snapshot. Use the same menu to load or delete one. Closing the window saves the last session separately under %LOCALAPPDATA%\GPUProcessMonitor\dashboard-layouts.json. It includes the window bounds, panel order, splits, table mode, column widths and order, chart range and map camera. Live filters, process identities and replay playback are temporary. Compare retains its own settings. Reset view restores the eight panels and automatic arrangement. Network and disk process rates need elevated tracing permissions.

## Appearance and 3D startup

Use the theme selector beside the GPU name to switch between Midnight, Cyberpunk, Matrix and Cyber Atlas. The palette is a global preference shared by all layouts. Matrix adds decorative falling digits. Motion trails and destination pulses indicate measured traffic, and Pause motion freezes the effects. Cyber Atlas uses an original teal globe with amber upload routes. All projections use the same local traffic source and offline geography.

Launch with --globe for the full dashboard in 3D. On normal exit the last projection and camera are saved. The 2D map button switches back. Select an active country label or visible land, then click the country filter to return to all destinations.

## Full-screen globe and automatic rotation

Click Full screen in the World map header to expand the globe on the same display. Exit full, Escape or F11 restores the dashboard and its original divider. Click Auto rotate to clear filters, fit the globe and sweep through all longitudes in about 40 seconds. Active routes animate on the visible hemisphere. Local and unmapped endpoints remain available in Connections.

Click a country or its label to stop the camera and open the connection list. In Live mode the list updates per process and IP with DNS hints, download and upload rates and grouped process totals. In history mode the selected period stays active. Dragging, zooming and Pause motion stop automatic rotation. Select Auto rotate again to resume. The rotation preference is stored with the map layout. Full screen itself is temporary.
Use --orbit to start in full-screen auto rotation. --check-orbit temporarily selects a mapped live country, checks new samples and rendered frames, and resumes rotation. The local report in %LOCALAPPDATA%\GPUProcessMonitor\orbit-check.txt can contain a process, IP and DNS name.

## Rotation settings and connection diagnostics

Use the speed dropdown next to Auto rotate in 3D mode. Choose ¼×, ½×, 1×, 2× or 4× (160 to 10 seconds per revolution), move east or west, restore the last rotation state, always start rotating or always start still when loading a layout. Rotate when entering full screen is independent. Auto rotate clears filters and fits the globe. Manual interaction pauses rotation.

Right-click a unicast IP in the live map table or Connections to select Ping (ms) or Trace route. The diagnostic window keeps the selected address even when table rows move. Ping sends one ICMP request, with optional repeat every three seconds. Trace route tests up to 30 hops with one request per hop. Intermediate times marked ~ are elapsed probe times. No reply can indicate ICMP filtering. These measurements are separate from the application's traffic and are never added to history.

## Live IP latency and globe routes

Turn on Live ping below the world map or beside the Connections filter. The monitor sends ICMP echo requests to current unicast peer IPs only. One result per address is shared across the live map table, Connections and expanded network rows. Results refresh roughly three seconds after each reply. Four probes can run concurrently, so busy lists take longer. The option starts off each session. No reply is distinct from a sub-millisecond response. ICMP latency may differ from application latency. The option sends diagnostic traffic even when the map is hidden. Turn it off to cancel outstanding probes.

Right-click a live IP and choose Trace on 3D globe. The route temporarily replaces normal traffic trails. The orange marker follows the numbered hops and the banner cycles through IPs, time and estimated country. Times marked ~ measure elapsed time to an intermediate ICMP response. Markers represent countries, not router coordinates. Same-country markers are offset for readability. Dotted lines lead to a side list for unanswered, unmapped or off-screen hops. The animation repeats the observed route without repeating the network requests. Clear route cancels a running trace and returns to traffic. The route can differ from the path taken by the application.
Launch with --orbit-ping for full-screen rotation and live ICMP latency. --check-live-routes also traces two responding established destinations, stores local hop frames and a report under %LOCALAPPDATA%\GPUProcessMonitor\RouteChecks, then resumes rotation. The report contains addresses. The globe fits mapped hops and the destination when possible, leaving unlocated hops in the side list.

## Simultaneous routes

In Live mode enable Auto trace all under the map. This starts ICMP diagnostics for observed unicast peer IPs across all processes. The option is off by default. It clears the initial search and country filters. Subsequent filters narrow the view. Turn it off to cancel probes and clear the overlay. Switching to history or requesting an individual trace stops automatic tracing.

The scheduler runs up to two traces at a time and shares one per destination across processes. A trace may take up to 30 hops with 1.5-second waits. Refreshes are eligible after two minutes. Cached routes remain during refresh, and recently missing peers stay visible for 30 seconds to smooth short gaps. Previous indicates an older result kept after a failed refresh. The activity is real network traffic.

The 2D and 3D views share the same paths. Each process has a color. Each timed hop shows its ICMP round-trip time from this PC, not the delay between routers. A tilde marks elapsed estimates. Private, unanswered and off-screen hops appear at the side. Colliding labels may be omitted. Open Hop details to see the full process, PID, destination, responder, time, country estimate and status for each route. Dotted lines and country markers are schematic. The map cannot determine a physical path or router location.
Use --orbit-all to open the full-screen rotating globe with Live ping enabled and tracing off. Select Auto trace all to start tracing manually. --check-multiroute additionally compares drawn paths in 3D, 2D and restored 3D, saving local checks and images in %LOCALAPPDATA%\GPUProcessMonitor\MultiChecks. Both switches send diagnostic ICMP traffic to active peers. Screen labels are arranged near country estimates with dotted leaders. The side columns are for private, unanswered and out-of-view hops. Hop details lists every result when labels are crowded.
Hide traces switches the map back to ordinary traffic while keeping the current trace, automatic route collection and live ping intact. Show traces restores the overlay. Use Clear route or turn off Auto trace all to stop collection.
Review opens the malware and miner review. It checks process names and recent Defender path matches across the system, plus GPU-load indicators. Quick and full scans are manual Microsoft Defender actions. Windows policy may quarantine files. Check Protection history for actions. A zero exit code is not proof of a clean machine.


### Security and updates

AV-Scan > Light scan takes a fresh process snapshot and checks Windows file signatures once per unique local executable path. Run with administrator rights for broader path visibility. Suspicious flags include miner names, misplaced Windows names, mismatched hashes and unsigned programs in temporary or download folders. Unidentified includes inaccessible paths and unverified publishers. Flags are leads, not confirmed infections. Use Defender quick or full scan for malware scanning and Protection history to review actions. Update antivirus requests a Defender signature update. Windows patches and Store app upgrades open their respective update screens for manual review. Settings > Upgrade or patch GPU Monitor accepts a complete trusted portable ZIP. Paste its SHA-256 from the local build record. After verification, start the installed copy from the new version folder and point shortcuts there. The prior version remains available for rollback. There is no automatic download or installation.

For a text report in PowerShell use ./GPUProcessMonitor.App.exe --light-scan | Out-String. Exit code zero indicates the check completed, regardless of flags.


## Process activity & evidence (source preview)

Open **AV-Scan → Activity & evidence**, or use the corresponding command in a process's details/context menu. This adds a live metadata-only operation timeline, per-process investigation, twelve configurable monitoring categories, optional Windows event-log sources, query-only memory region maps, user/kernel CPU statistics, restricted-resource/IP alerts, original-event verification, local history, and CSV/Markdown export. Automatic response requests a Defender scan for qualifying recent high-risk events; it never automatically kills processes. See [behavior monitoring, GitHub review, and validation status](docs/behavior-monitoring.md) before building or using this source preview.
