# RMM-Traceroute
## Comprehensive Development Handoff

**Prepared for:** Internal development environment  
**Prepared from:** Full design and research discussion through July 29, 2026  
**Intended repository:** `ExactDoug/RMM-Traceroute`  
**Reference fork:** `ExactDoug/pingtracer`  
**Primary target:** Microsoft .NET Framework 4.8 on Windows  
**Primary use case:** Headless, scriptable, RMM-friendly route discovery and path-quality diagnostics

---

# 1. Executive Summary

The objective is to build a lean, headless Windows diagnostic utility that performs a fast traceroute-style path discovery and, when requested, a longer path-quality analysis suitable for use from Datto RMM and other remote monitoring and management systems.

The utility should not be a GUI conversion of PingTracer. The existing `ExactDoug/pingtracer` fork is a source-code reference containing useful asynchronous ICMP/TTL logic, especially `RouteTracerMethodD`, but the final product should be a new, focused codebase with no GUI, web frontend, graphing, profile management, or interactive application assumptions.

The intended product is a small command-line utility, tentatively named:

```text
rmm-traceroute.exe
```

It should support two principal usage patterns:

1. **Quick route discovery**
   - Resolve a target.
   - Dispatch TTL-limited ICMP probes asynchronously.
   - Identify visible intermediate hops.
   - Determine the lowest TTL that reaches the destination.
   - Run a short end-to-end destination test.
   - Finish quickly, even when intermediate hops do not answer.

2. **Extended path analysis**
   - Perform quick discovery.
   - Probe each TTL repeatedly, with bounded concurrency.
   - Continue probing the destination independently throughout the analysis.
   - Optionally test a real TCP service port.
   - Calculate loss, latency, jitter, percentiles, and responder variability.
   - Interpret results conservatively, especially where routers deprioritize or rate-limit ICMP control-plane responses.

The key technical principle is:

> Intermediate-hop latency or loss is not evidence of transit-path degradation unless the same degradation persists through later hops and reaches the destination.

The tool must distinguish:

- A router failing to generate ICMP Time Exceeded responses
- A router generating those responses slowly
- Actual end-to-end loss
- Destination ICMP filtering
- TCP service failure
- ECMP/load-balanced path variation
- Route changes during the test

The selected baseline is **.NET Framework 4.8** because it provides broad Windows compatibility, does not require deployment of a separate modern .NET runtime on most managed systems, and includes all essential APIs required for asynchronous TTL-limited ICMP probing and TCP service testing.

---

# 2. Current Project State

## 2.1 Intended new repository

A new public repository is intended:

```text
ExactDoug/RMM-Traceroute
```

At the end of the source conversation, this repository had not yet been created because the connected GitHub integration could modify existing repositories but could not create a new repository.

Recommended repository description:

```text
Fast asynchronous traceroute and path-quality diagnostics for Windows RMM automation.
```

Recommended initialization:

- Public repository
- No generated README during creation
- No generated `.gitignore`
- No generated license
- Add these deliberately in the first repository commit

## 2.2 Existing reference fork

The user forked PingTracer to:

```text
https://github.com/ExactDoug/pingtracer
```

Observed repository details during the discussion:

- Default branch: `master`
- Observed head commit:
  `d51a57bb6270bcc25d66a6d07983d0ce5879cc28`
- Observed commit message:
  `Most recent code changes (weeks ago) for web interface development.`

The fork is useful as a research and attribution source. It should not become the final RMM-Traceroute repository.

## 2.3 No code changes were made during the discussion

The research and architecture work did not modify the fork. No branch, pull request, file, tag, or release was created.

---

# 3. Problem Statement

Classic Windows route-diagnostic tools are useful but poorly suited to modern RMM automation.

## 3.1 Problems with `tracert.exe`

Windows `tracert`:

- Probes TTL values sequentially.
- Normally sends three probes per TTL.
- Waits at each TTL before advancing.
- Can become slow when hops do not return ICMP Time Exceeded.
- Produces localized, human-formatted text.
- Does not provide structured JSON or objects.
- Is awkward to parse reliably across Windows language configurations.
- Shows apparent intermediate loss or latency that technicians can easily misinterpret.
- Uses ICMP Echo probes, which may be treated differently from production traffic.

A silent or deprioritized hop can make a conventional trace feel unnecessarily slow.

## 3.2 Problems with `pathping.exe`

Windows `pathping` is closer to the desired diagnostic concept, but:

- It performs a route-discovery phase followed by a lengthy statistical phase.
- Default runs can take several minutes.
- Output is human-oriented and difficult to parse.
- It has both node and link-style loss columns that are easy to misunderstand.
- Intermediate ICMP response loss can be mistaken for forwarded packet loss.
- It is not an ideal library or script engine.
- It does not provide a clean finite JSON result.

## 3.3 Operational need

An MSP technician needs to launch an on-demand component against a Windows endpoint and quickly answer questions such as:

- What route does this endpoint appear to use?
- At what TTL is the destination reached?
- Are one or more hops invisible because they do not answer ICMP?
- Is latency or loss present at the destination?
- Does degradation begin around a particular path region?
- Does an intermediate router merely deprioritize traceroute responses?
- Is the actual application port reachable?
- Is the route stable over the test interval?
- Is the endpoint selecting IPv4 or IPv6?
- Which source interface and gateway are being used?
- Is the problem likely local, end-to-end, or only an artifact of ICMP control-plane behavior?

The answer needs to be usable from RMM automation without a GUI.

---

# 4. Product Goals

## 4.1 Primary goals

The utility should:

1. Run headlessly.
2. Be invokable from PowerShell, CMD, Datto RMM, scheduled jobs, and other automation.
3. Produce deterministic exit codes.
4. Produce technician-readable console output.
5. Produce structured JSON.
6. Perform route discovery faster than conventional sequential `tracert`.
7. Avoid waiting serially at every silent hop.
8. Support a short quick mode.
9. Support a longer analysis mode.
10. Measure the destination independently of intermediate-hop responses.
11. Optionally test a real TCP service port.
12. Explain likely ICMP suppression rather than blindly reporting “packet loss.”
13. Preserve multiple responders per TTL.
14. Report route changes.
15. Work on .NET Framework 4.8.
16. Require no GUI, browser, local web server, npm, Node.js, or Vite.
17. Avoid unnecessary third-party runtime dependencies.
18. Be appropriate for redistribution through a public GitHub repository and RMM component.

## 4.2 Secondary goals

The utility should ideally:

- Support IPv4 and IPv6.
- Allow explicit IP-family selection.
- Expose configurable timeouts, hop limits, probe counts, and pacing.
- Provide raw probe records in JSON for later analysis.
- Support beginning and ending route comparisons.
- Support configurable TCP ports.
- Calculate percentiles and jitter.
- Detect common result patterns conservatively.
- Allow future integration with Datto RMM monitors or components.
- Permit future addition of packet-size or PMTU-related diagnostics.

---

# 5. Non-Goals

The first implementation should not attempt to become:

- A GUI network-monitoring application
- A graphing application
- A persistent service
- A packet-capture suite
- A replacement for Wireshark
- A full Paris traceroute implementation
- A full MTR clone on the first iteration
- A bandwidth tester
- A topology-mapping platform
- A geolocation visualization tool
- A long-term database
- A provider-grade network measurement platform
- A direct accusation engine that identifies a specific carrier router as defective

The initial tool should focus on a reliable finite diagnostic.

---

# 6. Core Technical Insight: A Sequential Preliminary Trace Is Not Required

A traceroute-style probe is meaningful because of the TTL assigned to the packet. TTL values do not need to be tested strictly one after another.

The utility can:

1. Resolve the destination once.
2. Select a maximum TTL, such as 30.
3. Create probes for TTL 1 through TTL 30.
4. Dispatch them asynchronously or with a small stagger.
5. Collect results independently.
6. Determine the lowest TTL that reached the destination.

It is not necessary to know the path length before dispatching the probes.

If TTL 12 is the first TTL to receive a successful response from the destination, the apparent destination hop count is 12. Probes with TTL greater than 12 may also reach the destination because they were already in flight. Those higher-TTL destination responses should not be treated as additional hops.

The apparent destination TTL is:

```text
minimum TTL whose reply status is Success and whose responder is the selected destination
```

This is one of the most important implementation requirements.

---

# 7. Measurement Model

## 7.1 Route discovery probes

A route-discovery probe is:

- Addressed to the final destination.
- Sent using ICMP Echo.
- Assigned a controlled TTL.
- Expected to return:
  - `IPStatus.TtlExpired` from an intermediate router
  - `IPStatus.Success` from the destination
  - A timeout or other status if no useful response arrives

## 7.2 Per-hop analysis probes

For extended analysis, continue sending probes to the **final destination**, changing only the TTL.

Do not depend exclusively on directly pinging the interface addresses returned by intermediate hops.

Directly pinging intermediate router addresses is unreliable because:

- The responding interface may reject direct Echo Requests.
- The address may not be reachable as a destination from the endpoint.
- The return path can differ.
- The interface may be private or unnumbered in a meaningful operational sense.
- The direct ping may take a different route.
- A router may answer TTL-expired probes but reject ordinary ping.
- A router may answer ordinary ping but rate-limit TTL-expired responses differently.

Destination-directed TTL-limited probes preserve the measurement relationship to the target route.

## 7.3 Destination measurements

The destination should be probed independently throughout extended analysis.

Destination measurements are the authoritative source for:

- End-to-end ICMP loss
- End-to-end ICMP RTT
- End-to-end jitter
- Whether the destination continues to answer during intermediate-hop anomalies

## 7.4 TCP service measurements

Optionally test an application port such as:

- TCP 443
- TCP 3389
- TCP 22
- TCP 25
- TCP 587
- TCP 993
- A customer-specific port

TCP measurement should be reported separately from ICMP.

