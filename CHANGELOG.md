# Changes in the behavior-monitoring source preview

- Added an activity/evidence window accessible from AV-Scan and process details with all twelve configurable monitoring categories.
- Extended the existing elevated ETW collector with process/thread, image, allocation, file and registry operations; basic collector fallback on optional flag failure.
- Added optional subscriptions to existing Sysmon, Security, Service Control Manager and CAPI2 event logs without installing a driver or changing audit policy.
- Added query-only virtual memory map, per-process user/kernel CPU shares, restricted-IP and resource alerts, sensitive-access audit indicators, original event record verification, and filtered CSV/Markdown exports.
- Added bounded local journal, retained alerts and rate/queue-drop status.
- Added configurable rate-limited automatic Microsoft Defender file-scan response, subject to verified process lifetime, local executable and Defender availability. No automatic termination or network blocking.
- Added unit/integration test source and Windows validation checklist. This source has not been compiled or run on Windows in the editing environment.

See docs/behavior-monitoring.md for coverage, privacy, evidence limitations and GitHub reference review.
