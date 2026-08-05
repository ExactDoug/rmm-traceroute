# RMM-Traceroute

Headless .NET Framework 4.8 CLI for fast asynchronous TTL-limited route discovery and
path-quality analysis, built for Datto RMM automation. Consumers are RMM components and
technicians, not interactive users.

## Commands

`net48` needs Windows, and there is no Linux `dotnet` on the WSL dev box. There **is** a
Windows-side SDK — the same 10.0.300 CI uses — and it reaches this ext4 tree over the `\\wsl$`
share, so the full loop runs locally. Do not assume CI is the only build.

```bash
P='\\wsl$\Ubuntu-24.04-Recovered\home\dmortensen\dev\projects\github\rmm-traceroute'
dotnet.exe format "$P\\RMM-Traceroute.sln" --verify-no-changes
dotnet.exe test   "$P\\RMM-Traceroute.sln" --configuration Release
```

Use `\\wsl$\`, never `\\wsl.localhost\` or a bare `wslpath -w` result — see the `winpath` rule in
the global config. Run the built exe from a non-UNC cwd (`cd /mnt/c`), since `cmd.exe` refuses a
UNC working directory.

CI runs, in order: `dotnet restore`, `dotnet format --verify-no-changes`,
`dotnet build --configuration Release --no-restore`, `dotnet test --configuration Release --no-build`.

- Run: `rmm-traceroute.exe trace example.com` (built to `src/RmmTraceroute.Cli/bin/Release/net48/`)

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
- Windows reports `PingReply.RoundtripTime` as **0** for a Time Exceeded reply. `SystemPingProbe`
  substitutes a locally measured stopwatch value, or every intermediate hop prints as 0 ms.
- The criterion 20 rate ceiling puts the **minimum `--spacing-ms` at 40**, above the handoff's
  suggested floor of 25. The 50 ms default is compliant; `--spacing-ms 25` exits 10.
- `dotnet format` rewrites `.ConfigureAwait(false)` out of xUnit test methods (xUnit1030). Omit it
  in tests; keep it in library code.
- A `Ping` left mid-send at process exit makes the runtime fail during shutdown, and the process
  returns a code **outside both ratified bands** (observed: exit 5 from a run whose own JSON said
  0). Anything that abandons a probe must cancel it and allow a brief settle, not just drop the
  task. Unit tests cannot see this — it only shows up running the exe.
- The global timeout is measured from the start of the run, not from the end of dispatch. At the
  default 50 ms spacing a 30-hop sweep spends 1.5s dispatching, so the two differ by more than
  the timeout itself. The stagger *between* sends is bounded by the deadline too — checking the
  budget before each send is not enough, because the wait after it runs to completion regardless.
- Cancelling the probes at the deadline destroys the evidence of which ones were outstanding: a
  real probe honours the token by **completing** with a cancelled record, so a moment later every
  task has run to completion. Snapshot `OutstandingAtDeadline` *before* `Cancel()`. Reading task
  state afterwards reports "0 of N probes did not complete" from the run that just timed out.
- A cancelled probe records `ProbeResult.CancelledErrorType`, never an exception type name.
  `TraceCommand.LocalIcmpUnavailable` filters on that constant to tell "cut short" from "this
  host cannot ping"; a bare string slips through and reads as a broken ICMP stack.
- Diagnose a broken local ICMP stack (14) **before** a global timeout (13). Both are true at once
  when ICMP is blocked by policy: every probe fails instantly, so dispatch alone burns the clock.
  13's message tells a technician to raise the timeout when nothing was ever going to answer.
- Write the `--output` file **before** stdout. The document carries `exitCode`, and a failed file
  write changes it — emit stdout first and the document claims 0 from a process that exits 19.

## State
- **Phase 2 complete**: JSON output (`--json`, `--output`), global timeout, Ctrl+C, structured
  probe-failure records, atomic file writes. 97 tests. **Phase 3 next**: destination statistics.
- `analyze` still exits 10 with a pointer to Phase 4. Unimplemented options are rejected on
  purpose — an accepted flag that does nothing lets a component exit 0 having measured something
  else.

## Related
- Design reference (do not depend on at runtime): https://github.com/ExactDoug/pingtracer
  at commit d51a57bb6270bcc25d66a6d07983d0ce5879cc28
- Governed by the Coherence Standard: ../coherence/doc/coherence.md
- Full design research: doc/ref/development-handoff.md
