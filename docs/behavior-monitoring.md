# Behavior monitoring and investigation (source preview)

## Using the new UI

1. Extract the updated source in a **new folder**, leaving the original portable release intact.
2. On a Windows x64 test machine with .NET SDK 10 and NuGet access, run `./scripts/build.ps1 -Publish -OutputName win-behavior` from the extracted source root. Resolve any build/test failure before installing or distributing. If the framework reference changes the NuGet lock graph, review the restore diff before regenerating lockfiles; do not disable locked restore silently.
3. Run the newly built dashboard (not the old executable). Choose **AV-Scan → Activity & evidence**. From either dashboard process details or the original process context menu, choose **Activity & evidence** for the selected PID lifetime. **All processes** clears that scope. A numeric filter can also find unverified events by PID.
4. **Monitoring settings** enables/disables any of the twelve categories at runtime, controls persistence/automatic Defender response, and accepts restricted destination IPs or resource paths. All twelve categories and persistence/automatic response are enabled on a fresh configuration. Restricted policies start empty (there is no universal list of destinations or memory locations a process should never use).
5. Choose **Alerts only** to review indicators. Double-click an event or choose **View evidence** for the full collected metadata, explanation, unique event ID, provider and original event channel/record ID. **Verify original record** queries the exact local event record and checks timestamp/provider; **Open event channel** opens Event Viewer where available. Raw Windows messages, payloads and credential values are not copied.
6. **Memory / CPU** queries the chosen verified process's virtual address map with query-only access and displays address, region size, protection, state, type, CPU user/kernel shares and current endpoints. Writable-and-executable regions are labelled for review, not automatically classified as malware. This is a point-in-time memory map, **not** an instruction-level record of the address accessed. Export this report separately.
7. Check **Saved history** for recent persisted activity. The event grid and exports show up to 6,000 matching entries; the reader considers up to the most recent 30,000 stored records. Use **Export CSV** or **Export Markdown** for the currently displayed events. Markdown links reference evidence sections within the same document; CSV provides event IDs and provenance fields. A separate memory/CPU report can be exported in either format.
8. Use **Coverage / losses** before drawing conclusions. Elevation remains explicit through the existing UAC network-rates workflow. Do not alter Windows security policies just to make monitoring appear complete.

## Coverage matrix

| User setting | Existing/new provider | Available information | Important gaps |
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

- Restricted destinations match exact IP addresses (IPv4/IPv6). Restricted resources match exact provider-reported paths or directory/key descendants; path aliases and NT vs DOS naming are not resolved. Policy alerts need user review and do not themselves block traffic or object access.
- A sensitive process handle with relevant memory-access rights is a **potential** exposure indicator, not proof. Windows credential audit records reporting returned credentials are Review alerts. A normal signed program may trigger either. No credential values are acquired or stored.
- Windows Filtering Platform blocked events are Review alerts. Writable/executable memory regions are annotated as review indicators in the memory window. A JIT compiler can legitimately create executable writable regions.
- Automatic response (enabled by requested default) requests a Defender file scan for a recent high-severity event only if a current process lifetime and local non-system executable can be verified. Requests are rate-limited and failures/outcomes are logged. Actual remediation is under Windows Defender settings and **may quarantine a file**. The application does not automatically terminate, suspend, inject into processes or create firewall rules; turn off automatic response to use investigation only. The Defender command-line path may not exist on some installations.
- This is a triage enhancement, not a complete AV replacement, exploit blocker, sandbox, DLP system, API hook, or custom endpoint-detection driver.

## Privacy, performance, storage

All events use UTC timestamps and unique IDs. Lifetime verification is based on existing sampled process identities plus timestamps and available source-image name; PID-only observations remain unverified. Windows can reuse PIDs, and short-lived processes may never receive a verified identity. Never authorize automatic action from PID alone.

The app records allowlisted metadata only. It intentionally excludes packet payloads, memory contents, command lines, registry values, private keys, raw audit XML and arbitrary event messages. Obvious token-like strings in retained metadata are redacted as defense in depth; names, paths, IPs and other metadata can still themselves be sensitive. Logs are local plain JSONL under `%LOCALAPPDATA%\GPUProcessMonitor\BehaviorLogs` (portable mode uses its local Data directory); protect that folder with normal Windows account permissions and review exports before sharing. This is not encrypted or tamper-evident evidence storage.

There is a bounded live queue (6,000 events plus 1,000 alert retention), bounded journal queue (2,048), per-category per-second caps (60 kernel/snapshot, 100 audit), up to four 16 MiB journal files and an exclusive writer lock. Old history expires on rotation. Busy apps can drop events. Windows ETW losses are separately surfaced. Stop persistence to stop new journal entries; existing records remain. No automatic report is sent anywhere. The existing dashboard pause freezes its resource samples, but background ETW/audit monitoring continues in normal GUI mode. The CLI/MCP/diagnostics outputs are unchanged.

## GitHub and Windows reference review

- Microsoft [PerfView TraceEvent](https://github.com/microsoft/perfview) and its [programmer guide](https://github.com/microsoft/perfview/blob/main/documentation/TraceEvent/TraceEventProgrammersGuide.md): existing pinned library is the primary collector; avoid duplicate ETW frameworks. Kernel parser event fields and callback method names were checked against the supplied release's TraceEvent DLL metadata strings.
- Microsoft [Sysmon documentation source](https://github.com/MicrosoftDocs/sysinternals/blob/main/sysinternals/downloads/sysmon.md): optional events describe process, image, network and object operations. Cross-process access requires appropriate installation/configuration; opening a process is not a read of a specific address.
- Microsoft [KrabsETW](https://github.com/microsoft/krabsetw): alternative ETW consumer, not included because the application already has a managed ETW library.
- [System Informer](https://github.com/winsiderss/systeminformer): reviewed as a capability comparator for resource graphs, processes, network and stacks; no code or driver imported.
- Windows [VirtualQueryEx](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualqueryex) and [MEMORY_BASIC_INFORMATION](https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-memory_basic_information): documented read-only metadata query used for x64 virtual regions.
- Microsoft [WDK object callback sample](https://github.com/microsoft/Windows-driver-samples/tree/main/general/obcallback): a kernel driver would represent a separate signed, reviewed project. It is deliberately not built or installed here, and object callbacks do not yield complete instruction or API traces.

## Validation status

This is an edited source delivery, **not a Windows-tested executable**. The editing host has no .NET SDK or Windows kernel. Archive structure, source changes, project XML, original-file retention and supplied TraceEvent public method strings were checked. No NuGet restore, C# compilation, unit-test run, DLL publish, UI rendering, Windows event provider or Defender scan was executed here. The prior validation log describes the **original** project and must not be interpreted as validation of this update.

New tests: core category defaults, IP/resource policy, sensitive access indicators, CSV injection guard and MD evidence references; integration fixtures for process lifetime-checked memory map and restricted-IP alert/journal persistence. Run on a disposable Windows 10 and Windows 11 x64 VM with test data. Test standard vs elevated mode, missing Sysmon/CAPI2, no Defender, PID reuse, high event volume, journal rotation, view/filter/export, policy changes, pause, and shutdown; compare CPU/network results to baseline before release.

For automatic response tests, leave automatic scan disabled first, and only use benign disposable executables with a known local policy fixture; Defender may quarantine genuine threats and cannot be presumed to clean a system merely because a scan exited.