A successful TCP connection does not imply good ICMP behavior, and a successful ping does not imply that the service port works.

---

# 8. Correct Interpretation of Intermediate Hops

This project must not repeat a common diagnostic error.

## 8.1 Control plane versus forwarding plane

Routers commonly forward transit traffic in a fast path or hardware forwarding plane. A TTL-expired packet requires the router itself to generate an ICMP Time Exceeded message. That response is control-plane work.

Providers may:

- Rate-limit ICMP errors
- Deprioritize them
- Police control-plane traffic
- Drop them under load
- Apply different policies to ICMP than to production traffic
- Suppress reverse DNS
- Respond from a different interface
- Expose different paths because of ECMP

A router can forward production traffic normally while responding poorly to traceroute probes.

## 8.2 Interpretation rule

This pattern:

```text
Hop 7:       70% response loss
Hop 8:        0% response loss
Destination: 0% response loss
```

does not establish transit loss at hop 7.

Hop 7 forwarded sufficient traffic for later hops and the destination to answer. The likely interpretation is:

- ICMP response suppression
- Control-plane rate limiting
- Deprioritized Time Exceeded generation
- A measurement artifact

## 8.3 More meaningful pattern

This pattern is more concerning:

```text
Hop 7:       12% response loss
Hop 8:       13% response loss
Hop 9:       11% response loss
Destination: 12% response loss
```

This is consistent with end-to-end degradation beginning around that region, but it still does not prove that the IP address shown at hop 7 is the defective device.

Possible causes include:

- The link entering that region
- The link leaving that region
- Shared queue congestion
- A non-visible MPLS or tunnel segment
- Asymmetric return-path loss
- A load-balanced alternate path
- A router or link not directly represented in the trace

The tool should describe an approximate path region, not make an unsupported attribution.

---

# 9. Is Traceroute Still the Right Tool?

Traceroute remains useful for:

- Approximate outbound path discovery
- Identifying visible Layer 3 boundaries
- Determining where behavior appears to change
- Detecting route changes
- Comparing IPv4 and IPv6 paths
- Supporting escalation to a carrier or upstream provider

Traceroute is not sufficient by itself for:

- Proving which exact physical link is faulty
- Measuring one-way delay
- Showing the return path
- Proving intermediate forwarded packet loss
- Accurately representing every MPLS or tunneled segment
- Modeling every ECMP path
- Testing actual application availability

The correct modern approach is a composite diagnostic:

```text
Fast TTL sweep
+ destination ICMP sampling
+ repeated TTL-limited probes
+ optional TCP service testing
+ route-change comparison
+ conservative interpretation
```

---

# 10. Windows Tool Research Summary

## 10.1 `tracert.exe`

Good for:

- Familiar manual path discovery
- Raw corroborating output
- No deployment dependency

Poor as the primary engine because:

- Sequential
- Slow around silent hops
- Localized text
- No structured result model
- Parsing is brittle
- Reverse DNS can add delay unless disabled

## 10.2 `pathping.exe`

Good for:

- Manual path statistics
- Built-in Windows availability
- Comparison against custom results

Poor as the core engine because:

- Slow
- Human-formatted output
- Confusing result interpretation
- Difficult to automate reliably
- No clean API

## 10.3 `ping.exe`

Good for:

- Familiar destination check
- Manual corroboration
- Ubiquitous availability

Poor as the internal engine because:

- Localized text
- Summary parsing
- Limited structured data

## 10.4 PowerShell `Test-Connection`

Useful for:

- Simple scripted pings
- Structured results in some PowerShell versions

Limitations:

- Windows PowerShell 5.1 and PowerShell 7 differ materially.
- PowerShell 7 cannot be assumed fleet-wide.
- Modern traceroute and TCP options are not available consistently in Windows PowerShell 5.1.
- It is not the ideal engine for high-control asynchronous TTL fan-out.

## 10.5 `Test-NetConnection`

Useful for:

- One-time TCP reachability checks
- Technician-friendly diagnostics

Limitations:

- No ideal timeout control in Windows PowerShell 5.1.
- May perform extra name-resolution or diagnostic work.
- Not designed for repeated low-overhead latency sampling.
- Can generate confusing combined ICMP/TCP output.

## 10.6 `pktmon.exe`

Useful for:

- Local endpoint packet observation
- Local Windows drop reasons
- Determining whether traffic left or arrived
- Advanced troubleshooting

Not appropriate for default quick mode because:

- Administrative capture lifecycle
- Filters
- ETL output
- Conversion
- Cleanup
- Risk of leaving a capture active after failure

## 10.7 Sysinternals PsPing

Useful for:

- ICMP latency
- TCP latency
- Histograms
- Repeated service-level testing

Limitations:

- External binary
- Deployment and version management
- License/EULA handling
- Security-product scrutiny
- Not a traceroute engine

## 10.8 Direct .NET APIs

The best scripting and application foundation is:

```text
System.Net.NetworkInformation.Ping
System.Net.NetworkInformation.PingOptions
System.Net.NetworkInformation.PingReply
System.Net.NetworkInformation.IPStatus
System.Net.Sockets.TcpClient
System.Net.Sockets.Socket
System.Net.Dns
System.Threading.Tasks
```

These APIs return structured results and avoid command-output parsing.

---

# 11. Runtime Decision: .NET Framework 4.8

## 11.1 Decision

Target:

```xml
<TargetFramework>net48</TargetFramework>
```

## 11.2 Rationale

.NET Framework 4.8 is a strong default for this Windows RMM utility because:

- It is broadly available across managed Windows systems.
- It avoids deploying a separate modern .NET runtime in many environments.
- It supports the required ICMP and socket APIs.
- It works with Windows PowerShell 5.1-era systems.
- It has a small deployment footprint.
- Its lifecycle follows the Windows component lifecycle.
- It remains a practical compatibility baseline for Windows 10, Windows 11, and many Windows Server systems.
- The project does not need modern .NET-only features to perform the required tracing.

## 11.3 Important API limitations

The shared implementation must not rely on modern .NET-only overloads such as cancellation-token variants that are not available in .NET Framework 4.8.

Use:

```csharp
Task<PingReply> SendPingAsync(
    IPAddress address,
    int timeout,
    byte[] buffer,
    PingOptions options);
```

Do not assume:

```csharp
SendPingAsync(..., CancellationToken)
```

Use manual deadline patterns with `Task.WhenAny` where needed.

## 11.4 Build-time versus endpoint requirements

The build environment needs:

- Visual Studio or Build Tools capable of targeting .NET Framework 4.8
- .NET Framework 4.8 Developer Pack/reference assemblies
- A compatible C# compiler

The managed endpoint needs:

- .NET Framework 4.8 runtime
- Network access required by the test
- Permission to send ICMP through the host firewall and network path

## 11.5 Language version

The project may use an SDK-style project while targeting `net48`.

Avoid confusing C# language-version support with runtime API support. A modern compiler can compile newer language constructs for .NET Framework 4.8, but the application must still use APIs present in the .NET Framework 4.8 reference assemblies.

A conservative option is:

```xml
<LangVersion>latest</LangVersion>
```

while enforcing API compatibility through the target framework.

If the internal development environment prefers strict compatibility, use a fixed version such as C# 7.3 or a tested later compiler version. This is an implementation-policy choice, not a networking requirement.

---

# 12. Official Microsoft Documentation

The following references should be treated as primary technical sources.

## 12.1 ICMP and network information

- `System.Net.NetworkInformation` namespace  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation?view=netframework-4.8.1

- `Ping` class  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ping?view=netframework-4.8.1

- `Ping.SendPingAsync`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ping.sendpingasync?view=netframework-4.8.1

- `PingOptions`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.pingoptions?view=netframework-4.8.1

- `PingReply`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.pingreply?view=netframework-4.8.1

- `IPStatus`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ipstatus?view=netframework-4.8.1

- `PingException`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.pingexception?view=netframework-4.8.1

## 12.2 Local interface and gateway context

- `NetworkInterface`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.networkinterface?view=netframework-4.8.1

- `IPInterfaceProperties`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ipinterfaceproperties?view=netframework-4.8.1

- `GatewayIPAddressInformation`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.gatewayipaddressinformation?view=netframework-4.8.1

## 12.3 DNS

- `Dns`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.dns?view=netframework-4.8.1

## 12.4 TCP and sockets

- `TcpClient`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.tcpclient?view=netframework-4.8.1

- `TcpClient.ConnectAsync`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.tcpclient.connectasync?view=netframework-4.8.1

- `Socket`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socket?view=netframework-4.8.1

- `Socket.ConnectAsync`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socket.connectasync?view=netframework-4.8.1

- `SocketException`  
  https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socketexception?view=netframework-4.8.1

## 12.5 Task coordination

- `System.Threading.Tasks`  
  https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks?view=netframework-4.8.1

- `Task.WhenAll`  
  https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.whenall?view=netframework-4.8.1

- `Task.WhenAny`  
  https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.whenany?view=netframework-4.8.1

## 12.6 .NET Framework installation and lifecycle

- .NET Framework system requirements  
  https://learn.microsoft.com/en-us/dotnet/framework/get-started/system-requirements

- .NET Framework versions and dependencies  
  https://learn.microsoft.com/en-us/dotnet/framework/migration-guide/versions-and-dependencies

- Determine installed .NET Framework version  
  https://learn.microsoft.com/en-us/dotnet/framework/migration-guide/how-to-determine-which-versions-are-installed

- .NET Framework lifecycle  
  https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-framework

- .NET Framework lifecycle FAQ  
  https://learn.microsoft.com/en-us/lifecycle/faq/dotnet-framework

## 12.7 Windows command references

- Windows `tracert`  
  https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/tracert

- Windows `pathping`  
  https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/pathping

- Windows `ping`  
  https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/ping

- Windows `pktmon`  
  https://learn.microsoft.com/en-us/windows-server/networking/technologies/pktmon/pktmon

