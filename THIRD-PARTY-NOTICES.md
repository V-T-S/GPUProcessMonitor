# Third-party software

The locally published Windows x64 build includes the following unmodified libraries. Full license texts and supplier notices are in [licenses](licenses/). The package lock files in each project record resolved versions and hashes, including build-only dependencies and other platform assets.

| Component | Version | Terms and source |
|---|---|---|
| .NET and Windows Desktop | 10.0.16 | MIT and included notices, Microsoft and .NET Foundation contributors |
| ScottPlot | 5.1.59 | [MIT, Scott Harden / Harden Technologies](https://github.com/ScottPlot/ScottPlot/tree/fc81e78241e532daa97b47049b399dff81e80054) |
| SkiaSharp, SkiaSharp.HarfBuzz and native Windows assets | 3.119.0 | MIT and bundled third-party notices |
| HarfBuzzSharp and native Windows assets | 8.3.1.1 | MIT and bundled third-party notices |
| LibreHardwareMonitorLib | 0.9.6 | [MPL 2.0 source](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/3d331e3370efb858411f19511373eff65a218701) and included third-party notices |
| BlackSharp.Core | 1.0.7 | [MPL 2.0 source, Florian K.](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0) |
| DiskInfoToolkit | 1.1.2 | [MPL 2.0 source, Florian K.](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea) |
| RAMSPDToolkit-NDD | 1.4.2 | [MPL 2.0 source, Florian K.](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce) |
| HidSharp | 2.6.4 | Apache 2.0, James F. Bellinger |
| Mono.Posix.NETStandard | 1.0.0 | [Mono licensing and notices](https://github.com/mono/mono/blob/main/LICENSE) |
| System.Management, System.CodeDom | 10.0.2 | MIT, .NET Foundation and contributors |
| System.IO.Ports | 10.0.3 | MIT, .NET Foundation and contributors |
| System.IO.FileSystem.AccessControl | 5.0.0 | MIT, .NET Foundation and contributors |

The MPL-covered libraries are distributed in executable form. Corresponding source is available at the exact links above under the [Mozilla Public License 2.0](licenses/MPL-2.0.txt).

Build and tests use the .NET 10 SDK, Microsoft.NET.Test.Sdk 18.13.0 (MIT), xUnit 2.9.3 and xunit.runner.visualstudio 3.1.5 (Apache 2.0). The MIT [windows_exporter](https://github.com/prometheus-community/windows_exporter/tree/8f61beb1acd4356b2116743c372166ae2936e0fa) source was consulted for collector design. No Go binary is shipped.

The AI interface uses ModelContextProtocol.Core 2.5.0 (Apache-2.0, see licenses/MCP.txt), Microsoft.Extensions.AI.Abstractions 11.1.0 and Microsoft.Extensions.Logging.Abstractions and DependencyInjection.Abstractions 11.0.1 (MIT). See the project lock files for the full dependency graph.
System.Diagnostics.DiagnosticSource 11.0.1 is distributed under MIT.
Microsoft.Diagnostics.Tracing.TraceEvent 4.0.2 (MIT, Microsoft) supplies the optional kernel network event reader.

## Offline network map

Natural Earth public domain admin-0 country geometry (simplified from 10m) and label coordinates (10m), revision ca96624a56bd078437bca8184e78163e5039ad19, https://github.com/nvkelso/natural-earth-vector and https://www.naturalearthdata.com/about/terms-of-use/.
Country ranges are derived from sapics/ip-location-db server-country IPv4 and IPv6 CSVs, https://github.com/sapics/ip-location-db/releases/download/latest/server-country-ipv4.csv and https://github.com/sapics/ip-location-db/releases/download/latest/server-country-ipv6.csv. Open Data Commons Public Domain Dedication and License 1.0, https://opendatacommons.org/licenses/pddl/1-0/. The derived lookup data in World.gz is dedicated under PDDL 1.0. The local packer is scripts/pack-world.py. The app does not send destinations to a location service.
