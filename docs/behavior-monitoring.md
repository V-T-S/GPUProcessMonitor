# Activity monitoring

## Use

1. Open **Activity & evidence**, or double-click a process on **Monitor** to see only its activity. **Show all processes** removes that limit. A PID in the search field also finds events whose program could not be verified.
2. Repeated events are grouped. The number under **Times** opens the group. Turn **Group repeats** off to see every event.
3. Select an event to see its evidence beside the list. **Verify original record** looks up the Windows event and compares time and source. **Open event channel** opens Event Viewer. Both work only for events that come from a Windows event log.
4. **Mark reviewed** removes an alert from the list to review; you are alerted if it happens again. **Ignore from now on** stops alerts for that program and reason. Ignored events are still recorded, and an ignore ends when the program file changes. **Ignored alerts** lists them.
5. **Memory / CPU map** shows the memory areas of one process with their address, size and protection. Areas that are both writable and executable are marked for review; that alone does not mean malware. It is a picture of one moment, not a record of what was read or written.
6. **Saved history** adds recorded activity from earlier sessions. The list and exports show up to 6,000 matching events from the latest 30,000 records.
7. **Coverage / losses** shows which sources work and how many events were lost. Look at it before you conclude that something did not happen.

**Rules → Monitoring & response** turns the twelve categories, the recording and the automatic Defender scan on or off. Addresses and paths to watch are alert rules under **Rules**; none exist at first. Most events need administrator access.

## What is covered

| Category | Source | Available information | Important gaps |
| --- | --- | --- | --- |
| Process/thread | Kernel ETW, Sysmon, Security audit | Lifecycle events, PID, thread/parent fields where emitted | Short-lived processes and unverified PIDs, no command-line capture |
| Allocation/protection | Kernel virtual memory events, VirtualQueryEx | Allocation/free metadata and queryable region permissions | Not every protection change, read/write or instruction |
| Cross-process access | Existing installed/configured Sysmon | Process handle access, access rights, remote-thread event fields | No proof memory was read, no exact read/write address for handle operation |
| CPU/system | Existing GetProcessTimes/GetSystemTimes sampling, kernel/user split | CPU%, threads, handles, RAM, periodic per-process samples | Not CPU instruction trace, not arbitrary kernel CPU access |
| Network/socket | Existing TCP/IP table and ETW, Sysmon, Security/WFP audit | Remote IP/port/protocol/rates/DNS candidates, permitted or blocked connection events | DNS candidates are not verified hostnames; encrypted contents not inspected |
| Files | Kernel ETW, Sysmon, configured Security audit | File operation and path metadata where resolved | Audit policy and provider dependent; no file contents |
| Registry | Kernel ETW, Sysmon, configured Security audit | Registry operation and key/object metadata | No registry value contents; not all accesses |
| Module/DLL | Kernel ETW and configured Sysmon | Image loads, image addresses and sizes where emitted | Not all modules can be resolved |
| Tokens/privileges | Configured Security audit | Privileged operations, logon privilege events, credential access evidence where provided | Metadata, not raw tokens or secrets; system-level events may be unattributed |
| Services | System SCM log, configured Security audit | Service state, installation, configuration events | No guaranteed caller PID |
| Crypto | Existing enabled CAPI2 Operational log | Provider event identifiers and allowed metadata | Not all cryptographic APIs; no cryptographic keys |
| Device/driver | Configured Sysmon and kernel events where present | Driver load and raw-device access metadata | Not arbitrary IOCTL arguments; no new driver |

**User-mode and kernel telemetry:** the existing ETW session is extended; the project does not install a custom kernel driver. If the additional kernel flags fail the original basic network/disk collector is retried. Runtime category controls filter ingestion, not the ETW provider flags; consequently they do not necessarily lower OS-level event generation. The app does not install Sysmon, activate CAPI2 or change audit configurations. Optional channels report subscription/disabled/unavailable status, not guaranteed provider coverage.

## Alerts and automatic action