## 12.8 Broader networking references

- RFC 1812, Requirements for IPv4 Routers  
  https://www.rfc-editor.org/rfc/rfc1812

- RFC 4443, ICMPv6  
  https://www.rfc-editor.org/rfc/rfc4443

- Paris traceroute research  
  https://paris-traceroute.net/

These sources support the interpretation that routers may rate-limit or deprioritize ICMP error generation and that classic traceroute can be affected by load balancing.

---

# 13. Critical .NET API Constraint

A single `Ping` instance must not be used for overlapping asynchronous operations.

The engine must use:

- One `Ping` instance per active probe, or
- A safe pool where each instance is checked out for only one operation at a time

Do not do this:

```csharp
var ping = new Ping();

Task<PingReply> a = ping.SendPingAsync(...);
Task<PingReply> b = ping.SendPingAsync(...);
```

That can produce `InvalidOperationException`.

The PingTracer reference implementation uses a `PingInstancePool`, which is a valid pattern if:

- Checkout is thread-safe.
- One instance is used by only one active operation.
- Every instance is returned in a `finally` block.
- Faulted or disposed instances are not returned to the pool.
- Pool growth is bounded or monitored.

For a lean first implementation, creating and disposing one `Ping` per probe may be simpler and sufficiently efficient. Pooling can be added after measurement if object creation is materially significant.

---

# 14. Open-Source Research Summary

Several open-source projects were reviewed conceptually.

## 14.1 PingTracer

Reference repository:

```text
https://github.com/bp2008/pingtracer
```

User fork:

```text
https://github.com/ExactDoug/pingtracer
```

Why it matters:

- C#
- Uses .NET ICMP APIs
- Contains asynchronous TTL fan-out
- Uses `Task.WhenAll`
- Uses TTL-specific `PingOptions`
- Pools `Ping` instances
- Has continuous route-monitor concepts
- Has direct ping monitoring
- Handles discovered hops and route changes

Why it is not directly usable as the final tool:

- GUI application
- Windows Forms
- Current fork targets `net10.0-windows`
- Starts a local web server
- Includes a Vite/npm web frontend
- Includes persistent data and graphing concerns
- Uses application settings and saved configurations
- Does not expose the required finite headless CLI contract
- Current command-line switches automate GUI behavior rather than return a finite structured diagnostic

## 14.2 NETworkManager

Repository:

```text
https://github.com/BornToBeRoot/NETworkManager
```

Strengths:

- Large C# Windows networking project
- Mature user base
- Many releases
- Broad diagnostic feature set
- Good reference for error handling and packaging

Limitations:

- Much larger than required
- Different architecture
- GPL licensing considerations
- Not the best direct extraction source

## 14.3 OpenTrace

Repository:

```text
https://github.com/Archeb/opentrace
```

Strengths:

- Popular modern traceroute/MTR-style interface
- Useful feature-design reference

Limitations:

- Delegates probing to NextTrace
- Not a standalone embedded C# engine
- Includes broader application concerns

## 14.4 Other small C# traceroute projects

Smaller projects can provide examples but generally have weaker maintenance, lower test coverage, obsolete targets, or architectures that do not match the asynchronous RMM use case.

## 14.5 Conclusion

PingTracer is the strongest code reference for the asynchronous ICMP/TTL mechanism. It should be used as:

- A design reference
- A source of selected MIT-licensed implementation patterns
- A source of edge-case ideas

It should not be invoked as the final command-line engine.

---

# 15. Detailed Review of the `ExactDoug/pingtracer` Fork

## 15.1 Current application project

The observed project file showed:

```xml
<OutputType>WinExe</OutputType>
<TargetFramework>net10.0-windows</TargetFramework>
<UseWindowsForms>true</UseWindowsForms>
```

It also included:

- `BPUtil` project reference
- Bundled `SmartPing.dll`
- `Newtonsoft.Json`
- Post-build npm/Vite execution
- Web frontend asset deployment

This is not an appropriate deployment shape for a lean RMM tool.

## 15.2 Current startup path

The observed `Program.cs`:

- Initializes application data
- Loads settings
- Starts a loopback web server
- Enables WinForms
- Runs `MainForm`
- Stops the web server on application exit

This confirms that the application executable is GUI-centric.

## 15.3 `PingSession`

The current code includes a useful service layer documented as decoupled from the UI.

Observed responsibilities include:

- Host resolution
- IPv4 preference
- Trace versus direct-ping selection
- Monitor creation
- Session tracking
- Ping success/failure counts
- Hop discovery and deactivation
- Route change events
- Unresponsive hop events
- Disk writer integration
- Retention pruning
- Continuous monitoring lifecycle

This is useful architecture, but `PingSession` carries more application state than a finite CLI requires.

## 15.4 `RouteTracerMethodD`

Observed file:

```text
PingTest/PingTest/TraceRoute/RouteTracerMethodD.cs
```

Important behavior:

```csharp
for (byte ttl = 1; ttl <= maxHops; ttl++)
{
    tasks[taskCount++] = PingAsync(...);
}

return Task.WhenAll(tasks);
```

Each probe:

- Creates `PingOptions(ttl, true)`
- Obtains a `Ping`
- Captures send time
- Calls `SendPingAsync`
- Treats `Success` and `TtlExpired` as useful
- Emits a result callback
- Returns the `Ping` in a `finally` block

This is closely aligned with the required quick discovery algorithm.

## 15.5 Useful recent concepts in the fork

The observed head commit included work around:

- Unresponsive hop events
- Destination hop changes
- Route changes
- Continuous route monitoring
- Handling replies that belong to a different responder series
- Preventing in-flight records from being rendered as permanent timeouts
- Web interface delivery

The route-change and unresponsive-hop concepts are useful. The web-interface and graph-rendering changes are outside the scope of RMM-Traceroute.

## 15.6 Documentation mismatch

The README states that traceroute is not optimized for speed and may stop after consecutive failures. The source now contains a more advanced asynchronous route tracer and continuous route-monitor logic.

Treat source code and tests as more current than README text where they conflict.

---

# 16. New Repository Strategy

Create a new repository rather than refactoring the GUI fork in place.

Recommended approach:

```text
ExactDoug/pingtracer
    reference fork only

ExactDoug/RMM-Traceroute
    new lean product repository
```

Benefits:

- Clean history
- Clear product identity
- No GUI/frontend build baggage
- Easier licensing attribution
- Easier automated tests
- Easier release packaging
- Easier RMM-specific documentation
- No ambiguity between upstream GUI use and headless utility use

The new repository can include links back to PingTracer and a `THIRD_PARTY_NOTICES.md`.

---

# 17. Proposed Solution Structure

Recommended initial structure:

```text
RMM-Traceroute/
├─ README.md
├─ LICENSE
├─ THIRD_PARTY_NOTICES.md
├─ CHANGELOG.md
├─ Directory.Build.props
├─ RMM-Traceroute.sln
├─ docs/
│  ├─ architecture.md
│  ├─ interpretation.md
│  ├─ rmm-integration.md
│  └─ json-schema.md
├─ src/
│  ├─ RmmTraceroute.Core/
│  │  ├─ RmmTraceroute.Core.csproj
│  │  ├─ Discovery/
│  │  ├─ Analysis/
│  │  ├─ Probing/
│  │  ├─ Statistics/
│  │  ├─ Interpretation/
│  │  ├─ Networking/
│  │  └─ Models/
│  └─ RmmTraceroute.Cli/
│     ├─ RmmTraceroute.Cli.csproj
│     ├─ Program.cs
│     ├─ Arguments/
│     ├─ Output/
│     └─ ExitCodes.cs
├─ tests/
│  ├─ RmmTraceroute.Core.Tests/
│  └─ RmmTraceroute.Cli.Tests/
├─ packaging/
│  ├─ datto-rmm/
│  │  ├─ Invoke-RmmTraceroute.ps1
│  │  └─ README.md
│  └─ release/
└─ .github/
   └─ workflows/
      ├─ build.yml
      ├─ test.yml
      └─ release.yml
```

## 17.1 Leaner alternative

If the team decides two production assemblies are unnecessary, keep one CLI project with internal folders and a separate test project.

However, a distinct core library is recommended because it:

- Separates algorithms from console concerns.
- Enables tests without spawning processes.
- Supports future PowerShell or service wrappers.
- Provides a clean extraction boundary.

---

# 18. Proposed Core Interfaces

## 18.1 Route discovery

```csharp
public interface IRouteDiscoveryService
{
    Task<RouteDiscoveryResult> DiscoverAsync(
        IPAddress destination,
        RouteDiscoveryOptions options,
        CancellationToken cancellationToken);
}
```

.NET Framework 4.8 can use `CancellationToken` in application-level APIs even where the underlying `Ping.SendPingAsync` overload does not accept it directly.

## 18.2 Path analysis

```csharp
public interface IPathAnalysisService
{
    Task<PathAnalysisResult> AnalyzeAsync(
        IPAddress destination,
        RouteDiscoveryResult route,
        PathAnalysisOptions options,
        CancellationToken cancellationToken);
}
```

## 18.3 Destination probe

```csharp
public interface IDestinationProbeService
{
    Task<ProbeSeriesResult> ProbeAsync(
        IPAddress destination,
        DestinationProbeOptions options,
        CancellationToken cancellationToken);
}
```

## 18.4 TCP probe

```csharp
public interface ITcpProbeService
{
    Task<TcpProbeSeriesResult> ProbeAsync(
        IPAddress destination,
        int port,
        TcpProbeOptions options,
        CancellationToken cancellationToken);
}
```

## 18.5 Interpretation

```csharp
public interface IPathInterpreter
{
    PathInterpretation Interpret(PathAnalysisResult result);
}
```

---

# 19. Proposed Models

## 19.1 Probe result

