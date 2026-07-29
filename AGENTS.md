# RMM-Traceroute

Headless .NET Framework 4.8 CLI for fast asynchronous TTL-limited route discovery and
path-quality analysis, built for Datto RMM automation. Consumers are RMM components and
technicians, not interactive users.

## Commands
- Build:  dotnet build --configuration Release
- Format: dotnet format --verify-no-changes
- Test:   dotnet test --configuration Release
- Run:    dotnet run --project src/RmmTraceroute.Cli -- trace example.com --json

## Rigor tier
- **full-rigor** (supply-chain trust: signed binary executing on client endpoints as LocalSystem)
- Full-rigor paths: `packaging/**`, `.github/workflows/release.yml`,
  `src/RmmTraceroute.Cli/ExitCodes.cs`

## Never
- Never use APIs absent from the net48 reference assemblies. Specifically: there is no
  cancellation-token overload of `SendPingAsync` — use `Task.WhenAny` deadline patterns.
- Never reuse one `Ping` instance for overlapping async sends. It throws
  `InvalidOperationException`. One instance per active probe.
- Never parse `tracert`/`ping`/`pathping` output for measurements. Managed APIs only.
- Never send live network traffic from a unit test. Inject fakes through `IIcmpProbe`.
- Never claim an intermediate router is defective. Intermediate ICMP loss is not transit loss
  unless it persists downstream to the destination. This is the product's core correctness rule.
- Never write diagnostics to stdout when `--json` is set. JSON to stdout, logs to stderr.
- Never copy PingTracer code without recording attribution in THIRD_PARTY_NOTICES.md.

## Gotchas
- Higher-TTL destination replies are already in flight and are NOT extra hops. Reported hop
  count is the *lowest* TTL returning Success from the destination.
- RMM agents forcibly terminate components. Write output files atomically (temp + rename).
- Datto components run as LocalSystem: no interactive desktop, no user AppData, different DNS
  suffix behavior. Use %ProgramData% or %TEMP%.
- Resolve the target exactly once per run. Re-resolving mid-run can silently change the path
  being measured.

## Related
- Design reference (do not depend on at runtime): https://github.com/ExactDoug/pingtracer
  at commit d51a57bb6270bcc25d66a6d07983d0ce5879cc28
- Governed by the Coherence Standard: ../coherence/doc/coherence.md
- Full design research: doc/ref/development-handoff.md