- Address alerts match exact IP addresses (IPv4/IPv6). Path alerts match exact provider-reported paths or directory/key descendants; path aliases and NT vs DOS naming are not resolved. Policy alerts need user review and do not themselves block traffic or object access.
- A sensitive process handle with relevant memory-access rights is a **potential** exposure indicator, not proof. Windows credential audit records reporting returned credentials are Review alerts. A normal signed program may trigger either. No credential values are acquired or stored.
- Windows Filtering Platform blocked events are Review alerts. Writable/executable memory regions are annotated as review indicators in the memory window. A JIT compiler can legitimately create executable writable regions.
- Automatic response (enabled by default) requests a Defender file scan for a recent high-severity event only if a current process lifetime and local non-system executable can be verified. Requests are rate-limited and failures/outcomes are logged. Actual remediation is under Windows Defender settings and **may quarantine a file**. The application never ends, suspends or blocks a program by itself. Firewall rules are created only when you confirm them, or as allow rules in learning mode if you turn that on. Turn off automatic response to use investigation only. The Defender command-line path may not exist on some installations.
- This is a triage enhancement, not a complete AV replacement, exploit blocker, sandbox, DLP system, API hook, or custom endpoint-detection driver.

## Privacy, performance, storage

All events use UTC timestamps and unique IDs. Lifetime verification is based on existing sampled process identities plus timestamps and available source-image name; PID-only observations remain unverified. Windows can reuse PIDs, and short-lived processes may never receive a verified identity. Never authorize automatic action from PID alone.

The app records allowlisted metadata only. It intentionally excludes packet payloads, memory contents, command lines, registry values, private keys, raw audit XML and arbitrary event messages. Obvious token-like strings in retained metadata are redacted as defense in depth; names, paths, IPs and other metadata can still themselves be sensitive. Logs are local plain JSONL under `%LOCALAPPDATA%\GPUProcessMonitor\BehaviorLogs`; protect that folder with normal Windows account permissions and review exports before sharing. This is not encrypted or tamper-evident evidence storage.

There is a bounded live queue (6,000 events plus 1,000 alert retention), bounded journal queue (2,048), per-category per-second caps (60 kernel/snapshot, 100 audit), up to four 16 MiB journal files and an exclusive writer lock. Old history expires on rotation. Busy apps can drop events. Windows ETW losses are separately surfaced. Stop persistence to stop new journal entries; existing records remain. No automatic report is sent anywhere. The existing dashboard pause freezes its resource samples, but background ETW/audit monitoring continues in normal GUI mode. The CLI/MCP/diagnostics outputs are unchanged.

## GitHub and Windows reference review

- Microsoft [PerfView TraceEvent](https://github.com/microsoft/perfview) and its [programmer guide](https://github.com/microsoft/perfview/blob/main/documentation/TraceEvent/TraceEventProgrammersGuide.md): existing pinned library is the primary collector; avoid duplicate ETW frameworks. Kernel parser event fields and callback method names were checked against the supplied release's TraceEvent DLL metadata strings.
- Microsoft [Sysmon documentation source](https://github.com/MicrosoftDocs/sysinternals/blob/main/sysinternals/downloads/sysmon.md): optional events describe process, image, network and object operations. Cross-process access requires appropriate installation/configuration; opening a process is not a read of a specific address.
- Microsoft [KrabsETW](https://github.com/microsoft/krabsetw): alternative ETW consumer, not included because the application already has a managed ETW library.
- [System Informer](https://github.com/winsiderss/systeminformer): reviewed as a capability comparator for resource graphs, processes, network and stacks; no code or driver imported.
- Windows [VirtualQueryEx](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualqueryex) and [MEMORY_BASIC_INFORMATION](https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-memory_basic_information): documented read-only metadata query used for x64 virtual regions.
- Microsoft [WDK object callback sample](https://github.com/microsoft/Windows-driver-samples/tree/main/general/obcallback): a kernel driver would represent a separate signed, reviewed project. It is deliberately not built or installed here, and object callbacks do not yield complete instruction or API traces.

## Tests

Automatic tests cover the categories, alert rules, grouping, reviews, export and the memory map, with sample events and short-lived programs. Address and program-start alerts were also tried on Windows 11. See [tests and known gaps](validation.md) for what was not.