```csharp
public sealed class ProbeResult
{
    public int Ttl { get; set; }
    public int Sequence { get; set; }
    public IPAddress Destination { get; set; }
    public IPAddress Responder { get; set; }
    public IPStatus Status { get; set; }
    public long? RoundTripTimeMs { get; set; }
    public DateTime SentUtc { get; set; }
    public DateTime CompletedUtc { get; set; }
    public string ErrorType { get; set; }
    public string ErrorMessage { get; set; }
}
```

Do not serialize raw exception objects.

## 19.2 Hop discovery result

```csharp
public sealed class HopDiscoveryResult
{
    public int Ttl { get; set; }
    public List<ProbeResult> Probes { get; set; }
    public List<IPAddress> Responders { get; set; }
    public bool DestinationReached { get; set; }
}
```

## 19.3 Route discovery result

```csharp
public sealed class RouteDiscoveryResult
{
    public string RequestedTarget { get; set; }
    public IPAddress DestinationAddress { get; set; }
    public AddressFamily AddressFamily { get; set; }
    public bool DestinationReached { get; set; }
    public int? DestinationTtl { get; set; }
    public int MaximumTtlTested { get; set; }
    public TimeSpan Elapsed { get; set; }
    public List<HopDiscoveryResult> Hops { get; set; }
    public List<string> Warnings { get; set; }
}
```

## 19.4 Statistical summary

```csharp
public sealed class ProbeStatistics
{
    public int Sent { get; set; }
    public int Responses { get; set; }
    public double ResponsePercent { get; set; }
    public double LossPercent { get; set; }
    public double? MinimumRttMs { get; set; }
    public double? MaximumRttMs { get; set; }
    public double? MeanRttMs { get; set; }
    public double? MedianRttMs { get; set; }
    public double? StandardDeviationMs { get; set; }
    public double? P95RttMs { get; set; }
    public double? P99RttMs { get; set; }
}
```

## 19.5 Hop analysis

```csharp
public sealed class HopAnalysisResult
{
    public int Ttl { get; set; }
    public List<IPAddress> Responders { get; set; }
    public ProbeStatistics Statistics { get; set; }
    public List<ProbeResult> Probes { get; set; }
    public bool IsDestination { get; set; }
    public bool MultipleRespondersObserved { get; set; }
}
```

## 19.6 Interpretation finding

```csharp
public sealed class DiagnosticFinding
{
    public string Code { get; set; }
    public string Severity { get; set; }
    public string Summary { get; set; }
    public string Explanation { get; set; }
    public List<int> RelatedTtls { get; set; }
}
```

Use stable codes such as:

```text
DESTINATION_REACHED
DESTINATION_NOT_REACHED
INTERMEDIATE_ICMP_SUPPRESSION
PERSISTENT_DOWNSTREAM_LOSS
PERSISTENT_DOWNSTREAM_LATENCY
MULTIPLE_RESPONDERS
ROUTE_CHANGED
DESTINATION_ICMP_FILTERED_TCP_SUCCEEDED
TCP_SERVICE_FAILED
DNS_FAILED
LOCAL_NETWORK_ERROR
```

---

# 20. Quick Discovery Algorithm

## 20.1 Inputs

Recommended defaults:

```text
Maximum TTL:                 30
Probes per TTL:               1
Per-probe timeout:         1200 ms
Dispatch spacing:            50 ms
Payload size:                32 bytes
Resolve reverse names:       false
Prefer IPv4:                 true or automatic policy
Global deadline:          configurable
```

## 20.2 Process

1. Validate target.
2. If target is an IP literal, use it directly.
3. If target is a hostname:
   - Resolve once.
   - Select one address according to IP-family policy.
   - Record all returned candidates in JSON if useful.
4. Determine local route context where practical.
5. Allocate probe tasks for TTL 1 through maximum TTL.
6. Dispatch each probe with the configured spacing.
7. Use one `Ping` instance per active operation.
8. Catch expected exceptions inside each task.
9. Return a structured failure result rather than faulting the entire batch.
10. Await all dispatched probes or the global deadline.
11. Sort results by TTL.
12. Determine the lowest TTL that reached the selected destination.
13. Mark higher-TTL destination responses as post-destination responses.
14. Preserve silent TTL positions as explicit timeout records.
15. Optionally perform a short normal destination-ping series.
16. Produce text and JSON output.
17. Exit with a deterministic code.

## 20.3 Why small dispatch spacing is recommended

Sending TTL 1 through TTL 30 in one immediate burst is not inherently large, but a small stagger:

- Reduces burstiness
- Makes send-time ordering easier to inspect
- Reduces the chance of triggering local or network ICMP policing
- Preserves fast completion

Recommended configurable range:

```text
25 ms to 100 ms
```

A default around 50 ms is reasonable.

## 20.4 Destination TTL determination

Pseudo-code:

```csharp
int? destinationTtl = results
    .Where(r =>
        r.Status == IPStatus.Success &&
        r.Responder != null &&
        r.Responder.Equals(destination))
    .Select(r => (int?)r.Ttl)
    .Min();
```

Consider IPv6 and cases where the returned address representation needs normalized comparison.

---

# 21. Extended Analysis Algorithm

## 21.1 Inputs

Suggested defaults:

```text
Samples per TTL:             20
Per-probe timeout:         1500 ms
Inter-probe interval:       250 ms
Concurrent TTL workers:       4
Destination samples:         50
Destination interval:       250 ms
Repeat discovery at end:    true
TCP service probes:         optional
```

## 21.2 Process

1. Run quick discovery.
2. Determine apparent destination TTL.
3. If destination TTL is known:
   - Analyze TTL 1 through destination TTL.
4. If destination TTL is unknown:
   - Analyze visible range up to configured ceiling.
5. Start independent destination ICMP sampling.
6. Process TTLs with bounded concurrency.
7. For each TTL:
   - Send repeated probes to the final destination with that TTL.
   - Record every responder.
   - Record timeouts and statuses.
8. Optionally run repeated TCP probes concurrently.
9. Repeat route discovery near the end.
10. Compare starting and ending routes.
11. Calculate per-TTL and destination statistics.
12. Apply interpretation rules.
13. Return complete structured output.

## 21.3 Bounded concurrency

Do not launch all repeated probes for all TTLs simultaneously.

Reasons:

- Avoid creating hundreds of active ICMP operations.
- Reduce burst-induced rate limiting.
- Reduce local resource pressure.
- Preserve temporal meaning.
- Simplify cancellation.
- Produce results that more closely represent a sustained test.

Possible implementation:

- Semaphore with configurable maximum concurrency.
- Worker queue by TTL.
- One TTL series per worker.
- Separate destination probe task.

.NET Framework 4.8 supports `SemaphoreSlim`.

## 21.4 Temporal consistency

To compare hops meaningfully, avoid measuring TTL 1 for a long interval and TTL 20 much later under completely different network conditions.

Two viable patterns:

### Pattern A: TTL-series workers

Several TTLs are measured concurrently until complete.

### Pattern B: Cycle-based probing

For each cycle:

1. Probe each TTL once.
2. Wait configured interval.
3. Repeat for N cycles.

Cycle-based probing gives stronger temporal alignment and may be preferable for a path-quality report.

A recommended implementation is cycle-based with bounded dispatch:

```text
Cycle 1: TTL 1..N
Cycle 2: TTL 1..N
...
Cycle M: TTL 1..N
```

This also makes route changes and responder variability easier to observe.

---

# 22. Destination Ping Series

The destination series should be independent and continuous during analysis.

Recommended metrics:

- Sent
- Received
- Loss percentage
- Minimum RTT
- Mean RTT
- Median RTT
- Maximum RTT
- Standard deviation
- P95
- P99
- Consecutive loss bursts
- Longest loss burst
- Longest latency spike sequence

A destination response may fail because:

- Destination filters ICMP
- Network drops ICMP
- Host is down
- Local firewall blocks responses
- Route is unavailable
- Address family is wrong

Do not infer service failure solely from ICMP failure if a TCP test succeeds.

---

# 23. TCP Service Testing

## 23.1 Purpose

Test the actual application path instead of relying only on ICMP.

## 23.2 .NET Framework 4.8 approach

Use `TcpClient.ConnectAsync` or `Socket.ConnectAsync`.

Because direct cancellation-token overloads may not be available, implement timeout control using `Task.WhenAny`.

Conceptual pattern:

```csharp
using (var client = new TcpClient(addressFamily))
{
    Task connectTask = client.ConnectAsync(destination, port);
    Task timeoutTask = Task.Delay(timeoutMs, cancellationToken);

    Task completed = await Task.WhenAny(connectTask, timeoutTask);

    if (completed != connectTask)
    {
        client.Close();
        return TcpProbeResult.Timeout(...);
    }

    await connectTask;
    return TcpProbeResult.Success(...);
}
```

Account for races where closing the client causes `ObjectDisposedException` or `SocketException` in the connect task.

## 23.3 Metrics

- Port
- Attempts
- Successful connections
- Connection-refused count
- Timeout count
- Other socket-error count
- Minimum connect time
- Mean connect time
- Median connect time
- Maximum connect time
- P95
- Socket error codes

## 23.4 Interpretation

Examples:

- ICMP failed, TCP 443 succeeded:
  likely ICMP filtering; HTTPS path is reachable.
- ICMP succeeded, TCP 443 refused:
  network path works; service is closed or rejecting.
- ICMP succeeded, TCP 443 timed out:
  firewall, service, or path issue affecting TCP.
- Both fail:
  broad reachability issue, but local filtering must still be considered.

---

# 24. DNS Handling

## 24.1 Resolve once

Resolve the hostname once at the beginning.

Do not repeatedly call DNS during each probe.

Reasons:

- DNS load balancing could select different addresses.
- Results would no longer describe one path.
- Resolution latency would pollute network measurements.
- Failures would be harder to interpret.

