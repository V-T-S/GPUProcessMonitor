# Changes

## 1.0.0

First published version, with a new interface.

- One window with a menu on the left: Monitor, Activity & evidence, Connections, Compare, Scan & update, Rules and Settings. The world map folds out below every screen.
- Double-click a process to open its activity, or its Down or Up value to open its connections.
- Activity groups repeated events, shows the evidence beside the list, and remembers reviewed and ignored alerts.
- Rules shows all Windows Firewall rules, including those of Malwarebytes Windows Firewall Control. Programs and addresses can be blocked or allowed, also for a limited time, with backup and restore.
- Alert rules for programs, addresses, program starts and paths.
- New programs: notifications about programs that the firewall stopped, and an optional learning mode. Both use an optional background helper.
- Scan results name what identified a program, with a reference and a VirusTotal lookup by fingerprint.
- Signed app updates from GitHub, and installation in Program Files.
- Program icons can be turned off.

Removed: the old GPU window, the Full dashboard, the separate windows for activity, connections and the map, and the switches `--classic`, `--full`, `--check-orbit`, `--check-live-routes` and `--check-multiroute`. "Start in Full dashboard" is replaced by **Settings → Start on**. Saved settings, history and named layouts are kept.

## Before 1.0.0: activity monitoring

- Activity and evidence for each process, in twelve categories.
- Process, thread, module, memory, file and registry events with administrator access, and optional reading of existing Sysmon, Security, Service Control Manager and CAPI2 event logs. No driver is installed and no audit policy is changed.
- Memory map of a process, processor time in user and kernel mode, restricted addresses and paths, checking an event against the original record, and CSV and Markdown export.
- Local activity history with limits on size and rate, and counts of lost events.
- Optional Microsoft Defender scan of a program file after a high alert.
