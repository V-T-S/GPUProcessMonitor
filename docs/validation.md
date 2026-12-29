# Tests and known gaps

This file starts with version 1.0.0. The older measurements below describe earlier versions.

## Version 1.0.0

Tested on one PC: Windows 11 Pro (build 26200) x64, one graphics card in use, 100% display scaling, .NET SDK 10.0.405.

All 165 automatic tests passed, with live GPU counters and sensors required. One optional test, which needs a chosen workload to be running, was skipped.

A 25-minute off-screen run compared this version with the last one before the redesign, both with standard access and one reading per second. The new version changed its screen every 10 seconds and had the map open, later as a globe. The old version stayed on one screen, so the figures show stability and are not a direct speed comparison.

| | Version 1.0.0 | Before the redesign |
|---|---|---|
| Processor time | 51 s in 1,502 s (3.4% of one core) | 20 s in 1,492 s (1.3% of one core) |
| Private memory after 12, 18 and 24 minutes | 146, 151 and 150 MiB | 81, 85 and 85 MiB |
| Windows handles after 2 and 24 minutes | 585 and 582 | 527 and 528 |

Memory includes up to one hour of chart history, so it can still grow slowly during the first hour. Runs of several hours were not tested.

Tried for real, besides the automatic tests:

- The app showed the same number and IDs of firewall rules as Windows (2,117), and reading them changed nothing.
- With a harmless test program: allow, block, a 10-minute block that ended on time with the app closed, unblock, backup and restore. The original rules were unchanged afterwards.
- New programs: a signed and an unsigned program with standard access (a notification each, no rule) and as administrator with learning mode (the signed one was allowed, the unsigned one gave a notification).
- Updates: the helper refused a changed package, a changed version number, another key and a missing signature. A signed test version was installed, and going back to the previous version worked.
- Network speeds with administrator access, live route tracing, the globe, full screen, and alerts for an address and a program start.

### Not tested

- Windows 10, a PC with several active graphics cards, a Windows version in another language, and display scaling above 100% on a real screen. Scaling was only simulated.
- Downloading an update from GitHub, Fully automatic updates, updating without the helper, and an update that is interrupted. The last one was only simulated.
- On the real firewall: blocking an address, editing a rule, importing a rules file, changing a rule of another program, and a timed block that ends after the PC was off.
- Allow and Block from a notification, removing the helper, the helper after a restart of the PC, two signed-in users, notifications during a full-screen game, and uninstalling.
- File, registry and module events in daily use with administrator access.

# Earlier versions

## Stage 1 · Windows collector

Release built with zero warnings and errors on Windows 10 build 19045 x64. Passed 12 core tests and the live PDH/D3DKMT test with GPU_REQUIRE_COUNTERS=1. Get-Counter independently exposed GPU Engine, GPU Process Memory and GPU Adapter Memory. One sample had 415 engine instances. The collector named an AMD Radeon R9 200 Series with 15 engines. Another counter LUID lacked hardware metadata. This does not establish the presence of a second physical card. No forced driver reset or non-English OS was tested.

## Stage 2 · WinForms

Release built cleanly. 12 core and 2 integration tests passed. An offscreen STA message loop rendered the live dashboard, checked rows, pause/resume, search and resize. Visual inspection confirmed the table, cards and restricted-process fallback. Physical multi-DPI displays remain pending.

## Stage 3 · Charts and sensors

Release built cleanly. 13 core and 4 integration tests passed, including a 4,001-sample history eviction and identity test, sensor denial, and the optional live sensor probe (four readings returned). Verified ScottPlot rendered live utilization with local time labels. Individual sensor calibration and all sensor types across vendors remain unverified.

## Stage 4 · Actions and export

Release built cleanly. 14 core and 9 integration tests passed. CSV quoting, nulls, schema, alert hysteresis, corrupt settings and guardrails were exercised. A test targeting its own just-started PowerShell child saw the tree change during enumeration and correctly refused to proceed. The test now lets console startup settle before checking the tree. Both end modes and a priority change then passed with disposable processes. No existing user process was modified. Interactive confirmation, clipboard, Explorer and notification delivery still require manual checks.

## Stage 5 · Measurements and coverage

The final locked Release build completed with zero warnings and zero errors. All 32 tests passed (21 core and 11 integration, zero skipped), with live counters, the sensor probe and the FFmpeg observer enabled. The final hardware encoding repeat measured a 22.288% peak on engine 11. The self-contained x64 output includes the .NET runtime.