## 24.2 Address-family policy

Suggested options:

```text
--ipv4
--ipv6
--auto
```

Possible default policy:

1. If literal IP, use its family.
2. If `--ipv4`, select first IPv4 result.
3. If `--ipv6`, select first IPv6 result.
4. If `--auto`, use system preference or explicit documented policy.

Do not silently switch addresses during a run.

## 24.3 Report

Report:

- Requested hostname
- Selected IP
- Selected address family
- Other resolved candidates
- DNS resolution elapsed time
- DNS failure details

---

# 25. Local Network Context

Useful output includes:

- Hostname
- Selected source address
- Interface name
- Interface type
- Interface operational status
- Configured link speed
- Default gateway
- DNS servers
- Address family

`NetworkInterface` and `IPInterfaceProperties` can enumerate configuration, but they do not always prove the exact route Windows selected for the destination.

For exact source-route selection, consider:

- Connecting a UDP socket to the destination and inspecting the selected local endpoint
- Windows IP Helper API such as `GetBestRoute2`
- `GetBestInterfaceEx`

A lean first version can report best-effort interface context, with exact route-selection APIs added if needed.

---

# 26. Statistics

## 26.1 RTT inclusion

Include RTT only for successful or TTL-expired responses with a meaningful RTT.

Timeouts should not be assigned an artificial high RTT for averages.

## 26.2 Median

Sort observed RTTs and calculate standard median.

## 26.3 Percentiles

Document percentile method. A simple nearest-rank or interpolated method is acceptable if stable and tested.

## 26.4 Standard deviation

Use sample or population standard deviation consistently. Document the choice.

For descriptive probe-series reporting, population standard deviation is reasonable because the report describes the observed sample set rather than estimating a broader population. Either choice is acceptable if explicit.

## 26.5 Jitter

Avoid an ambiguous generic “jitter” value.

Possible definitions:

- Standard deviation of RTT
- Mean absolute difference between consecutive RTTs
- RFC-style smoothed jitter

For a first version, report:

```text
RTT standard deviation
Mean consecutive RTT delta
```

Label them clearly.

## 26.6 Loss burst analysis

Track:

- Longest consecutive timeout run
- Number of loss bursts
- Average loss-burst length

This can expose intermittent problems hidden by total loss percentage.

---

# 27. Interpretation Engine

The interpretation layer should never overstate certainty.

## 27.1 Intermediate ICMP suppression

Condition:

- A TTL has high nonresponse or latency.
- Later TTLs respond substantially better.
- Destination responds normally.

Finding:

```text
Intermediate hop response behavior is consistent with ICMP rate limiting or control-plane deprioritization. No corresponding destination degradation was observed.
```

## 27.2 Persistent downstream loss

Condition:

- Loss begins at a TTL.
- Similar loss persists through multiple later TTLs.
- Destination loss is present.

Finding:

```text
End-to-end loss appears to begin near this path region. Traceroute cannot conclusively identify the exact router or link.
```

## 27.3 Isolated high latency

Condition:

- One TTL has high RTT.
- Later TTLs and destination return to normal.

Finding:

```text
The hop generated delayed ICMP responses, but the delay did not persist downstream. This is not evidence that transit traffic incurred the same latency.
```

## 27.4 Persistent latency increase

Condition:

- RTT baseline increases at a TTL.
- Later TTLs and destination remain elevated.

Finding:

```text
A persistent RTT increase begins near this path region. Because RTT includes the return path, the exact one-way segment cannot be identified.
```

## 27.5 Silent hop

Condition:

- No response from a TTL.
- Later TTLs respond.

Finding:

```text
The hop forwards traffic but does not expose itself reliably through TTL-expired ICMP responses.
```

## 27.6 Multiple responders

Condition:

- One TTL returns multiple IP addresses across probes.

Finding:

```text
Multiple responders were observed at this TTL, consistent with ECMP, load balancing, or route variation. Do not assume a single fixed hop-to-hop adjacency.
```

## 27.7 Destination ICMP filtering

Condition:

- No successful destination ICMP.
- TCP service succeeds.
- Intermediate TTL responses may still be visible.

Finding:

```text
The destination or perimeter likely filters ICMP Echo while the tested TCP service remains reachable.
```

## 27.8 Route change

Condition:

- Beginning and ending route snapshots differ.

Finding:

```text
The observed path changed during the test. Per-hop comparisons may combine different routes.
```

---

# 28. CLI Design

## 28.1 Command form

Recommended:

```text
rmm-traceroute.exe <command> <target> [options]
```

Commands:

```text
trace
analyze
ping
tcp
version
help
```

The first release can implement only `trace` and `analyze`.

## 28.2 Quick trace examples

```text
rmm-traceroute.exe trace example.com
rmm-traceroute.exe trace 8.8.8.8 --max-hops 30
rmm-traceroute.exe trace example.com --timeout-ms 1200 --spacing-ms 50
rmm-traceroute.exe trace example.com --ipv4 --json
rmm-traceroute.exe trace example.com --ipv6 --output result.json
```

## 28.3 Analysis examples

```text
rmm-traceroute.exe analyze example.com
rmm-traceroute.exe analyze example.com --samples 20
rmm-traceroute.exe analyze example.com --samples 50 --interval-ms 250
rmm-traceroute.exe analyze example.com --tcp-port 443
rmm-traceroute.exe analyze example.com --tcp-port 443 --json
```

## 28.4 Recommended options

```text
--max-hops <n>
--timeout-ms <n>
--spacing-ms <n>
--samples <n>
--interval-ms <n>
--concurrency <n>
--payload-bytes <n>
--ipv4
--ipv6
--auto-family
--tcp-port <n>
--tcp-attempts <n>
--tcp-timeout-ms <n>
--resolve-hop-names
--no-resolve-hop-names
--json
--text
--output <path>
--quiet
--verbose
--global-timeout-seconds <n>
--no-interpretation
--include-raw-probes
```

## 28.5 Argument parser

For a lean no-dependency build, implement a small internal parser.

A third-party parser is not necessary unless complexity grows materially.

Requirements:

- Reject unknown options.
- Validate ranges.
- Do not silently coerce invalid values.
- Provide concise help.
- Avoid interactive prompts.
- Never wait for user input.

---

# 29. Text Output

Example quick output:

```text
RMM-Traceroute 0.1.0
Target: example.com
Selected address: 93.184.216.34 (IPv4)
Mode: Quick trace
Max TTL: 30
Probe timeout: 1200 ms
Dispatch spacing: 50 ms

Hop  Responder            RTT       Status
1    192.168.1.1          1 ms      TTL expired
2    10.0.0.1             8 ms      TTL expired
3    *                     --        Timed out
4    198.51.100.10        14 ms      TTL expired
5    203.0.113.8          20 ms      TTL expired
6    93.184.216.34        24 ms      Destination reached

Destination reached at TTL 6.
Route discovery elapsed: 2.01 seconds.

Destination sample:
Sent 10, received 10, loss 0.0%
RTT min/avg/median/max: 22/24/24/28 ms
```

Example analysis output:

```text
Path analysis summary

TTL  Responders            Sent  Resp  Loss    Min   Avg   Med   P95   Max
1    192.168.1.1             20    20   0.0%     1     1     1     2     3
2    10.0.0.1                20    19   5.0%     7     9     9    13    15
3    *                       20     0 100.0%     -     -     -     -     -
4    198.51.100.10           20     7  65.0%    13    18    17    28    31
5    203.0.113.8             20    20   0.0%    18    21    21    26    27
6    93.184.216.34           20    20   0.0%    22    24    24    29    31

Interpretation:
- TTL 3 did not return ICMP responses, but later hops and the destination responded normally.
- TTL 4 showed low ICMP response rate, but no corresponding destination loss was observed.
- No evidence of end-to-end packet loss was observed during the sample.
```

---

# 30. JSON Output

## 30.1 Requirements

JSON should:

- Be stable across patch releases where practical.
- Include a schema version.
- Use ISO 8601 UTC timestamps.
- Use numeric milliseconds.
- Preserve raw statuses.
- Preserve multiple responders.
- Include raw probes only when requested, to control output size.
- Separate measurements from interpretation.

## 30.2 Example top-level shape

```json
{
  "schemaVersion": "1.0",
  "toolVersion": "0.1.0",
  "mode": "analysis",
  "startedUtc": "2026-07-29T19:00:00.000Z",
  "completedUtc": "2026-07-29T19:00:12.500Z",
  "requestedTarget": "example.com",
  "destination": {
    "address": "93.184.216.34",
    "addressFamily": "IPv4",
    "destinationReached": true,
    "destinationTtl": 6
  },
  "routeDiscovery": {},
  "hopAnalysis": [],
  "destinationAnalysis": {},
  "tcpAnalysis": {},
  "localContext": {},
  "findings": [],
  "warnings": [],
  "exitCode": 0
}
```

## 30.3 Serialization

For .NET Framework 4.8:

- `System.Text.Json` is not built into the framework runtime.
- Adding it introduces package dependencies and compatibility considerations.
- `DataContractJsonSerializer` is built in but less ergonomic.
- `JavaScriptSerializer` is available through `System.Web.Extensions`.
- `Newtonsoft.Json` is mature but introduces an external DLL.

A key implementation decision is required.

Recommended lean options:

### Option A: Internal JSON writer

Implement a small correct JSON writer for the known output model.

Pros:
- No external dependency
- Single runtime dependency set
- Full control

Cons:
- Must handle escaping and numeric/null formatting correctly
- More maintenance risk

### Option B: Newtonsoft.Json

Pros:
- Mature and reliable
- Straightforward
- Familiar

Cons:
- Additional DLL or package
- Larger deployment
- Supply-chain/version management

### Option C: DataContractJsonSerializer

Pros:
- Framework-native
- No external dependency

Cons:
- More attribute/configuration work
- Less convenient output shaping

