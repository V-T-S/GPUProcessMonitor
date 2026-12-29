# GPU Process Monitor

A local monitor for Windows 10 and 11 x64. It shows which programs use the graphics card, memory, processor, disk and network, what they connect to, and what they do. You can end a program or cut it off from the network. C# and .NET 10 WinForms.

There is no account and no telemetry. The app contacts the internet only to check for updates (you can turn that off), and when you use ping, route tracing or a link.

## Install

1. Download `GPUProcessMonitor-win-x64.zip` from [Releases](https://github.com/V-T-S/GPUProcessMonitor/releases) and extract the whole ZIP to a local folder. Keep all files together.
2. Start **GPUProcessMonitor.App.exe**. It needs no .NET installation.
3. Optional: choose **Settings → Install in Program Files…**. Windows asks for approval once. Remove it later in Windows Settings or with **Uninstall…** in the app.

The program files have no Windows publisher certificate, so Windows may show a SmartScreen warning. Compare the SHA-256 of the ZIP with the one on the release page before you start it. Automatic updates have their own signature, see [Updates](#updates).

A graphics driver that provides the Windows GPU counters (WDDM) is required for GPU use and memory. The first percentage needs two readings. A dash means that no value is available. Click the status line at the bottom for diagnostics.

## Screens

The menu on the left opens one screen at a time. The bar above has the graphics card, pause, the interval (1, 2, 5 or 10 seconds), **Export snapshot** and administrator access.

| Screen | What it does |
|---|---|
| **Monitor** | Totals, suggested actions, a chart and the live process list. Double-click a process for its activity, or its Down or Up value for its connections. |
| **Activity & evidence** | What programs did, with repeats grouped and the evidence beside the list. Mark alerts as reviewed or ignore them from now on. |
| **Connections** | The latest 5,000 combinations of program and address in this session, with ping, route tracing, alerts and blocks. |
| **Compare** | One to eight panels side by side: network, GPU memory, GPU activity, RAM, CPU, disk, threads and handles. |
| **Scan & update** | Light scan, Microsoft Defender scans, and shortcuts to antivirus, Windows and Store updates. |
| **Rules** | Windows Firewall rules, alert rules, new programs, usage limits and monitoring choices. |
| **Settings** | Themes, icons, app updates, startup, recording, layouts and installation. |

The **World map** folds out below every screen and shows the program of that screen, or all programs.

### Standard and administrator access

The app starts with standard access. Windows gives these only to administrators:

- network and disk speeds per program, and with them the map history
- file, registry, memory and module events
- paths of protected programs

**Restart as administrator** asks Windows for approval and restarts the app. The charts of the current session start again.

## Block and allow

**Block network…**, **Block this IP…** and **Allow** create a rule in Windows Firewall. Each time the app shows what can go wrong and asks how long the rule lasts: 10 minutes, 1 hour, 24 hours or until you remove it. An address is blocked only for that one program unless you choose every program.

- Every change needs administrator rights. With standard access, Windows asks for approval for that one change.
- A Windows scheduled task ends a timed rule, even if the app is closed. If the PC is off at that time, the rule ends at the next start.
- Rules of the app use the group **GPU Process Monitor**. Undo them under **Rules**.
- The app comes with no rules of its own. It shows all rules that are on the PC, including those of Malwarebytes Windows Firewall Control. If **Secure Rules** is on there, authorize the group first, or it may disable or delete the rules.
- Before it changes a rule that another program made, the app saves a backup of all rules. Rules set by an organization can only be viewed. Critical Windows programs cannot be blocked or ended.
- **Back up and restore** puts back missing or changed rules one by one. It does not restore the general firewall settings. A few rules have rare conditions that cannot be recreated exactly; the app only lets you turn those off.
- A firewall rule applies to one program file. A program that is moved or renamed escapes it.

**End process…** can cost unsaved work. The app can alert you if the program starts again. It does not stop it from starting.

### New programs and learning mode

**Rules → New programs** can tell you when the firewall stops a program that has no rule. This needs the **background helper**, a small Windows service that you install once with your approval and can remove on the same page. The helper reports blocked programs and installs signed updates. It never creates, changes or deletes firewall rules.

**Learning mode** is off until you turn it on. With administrator access it creates an outgoing allow rule for programs with a valid digital signature and notifies you only about unsigned ones. With standard access it never creates a rule and always notifies you. It never allows programs that run scripts, such as PowerShell, by itself. Use the learning mode of only one program at a time. A valid signature shows who published a program, not that it is safe.

## Alerts and scans

Alert rules notify you once per program until you review the alert. They can watch a program that connects, an address, a program that starts, or a file or registry path. **Usage limits** alert you about high GPU or memory use.

Suggested actions are leads, not proof. They use known miner names, Windows names in the wrong folder, heavy GPU use from Temp or Downloads, long periods of high load, and recent Defender detections. Normal programs can match, and harmful ones can be missed.

**Light scan** checks the signatures of running programs. The result names what identified each program, with a link to an explanation. **Check on VirusTotal** opens the browser and looks up the file's fingerprint (SHA-256). The app never uploads a file, and nothing is sent until you click.

After a high alert the app can ask Microsoft Defender to scan the program file. This is on at first, runs at most once every 10 minutes and **may quarantine the file**. Change it under **Rules → Monitoring & response**. The app never ends or blocks a program by itself.

See [activity monitoring](docs/behavior-monitoring.md) for what is recorded and what Windows does not report.

## World map

Click **World map** to open it. Green dots move toward your PC for downloads, orange dots move away for uploads.

- Scroll to zoom, drag to move, click a country to filter. **3D globe** switches the view, and **Full screen** has automatic rotation.
- **Connections**, **History** and **Routes** are beside the map. History shows the last hour, day or 7 days, with totals or a replay.
- **Live ping** and **Auto trace** send real ping requests to the addresses that are shown. Both are off at first.
- Countries are estimates from tables on origin PC. No address is sent anywhere to look it up. VPNs and large networks can make them incorrect or misleading.
- Host names come from the Windows DNS cache. They are possible names, not proof of the site that was visited.

## Compare and layouts

**Panels** chooses what is shown. Drag a colored title to move a panel, drag the gaps to resize. Click **+** beside a program to see its addresses. Drag a program to the table header to pin it.

**Settings → Layouts and app** saves the window size, Compare panels, map and Monitor columns under a name. Layouts saved by earlier versions can still be loaded. **Start on** chooses the first screen.

## Updates

**Settings → App updates** has four choices: **Download, then ask** (the default), **Fully automatic** (needs the background helper), **Only tell me** and **Off**. The app checks this GitHub page once a day or once a week. GitHub sees your internet address; nothing about your PC's activity is sent.

An update installs only if its signature belongs to this app, its checksum is correct and it is newer. You can also install a signed ZIP yourself, or go back to the previous version. Settings, rules and history are kept.

## Your data

Everything is stored under `%LOCALAPPDATA%\GPUProcessMonitor`:

| What | Where | Limit |
|---|---|---|
| Settings, layouts, alert rules and reviews | `.json` files | |
| Activity history, on at first | `BehaviorLogs` | 64 MiB |
| Map history, on at first, needs administrator access | `MapHistory` | 7 days |
| Network logs, off at first | `NetworkLogs` | 64 MiB |

No passwords, file contents or network contents are recorded. Names, paths and addresses can still be private, so read an export before you share it. The files are not encrypted. Charts are kept in memory for up to one hour and end with the app.

## Command line

| Switch | Effect |
|---|---|
| `--network`, `--compare`, `--all` | Start on the network list, on Compare, or on Compare with all eight panels |
| `--map`, `--globe`, `--orbit` | Start with the map, the globe, or the full-screen rotating globe |
| `--orbit-ping` | The rotating globe with live ping, which contacts the addresses shown |
| `--api` | Write one JSON report to the standard output |
| `--mcp` | Local MCP server over standard input and output |
| `--light-scan` | Write a light scan as text. In PowerShell add `\| Out-String` |
| `--diagnose file.json 30 1000` | Write measurements: file, number of samples, milliseconds. Exit code 3: no GPU engine measured |
| `--check-window 90` | Run off-screen for 90 seconds. Exit code 4: no data or chart |
| `--check-network 20` | The same for network speeds, as administrator. Exit code 5: no speeds |

### Use with an AI client

Add this to the configuration of an MCP client that starts local programs, and adjust the path:

```json
{
  "mcpServers": {
    "gpu-monitor": {
      "command": "C:\\Program Files\\GPU Process Monitor\\GPUProcessMonitor.App.exe",
      "args": ["--mcp"]
    }
  }
}
```

Call `gpu_report` with `{}`. It returns process names, PIDs, readings, network addresses, review reasons and coverage, without program paths or raw Defender events. Percentages are 0–100, memory is in bytes, speeds are in bytes per second and null means unavailable. No network port is opened. The client may send the results to its model provider. Treat names as untrusted data.

Exports and JSON use the same units. In CSV files totals are repeated for each engine, so do not add them up. Scripts in `scripts` summarize network logs: `network-summary.py`, `peer-summary.py` and `watch-network.py`.

## Build

Windows x64, PowerShell and the .NET SDK 10 are required. The first build downloads packages from NuGet.org.

```powershell
.\scripts\build.ps1 -Publish
```

This builds, runs the tests and creates `artifacts\win-x64` and `artifacts\GPUProcessMonitor-win-x64.zip`. Add `-Offline` to use downloaded packages, and `-Live` to require real GPU counters and test the sensors. Tests use off-screen windows and their own short-lived programs. They do not change the firewall.

An app you build yourself accepts only updates that are signed for this project. For versions of your own, empty `GPUProcessMonitor.Infrastructure\update-key.txt`, create a key pair with `dotnet run --project GPUProcessMonitor.ReleaseTool -- new-key`, and change the address in `UpdateFeed.cs`.

More: [architecture](docs/architecture.md), [measurements](docs/counters.md), [activity monitoring](docs/behavior-monitoring.md), [tests and known gaps](docs/validation.md), [changes](CHANGELOG.md), [third-party notices](THIRD-PARTY-NOTICES.md).