All observations below are local to Windows 10 build 19045 x64, 24 logical processors, AMD Radeon R9 200 Series, .NET 10.0.16. Release build and tests used SDK 10.0.405. The machine also exposed an unidentified counter LUID. We did not count it as a second physical board.

| Check | Result |
|---|---|
| Counter stress, 100 samples at a requested 50 ms interval | Before optimization, mean 130.05 ms and 254,312 allocated bytes per sample. The collector missed the requested cadence. Sharing a restricted-process name lookup and using span lookups for counter names reduced this to 9.71 ms and 134,684 bytes per sample in the repeat run. |
| Default collector, 180 one-second samples after warmup | 180 samples with engine data, 0 diagnostics. Mean 9.80 ms, p95 12.64 ms, maximum 17.11 ms. 1.328 CPU seconds in 180.012 wall seconds (0.74% of one core). Managed allocations on the sampling thread averaged 134,653 bytes per sample. |
| Self-contained app, 90-second offscreen smoke check | Chart rendered and exit code 0. From seconds 10 through 80, CPU averaged 3.45% of one core, with working set 80.4 MiB and private bytes 30.3 MiB at second 80. Startup, visible-window compositing and enabled sensors are outside this interval or test. |
| AMD hardware encoding | FFmpeg 8.0 produced a local 1280 × 720, 30 fps H.264 clip using h264_amf. The workload observer saw FFmpeg at 21.596% peak on VideoEncode engine 11. |
| Browser playback and 3D | An isolated headless Chrome instance played the local clip (275 frames) while rendering 544 WebGL frames on ANGLE Direct3D 11, AMD Radeon. Peaks for Chrome were 17.568% on VideoDecode, 1.895% on 3D and 0.085% on Copy. These are concurrent workload observations, not performance targets. |
| Lifecycle and permissions | Actual restricted process identities, disposable child priority and termination, active sampling during rapid child exits, and simulated high PID churn. |
| Counter and sensor loss | Missing-counter and failure/recovery fixtures, real sensor probe and a simulated denial. Hardware counters were not disabled. |
| Layout, charts and history | Offscreen WinForms rendering, minimum size, 150% layout scaling simulation, all chart time ranges, adapter/filter changes and one-hour history eviction with 4,001 generated samples. |
| Export and preferences | Temporary CSV and JSON files checked for quoting, formula protection, units, nullable values and atomic replace. Corrupt settings recovered. |

### Pending manual and hardware checks

- Windows 11, a physical integrated-only machine and multiple identified physical GPUs. The automated fixtures cover these data shapes only.
- Actual mixed-DPI display moves, a non-English Windows install, driver reset or hot unplug, a real counterless driver, and hours-long or overnight runs.
- Sensor accuracy by vendor, tray notification delivery with Windows notification policies, interactive confirmation dialogs, clipboard and Explorer handoff.
- A sensor library or driver can be slow or unsupported. It runs separately and is opt-in. A physical board may lack capacity data. The monitor reports missing values in that case.

The process list and charting tests use temporary Windows forms. The optional named-process observer requires a running workload and is skipped on ordinary builds unless GPU_OBSERVE_PROCESS is set. In this workspace, raw test reports are under artifacts/tests and benchmark data under artifacts/measurements.


## AI interface and review update

The local API and MCP protocol smoke test is scripts/test-mcp.py followed by the executable path. It checks initialization, tool discovery and a live report. Review tests use inert synthetic names, load and detection records. No malware is executed. The performance measurements above predate this update.
Updated build passed 23 core and 11 integration tests including live encoding. A stale DiagnosticSource assembly from an older output directory caused a portable MCP failure. Publishing from a fresh staging directory corrected it.
Network update checks include deterministic per-PID event accounting and a real loopback transfer with established socket enumeration. Live kernel byte rates remain pending on an elevated Windows account.

## Network history update

An elevated local MCP run recorded 299 distinct samples over 300.77 seconds. TCP and UDP rate status was available throughout. This verifies live ETW collection on this PC. The data includes local traffic and is not a measurement of ISP usage. The network history and log test verifies PID lifetime separation, missing points, rotation and path exclusion.

## Endpoint accounting

Network tests cover established loopback sockets, distinct TCP/UDP peers and shared DNS candidates. A preliminary Windows run showed TCP receive events use the connection-oriented destination field for the remote peer. That run was excluded. The corrected collector matched seven receiving TCP endpoints to Windows netstat by PID, remote IP and port. A new 300.45-second capture recorded 299 snapshots with no mismatches between summed peer rates and per-process rates. Name hints are not verified per-flow hostnames. The live observations were IPv4. IPv6 traffic attribution still requires live coverage.