For correctness, `Newtonsoft.Json` may be acceptable despite the preference for zero dependencies. If operational packaging requires one executable and no DLLs, use a framework-native serializer or embed/merge deliberately.

Do not hand-roll JSON casually. If an internal writer is chosen, test escaping, Unicode, control characters, nulls, floating point, and nested collections thoroughly.

---

# 31. Exit Codes

Recommended initial exit codes:

```text
0   Diagnostic completed; destination reached or requested test succeeded
1   Diagnostic completed; destination not reached
2   Invalid arguments
3   DNS resolution failed
4   No usable destination address for requested family
5   Global timeout
6   Local ICMP execution failure
7   TCP service test failed
8   Partial diagnostic completed with internal warnings
9   Unexpected internal error
10  Required .NET Framework/runtime prerequisite missing
```

Consider whether a TCP failure should make the whole process nonzero only when TCP testing was explicitly requested.

Document exit-code semantics clearly for RMM use.

---

# 32. Cancellation and Deadlines

## 32.1 Per-probe timeout

Use the integer timeout supplied to `SendPingAsync`.

## 32.2 Global timeout

Use a global `CancellationTokenSource` and `Task.WhenAny`.

Because the underlying .NET Framework `Ping` task may not accept a cancellation token:

- Stop awaiting after the global deadline.
- Dispose outstanding `Ping` instances where safe.
- Mark unfinished probes as cancelled/global-timeout.
- Observe faulted tasks to avoid unobserved exceptions.
- Avoid process hangs during shutdown.

## 32.3 Ctrl+C

The CLI should handle `Console.CancelKeyPress`.

Behavior:

1. Set `e.Cancel = true`.
2. Cancel the application token.
3. Stop dispatching new probes.
4. Wait briefly for cleanup.
5. Emit partial results when feasible.
6. Exit with a documented cancellation code, possibly the global-timeout or a separate code.

## 32.4 RMM process termination

Assume an RMM agent may forcibly terminate the process. Do not rely on finalizers for critical output. Write final JSON atomically where practical:

1. Write temporary file.
2. Flush.
3. Rename to requested output path.

---

# 33. Exception Handling

Expected exceptions should become structured results.

Handle:

- `PingException`
- `SocketException`
- `ObjectDisposedException`
- `OperationCanceledException`
- `ArgumentException`
- `InvalidOperationException`
- `SecurityException` where relevant
- DNS-related exceptions

One probe failure must not fault the entire `Task.WhenAll`.

Conceptual pattern:

```csharp
private async Task<ProbeResult> ProbeAsync(...)
{
    try
    {
        // execute probe
    }
    catch (PingException ex)
    {
        return ProbeResult.FromPingException(...);
    }
    catch (SocketException ex)
    {
        return ProbeResult.FromSocketException(...);
    }
    catch (Exception ex)
    {
        return ProbeResult.FromUnexpectedException(...);
    }
}
```

Log unexpected exception type and message. Include stack traces only in verbose/debug output, not normal JSON unless explicitly requested.

---

# 34. Security Considerations

## 34.1 Input validation

Validate:

- Hostname length
- IP literals
- Port range
- Maximum hops
- Probe counts
- Timeouts
- File paths
- Output file overwrite policy

Do not invoke a shell with target text.

Use managed APIs directly. This avoids command injection.

## 34.2 DNS names

Treat DNS names as data. Do not concatenate them into command lines.

## 34.3 Output paths

Avoid unsafe overwrite behavior. Consider:

```text
--force
```

for replacing existing files.

## 34.4 RMM execution context

Datto RMM components often run as LocalSystem.

Implications:

- Different DNS suffix/search behavior may apply.
- Proxy settings are irrelevant to ICMP but may affect release downloading.
- User-profile paths differ.
- Do not assume an interactive desktop.
- Do not write to a normal user’s AppData.
- Use `%ProgramData%`, `%TEMP%`, or explicit component paths.
- Reverse-DNS behavior may differ from an interactive user.

## 34.5 Download verification

The RMM wrapper should verify SHA-256 for release assets.

Potential future signing:

- Authenticode-sign the executable.
- Publish checksums.
- Publish release provenance.
- Use GitHub Actions protected release workflow.

---

# 35. Performance and Rate-Limiting Considerations

## 35.1 Probe volume

Quick mode example:

```text
30 TTLs × 1 probe = 30 ICMP probes
10 destination probes = 10 ICMP probes
Total = approximately 40 probes
```

This is modest.

Extended mode example:

```text
20 TTLs × 20 probes = 400 TTL-limited probes
50 destination probes = 50 ICMP probes
Optional 20 TCP probes
```

This should be paced.

## 35.2 User warnings

If the user requests aggressive values, warn or require an override.

Potential soft limits:

```text
Max TTL: 64 by default, hard maximum 255
Samples per TTL: default 20
Concurrency: default 4
Minimum spacing: default floor 10 or 25 ms
```

Do not silently clamp without reporting it.

## 35.3 ICMP policing

Very rapid probing can create misleading loss because routers may rate-limit responses.

The output should report the configured pace and warn when aggressive settings may reduce measurement fidelity.

---

# 36. IPv4 and IPv6

The engine should treat IPv4 and IPv6 explicitly.

## 36.1 Shared concepts

Both use hop limits/TTL-style behavior, but statuses and network policies may differ.

## 36.2 Do-not-fragment

`PingOptions.DontFragment` is an IPv4-oriented behavior. Verify exact behavior and avoid assuming it is meaningful for IPv6.

For route discovery, fragmentation control is not central. A conservative default may be:

```text
DontFragment = false
```

unless a separate MTU mode is being used.

The PingTracer reference uses `true`. The new tool should evaluate this deliberately rather than inherit it without testing.

## 36.3 Address comparison

Normalize IPv6 address scope and representation. Link-local addresses may include scope IDs.

## 36.4 ICMPv6 permissions

Test on supported Windows versions. Host firewall and network policies can affect results.

---

# 37. Reverse DNS

Reverse DNS should be disabled during time-sensitive probing.

Optional behavior:

1. Complete all measurements.
2. Collect unique responder addresses.
3. Resolve names afterward with bounded concurrency and timeout.
4. Store names as supplemental metadata.
5. Never replace or hide the IP address.

Recommended default:

```text
--no-resolve-hop-names
```

Reverse DNS can be enabled for technician readability.

---

# 38. Route Variability and ECMP

Classic traceroute can show different responders at the same TTL because:

- ECMP
- Per-flow load balancing
- Per-packet load balancing
- Route changes
- Different ICMP return interfaces

Requirements:

- Store all responders observed per TTL.
- Store responder counts.
- Do not overwrite one responder with the latest.
- Flag multiple responders.
- Avoid presenting one sequence as the single guaranteed physical path.

A full Paris traceroute implementation is outside the first release because .NET `Ping` does not expose all packet fields required to hold every flow identifier constant.

The tool should be honest about this limitation.

---

# 39. Source Interface and Route Selection

The selected source address matters in multihomed systems.

Potential approaches:

## 39.1 UDP connect method

Create a UDP socket, connect it logically to the destination, and inspect the local endpoint selected by Windows.

This does not send application data merely by connecting a UDP socket, but verify behavior carefully.

## 39.2 IP Helper API

Use P/Invoke:

- `GetBestRoute2`
- `GetBestInterfaceEx`

This can provide stronger route-selection information.

## 39.3 First-release recommendation

Implement a small route-context service with:

1. Managed best-effort interface enumeration.
2. Optional UDP local-endpoint selection.
3. Add IP Helper API only if tests show managed inference is insufficient.

Report confidence:

```text
selectedSourceAddress
selectedInterface
routeContextMethod
```

---

# 40. RMM Integration Design

## 40.1 Datto RMM component variables

Suggested variables:

```text
Target
Mode
MaxHops
ProbeTimeoutMs
DispatchSpacingMs
SamplesPerHop
ProbeIntervalMs
Concurrency
AddressFamily
TcpPort
TcpAttempts
TcpTimeoutMs
ResolveHopNames
IncludeRawJson
OutputFormat
```

## 40.2 Wrapper responsibilities

The PowerShell wrapper should:

1. Validate component variables.
2. Determine architecture.
3. Download a pinned release asset or use a bundled asset.
4. Verify SHA-256.
5. Execute the CLI.
6. Capture stdout, stderr, and exit code.
7. Print human-readable output into the RMM job result.
8. Optionally save JSON to a known path.
9. Clean up temporary files.
10. Preserve the CLI exit code or map it deliberately to RMM status.

The wrapper should not reimplement traceroute logic.

## 40.3 Release asset format

Possible package:

```text
RMM-Traceroute-v0.1.0-win-x64.zip
├─ rmm-traceroute.exe
├─ RmmTraceroute.Core.dll
├─ LICENSE
├─ THIRD_PARTY_NOTICES.md
└─ SHA256SUMS.txt
```

If a single assembly is later preferred, restructure or use an approved merge method.

## 40.4 Offline environments

Provide a Datto component variant with the binary embedded or attached if release download is not allowed.

---

# 41. Testing Strategy

## 41.1 Unit tests

Test:

- Destination TTL selection
- Higher-TTL destination responses ignored for hop count
- Timeout conversion
- Multiple responders
- Percentile calculations
- Median calculations
- Loss percentages
- Standard deviation
- Loss bursts
- Interpretation rules
- JSON serialization
- Exit-code mapping
- CLI argument validation
- IPv4/IPv6 address handling

## 41.2 Fake probe abstraction

Do not unit-test by sending live network traffic.

Introduce:

```csharp
public interface IIcmpProbe
{
    Task<ProbeResult> SendAsync(
        IPAddress destination,
        int ttl,
        int timeoutMs,
        byte[] payload,
        CancellationToken cancellationToken);
}
```

Production implementation uses `Ping`.

Tests inject deterministic fake results.

## 41.3 Integration tests

Run against:

- Loopback
- Local gateway
- A stable public IP
- A hostname with IPv4 and IPv6
- A destination that blocks ICMP
- A TCP-open destination
- A TCP-closed destination
- A blackhole/nonresponsive address
- Multihomed Windows test host
- Windows 10
- Windows 11
- Windows Server 2016
- Windows Server 2019
- Windows Server 2022
- Windows Server 2025 where available

Do not make public Internet integration tests mandatory in CI. Mark them optional or environment-controlled.

## 41.4 Timeout tests

Ensure:

- One silent hop does not stall all results.
- Global timeout works.
- Ctrl+C works.
- Outstanding tasks are observed.
- Process exits without hanging.

## 41.5 Localization tests

Because the core uses managed APIs rather than parsing command text, locale sensitivity should be low.

Still test:

- Decimal formatting in text output
- JSON invariant culture
- Date/time UTC formatting

## 41.6 Load tests

Test aggressive values in a controlled lab to identify:

- Ping object churn
- Pool behavior
- Task count
- Memory growth
- Thread pool pressure
- Shutdown behavior
- Rate-limiting artifacts

---

# 42. Recommended Development Phases

## Phase 0: repository initialization

Deliverables:

- New public repository
- MIT license or selected license
- README
- Third-party notices
- Solution and projects
- CI build
- Basic version command

## Phase 1: minimal route discovery

Deliverables:

```text
rmm-traceroute.exe trace <target>
```

Features:

- DNS resolution
- IPv4
- TTL 1..30 asynchronous sweep
- Per-probe timeout
- Small dispatch spacing
- Destination TTL detection
- Text output
- Basic exit codes

Acceptance condition:

- A silent intermediate hop does not impose serial multi-second delay on every later TTL.

## Phase 2: JSON and robust lifecycle

Deliverables:

- JSON output
- Stable schema version
- Global timeout
- Ctrl+C
- Structured errors
- Atomic output file
- Unit tests

## Phase 3: destination statistics

Deliverables:

- Configurable normal destination probes
- Loss, min, mean, median, max
- Standard deviation
- P95
- Loss bursts

## Phase 4: extended per-TTL analysis

Deliverables:

- Repeated destination-directed TTL probes
- Bounded concurrency
- Multiple responders
- Per-TTL statistics
- Beginning/end route snapshots

## Phase 5: interpretation

Deliverables:

- ICMP suppression classification
- Persistent downstream loss classification
- Persistent latency classification
- Silent hop classification
- ECMP/multiple responder warning
- Route-change warning

## Phase 6: TCP service probe

Deliverables:

- Configurable port
- Repeated connect measurements
- Explicit timeout
- Socket-error classification
- Combined but separate ICMP/TCP interpretation

## Phase 7: RMM packaging

Deliverables:

- Datto RMM PowerShell wrapper
- Release ZIP
- SHA-256 verification
- Example component variables
- Job-output formatting
- Offline deployment option

## Phase 8: optional enhancements

Potential work:

- IPv6 hardening
- Exact Windows route selection through IP Helper API
- PMTU mode
- Optional `pktmon` capture mode
- CSV output
- JUnit-style output for automation
- Signed releases
- Long-duration monitor mode
- Comparison between two endpoints or scheduled samples

---

# 43. First Milestone Specification

The first milestone should be narrow.

## Command

```text
rmm-traceroute.exe trace example.com --json
```

## Required behavior

1. Runs without GUI.
2. Does not start a web server.
3. Does not require Node.js.
4. Does not require npm.
5. Does not require BPUtil.
6. Does not require SmartPing.dll unless a compelling reason is documented.
7. Targets .NET Framework 4.8.
8. Resolves target once.
9. Selects IPv4 by explicit or default policy.
10. Dispatches one probe per TTL from 1 to 30.
11. Uses asynchronous managed `Ping`.
12. Uses a safe `Ping` lifecycle.
13. Uses a 32-byte payload.
14. Uses configurable timeout.
15. Uses configurable dispatch spacing.
16. Returns all TTL positions, including timeouts.
17. Determines lowest destination TTL.
18. Emits console text.
19. Emits valid JSON.
20. Returns a documented exit code.
21. Has unit tests for destination-TTL determination and silent hops.

## Explicitly defer

- Continuous monitoring
- Persistence
- Graphs
- Web UI
- Reverse DNS
- TCP tests
- Complex interpretation
- Datto download wrapper

---

# 44. Source Extraction Guidance

Do not copy the entire PingTracer application.

## 44.1 Candidate concepts to adapt

From the fork:

- `RouteTracerMethodD`
- `TraceRouteHostResult`
- `PingBufferStatic`
- `PingInstancePool`
- Destination-hop tracking concepts
- Unresponsive-hop representation
- Route-snapshot comparison concepts
- Continuous route-monitor cycle ideas

## 44.2 Candidate concepts not to import initially

- `MainForm`
- `Program` startup
- Web server
- Frontend build
- Graph controls
- Saved configurations
- AppData logging
- Disk persistence
- Data-retention pruning
- GUI events
- Vite/npm assets
- BPUtil application framework
- Broad `Settings` object
- `PingSession` as a whole

## 44.3 Reimplementation versus copying

Preferred:

- Reimplement the small route-discovery core using the same public .NET APIs.
- Use PingTracer as a reference.
- Copy only portions that materially reduce risk or preserve tested edge-case behavior.
- Preserve required MIT attribution for copied or substantially adapted code.

This produces cleaner ownership and avoids carrying unnecessary architectural assumptions.

---

# 45. Licensing and Attribution

PingTracer is MIT-licensed.

If code is copied or substantially adapted:

- Preserve the upstream copyright and license notice.
- Add `THIRD_PARTY_NOTICES.md`.
- Identify the source repository and relevant files.
- Note that the new project is not affiliated with the upstream author unless that is actually true.

Recommended project license:

```text
MIT
```

unless the user selects another license.

Suggested notice structure:

```text
Portions of the asynchronous TTL-probing implementation were adapted from PingTracer:
https://github.com/bp2008/pingtracer

PingTracer copyright Brian Pearce.
Used under the MIT License.
```

Have internal legal review if the organization has a formal process.

---

# 46. CI/CD Recommendations

## 46.1 Build workflow

On pull request and push:

- Restore
- Build Release
- Run tests
- Upload test results
- Optionally run static analysis

## 46.2 Target environment

GitHub-hosted Windows runner with .NET Framework 4.8 developer support.

## 46.3 Release workflow

On version tag:

- Build Release
- Run tests
- Package ZIP
- Generate SHA-256
- Create GitHub release
- Upload artifacts
- Include changelog excerpt

## 46.4 Versioning

Use semantic versioning:

```text
0.1.0
0.2.0
1.0.0
```

Include assembly version and file version.

---

# 47. Observability and Logging

Normal output should remain concise.

Suggested levels:

```text
quiet
normal
verbose
debug
```

Normal output:

- Summary
- Route table
- Findings

Verbose output:

- Configuration
- DNS candidates
- Source interface details
- Per-cycle summaries

Debug output:

- Individual probe dispatch/completion
- Exception details
- Task lifecycle
- Pool statistics

Do not mix diagnostic logs into JSON stdout.

Possible policy:

- JSON goes to stdout.
- Logs go to stderr.
- Or JSON goes to a file while text goes to stdout.

Document behavior.

---

# 48. Open Decisions

The development team should resolve these early.

## 48.1 Serializer

Choose:

- Newtonsoft.Json
- DataContractJsonSerializer
- Internal tested writer
- Another reviewed net48-compatible serializer

## 48.2 Ping pooling

Choose:

- One `Ping` per probe, dispose afterward
- Safe bounded pool

Start simple unless profiling proves pooling necessary.

## 48.3 Discovery completion

Should quick mode wait for all TTLs or return early after the destination is reached?

Because probes are dispatched asynchronously, options include:

- Await all, bounded by short timeout
- Stop dispatching after destination is known, if dispatch is staged
- Cancel/ignore TTLs above destination

A practical first version can await all because each has a short timeout and the total remains bounded.

## 48.4 Default IP family

Choose and document:

- Prefer IPv4
- System order
- Happy Eyeballs-style selection
- Require explicit family in RMM use

Given Windows MSP environments, prefer IPv4 may be the least surprising initial default, with explicit IPv6 support.

## 48.5 Do-not-fragment

Determine whether `DontFragment` should default true or false.

Do not inherit the PingTracer choice without lab testing on IPv4 and IPv6.

## 48.6 Output package

Choose:

- EXE + core DLL
- Single EXE project
- Merged assembly

Prioritize maintainability first, packaging second.

## 48.7 Exact route-selection API

Decide whether first release needs `GetBestRoute2`, or whether managed best-effort context is sufficient.

---

# 49. Risks

## 49.1 False attribution

The largest analytical risk is blaming an intermediate router based on poor ICMP response behavior.

Mitigation:

- Conservative interpretation rules
- Destination-authoritative results
- Explicit warnings

## 49.2 Over-aggressive probing

High concurrency may trigger ICMP policing.

Mitigation:

- Safe defaults
- Bounded concurrency
- Dispatch pacing
- Warning for aggressive settings

## 49.3 Runtime availability

Some endpoints may not have .NET Framework 4.8.

Mitigation:

- Wrapper prerequisite check
- Clear error
- Optional installer policy outside the tool
- Inventory reporting

Registry detection reference:

```text
HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\Release
```

## 49.4 Host firewall

Windows Firewall or endpoint security may block ICMP.

Mitigation:

- Report local failure status where distinguishable
- Add TCP test
- Document limitations

## 49.5 ECMP ambiguity

Different probes may traverse different paths.

Mitigation:

- Multiple responder preservation
- Route variability warning
- Avoid singular physical-path claims

## 49.6 RMM output limits

Long raw JSON may exceed job-output limits.

Mitigation:

- Compact summary by default
- Raw probes optional
- Save full JSON to file
- Output-size controls

## 49.7 Third-party code drift

The reference fork may continue changing.

Mitigation:

- Record source commit for adapted code
- Copy selected code into new repo with attribution
- Do not depend on the fork at runtime

---

# 50. Acceptance Criteria for Version 1.0

A production-ready 1.0 should meet all of the following.

## Functional

- Headless
- .NET Framework 4.8
- IPv4 support
- IPv6 support
- Fast asynchronous route discovery
- Destination TTL detection
- Silent hop representation
- Extended path analysis
- Destination ICMP analysis
- TCP service testing
- Multiple responder handling
- Route change detection
- Text output
- JSON output
- Deterministic exit codes
- Global timeout
- Ctrl+C
- RMM wrapper

## Reliability

- No unobserved task exceptions
- No overlapping sends on one `Ping` instance
- No indefinite wait
- No GUI dependency
- No npm/Node dependency
- No command-output parsing for core measurements
- Tests for major interpretation rules
- Tests on representative Windows versions

## Analytical correctness

- Intermediate loss not labeled transit loss unless it persists downstream
- Isolated intermediate latency not labeled path latency
- Destination results clearly separated
- TCP and ICMP results clearly separated
- ECMP ambiguity disclosed
- Asymmetric-path limitation disclosed
- Exact faulty router not claimed without evidence

## Operational

- Public release artifacts
- Checksums
- License
- Third-party notices
- Datto component documentation
- Example commands
- JSON schema documentation
- Change log

---

# 51. Recommended Immediate Next Actions

1. Create the public repository:

   ```text
   ExactDoug/RMM-Traceroute
   ```

2. Add:
   - MIT license
   - README
   - `THIRD_PARTY_NOTICES.md`
   - `.gitignore`
   - solution
   - `net48` core and CLI projects
   - tests

3. Record the PingTracer reference commit:

   ```text
   d51a57bb6270bcc25d66a6d07983d0ce5879cc28
   ```

4. Implement a minimal `IIcmpProbe` using `Ping`.

5. Implement one-probe-per-TTL asynchronous discovery.

6. Add deterministic destination-TTL selection.

7. Add text output.

8. Add JSON output.

9. Add global timeout and exception containment.

10. Build and test on Windows 10/11 and at least one Windows Server release.

11. Only after the minimal trace is stable, add extended analysis.

---

# 52. Suggested Initial Work Tickets

## Ticket 1: Initialize repository and solution

Create `RMM-Traceroute.sln`, core, CLI, and test projects targeting .NET Framework 4.8.

## Ticket 2: Implement probe abstraction

Create `IIcmpProbe` and `SystemPingProbe`.

## Ticket 3: Implement discovery options and models

Add validated options and immutable or controlled result types.

## Ticket 4: Implement asynchronous TTL sweep

Dispatch TTL 1 through configured maximum with safe `Ping` instances.

## Ticket 5: Implement destination TTL detection

Choose the lowest TTL that reaches the selected destination.

## Ticket 6: Implement CLI trace command

Target parsing, options, help, output, exit codes.

## Ticket 7: Implement JSON output

Schema version, tests, invariant formatting.

## Ticket 8: Implement unit tests

Fake probe engine and deterministic route scenarios.

## Ticket 9: Implement global timeout and cancellation

Ctrl+C, partial results, cleanup.

## Ticket 10: Build release ZIP

Package net48 output and checksum.

---

# 53. Example Unit-Test Scenarios

## Scenario A: Normal route

```text
TTL 1 -> TtlExpired 192.168.1.1
TTL 2 -> TtlExpired 10.0.0.1
TTL 3 -> Success destination
TTL 4 -> Success destination
```

Expected:

```text
DestinationTtl = 3
```

## Scenario B: Silent intermediate hop

```text
TTL 1 -> TtlExpired
TTL 2 -> TimedOut
TTL 3 -> TtlExpired
TTL 4 -> Success
```

Expected:

- TTL 2 preserved as timeout
- Destination TTL 4
- No inference of forwarding loss at TTL 2

## Scenario C: Multiple responders

```text
TTL 5 probe 1 -> 198.51.100.1
TTL 5 probe 2 -> 198.51.100.2
```

Expected:

- Both responders retained
- Multiple-responder finding

## Scenario D: Intermediate suppression

```text
TTL 6 response 20%
TTL 7 response 100%
Destination response 100%
```

Expected:

- ICMP suppression finding
- No persistent downstream loss finding

## Scenario E: Persistent loss

```text
TTL 6 loss 15%
TTL 7 loss 15%
TTL 8 loss 14%
Destination loss 15%
```

Expected:

- Persistent downstream loss finding
- Approximate region beginning near TTL 6
- No claim that responder IP at TTL 6 is conclusively faulty

## Scenario F: Destination blocks ICMP, TCP succeeds

Expected:

- Destination ICMP unavailable
- TCP service reachable
- ICMP-filtering interpretation

## Scenario G: Global timeout

Some probe tasks never complete within global deadline.

Expected:

- Process exits
- Partial results retained
- Global timeout warning
- No unobserved task exception

---

# 54. Example Discovery Pseudocode

```csharp
public async Task<RouteDiscoveryResult> DiscoverAsync(
    IPAddress destination,
    RouteDiscoveryOptions options,
    CancellationToken cancellationToken)
{
    var started = DateTime.UtcNow;
    var tasks = new List<Task<ProbeResult>>();

    for (int ttl = 1; ttl <= options.MaximumHops; ttl++)
    {
        cancellationToken.ThrowIfCancellationRequested();

        int capturedTtl = ttl;
        tasks.Add(_probe.SendAsync(
            destination,
            capturedTtl,
            options.ProbeTimeoutMs,
            options.Payload,
            cancellationToken));

        if (options.DispatchSpacingMs > 0)
        {
            await Task.Delay(
                options.DispatchSpacingMs,
                cancellationToken).ConfigureAwait(false);
        }
    }

    ProbeResult[] probes = await AwaitWithGlobalDeadlineAsync(
        tasks,
        options.GlobalTimeout,
        cancellationToken).ConfigureAwait(false);

    int? destinationTtl = probes
        .Where(IsDestinationSuccess)
        .Select(p => (int?)p.Ttl)
        .Min();

    return RouteDiscoveryResultFactory.Create(
        destination,
        probes,
        destinationTtl,
        DateTime.UtcNow - started);
}
```

The actual implementation must ensure that a cancellation token passed to the abstraction is correctly handled even though the underlying .NET Framework `Ping.SendPingAsync` overload does not accept one.

---

# 55. Example Probe Pseudocode

```csharp
public async Task<ProbeResult> SendAsync(
    IPAddress destination,
    int ttl,
    int timeoutMs,
    byte[] payload,
    CancellationToken cancellationToken)
{
    DateTime sentUtc = DateTime.UtcNow;
    Ping ping = null;

    try
    {
        cancellationToken.ThrowIfCancellationRequested();

        ping = new Ping();
        var options = new PingOptions(ttl, false);

        Task<PingReply> pingTask = ping.SendPingAsync(
            destination,
            timeoutMs,
            payload,
            options);

        Task cancelTask = Task.Delay(
            Timeout.Infinite,
            cancellationToken);

        Task completed = await Task.WhenAny(
            pingTask,
            cancelTask).ConfigureAwait(false);

        if (completed != pingTask)
        {
            try { ping.Dispose(); } catch { }
            cancellationToken.ThrowIfCancellationRequested();
        }

        PingReply reply = await pingTask.ConfigureAwait(false);

        return ProbeResult.FromReply(
            ttl,
            destination,
            reply,
            sentUtc,
            DateTime.UtcNow);
    }
    catch (OperationCanceledException)
    {
        return ProbeResult.Cancelled(
            ttl,
            destination,
            sentUtc,
            DateTime.UtcNow);
    }
    catch (PingException ex)
    {
        return ProbeResult.Failed(
            ttl,
            destination,
            "PingException",
            ex.Message,
            sentUtc,
            DateTime.UtcNow);
    }
    catch (Exception ex)
    {
        return ProbeResult.Failed(
            ttl,
            destination,
            ex.GetType().Name,
            ex.Message,
            sentUtc,
            DateTime.UtcNow);
    }
    finally
    {
        if (ping != null)
        {
            try { ping.Dispose(); } catch { }
        }
    }
}
```

This is conceptual. Cancellation/disposal races need integration tests.

---

# 56. Final Architectural Position

The product should be:

```text
A purpose-built .NET Framework 4.8 command-line diagnostic
that uses asynchronous managed ICMP probes with controlled TTL values,
measures the destination independently,
optionally tests TCP services,
and interprets hop behavior conservatively for RMM technicians.
```

It should not be:

```text
The PingTracer GUI launched with command-line switches.
```

The fork is valuable because it demonstrates that the asynchronous TTL pattern works and contains route-monitoring ideas. The new repository should extract the useful network-engine concepts into a clean, finite, testable, automation-first implementation.

---

# 57. Handoff Summary

The development team should begin with a new public repository and a minimal `net48` CLI.

The most important decisions already made are:

- New lean repository
- C#
- .NET Framework 4.8
- Headless CLI
- Managed `Ping` APIs
- Asynchronous TTL sweep
- Lowest successful destination TTL
- Destination-directed TTL-limited analysis
- Independent destination measurement
- Optional TCP testing
- Multiple responders retained
- Conservative ICMP interpretation
- Datto RMM wrapper as a thin execution layer
- PingTracer fork used as a reference, not as the final application

The first technical deliverable is:

```text
rmm-traceroute.exe trace <target> --json
```

It should complete a finite asynchronous route discovery quickly, represent silent hops explicitly, identify the destination TTL correctly, and produce stable structured output without any GUI or frontend dependency.
