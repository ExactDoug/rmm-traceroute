# RMM-Traceroute — Specification

## Problem

Windows route diagnostics do not fit RMM automation. `tracert` probes TTLs sequentially and
stalls at silent hops, emits localized human text, and shows apparent intermediate loss that
technicians routinely misread. `pathping` is closer in concept but takes minutes and produces
output that is hard to parse and easy to misinterpret. Neither returns a finite structured
result an RMM component can act on.

## What this is

A headless .NET Framework 4.8 command-line diagnostic that performs fast asynchronous
TTL-limited route discovery, optionally a longer path-quality analysis, measures the
destination independently of intermediate hops, and interprets hop behavior conservatively.

Invoked from Datto RMM, PowerShell, CMD, or scheduled jobs. Emits technician-readable text
and structured JSON, and exits with a deterministic code.

## What this is not

Not a GUI, a graphing tool, a persistent service, a packet-capture suite, a full MTR or
Paris-traceroute implementation, or a topology mapper. Not a conversion of the PingTracer
fork — that repository is a design reference only. Full non-goal list: `doc/ref/development-handoff.md` §5.

## The governing analytical principle

> Intermediate-hop latency or loss is not evidence of transit-path degradation unless the
> same degradation persists through later hops and reaches the destination.

Routers forward transit traffic in hardware but generate ICMP Time Exceeded replies in the
control plane, where they may be rate-limited, deprioritized, or dropped. A hop showing 70%
response loss while later hops and the destination show 0% forwarded traffic fine. Reporting
that as packet loss is the primary failure mode this tool exists to avoid.

The tool must therefore distinguish: a router not generating ICMP errors; a router generating
them slowly; genuine end-to-end loss; destination ICMP filtering; TCP service failure; ECMP
path variation; and route changes during the test.

---

## Acceptance criteria — Milestone 1

**Status: RATIFIED 2026-07-29**, with one item still open (see below).

These were drafted by an agent from the design handoff, which was itself produced from an
AI-assisted design conversation. Under the Coherence Standard §1.3 that is not sufficient, and
§5 is explicit that skim-and-approve is not ownership. Ratification therefore required a
substantive human correction, and it produced one:

- **Criterion 3** accepted as drafted for now; the elapsed-time bound may tighten once real
  timings exist.
- **Criterion 12 was rewritten.** The draft treated an unreachable destination as a nonzero
  exit. That is wrong for the actual deployment target: Datto RMM reads a component's nonzero
  exit as *the component failed*, so shipping that draft would have made every genuine network
  fault present as a broken component. The two-band design and the 2–9 gap come from that
  correction.
- **Criterion 13 is new**, and exists only because of it: Datto RMM raises warnings by
  matching strings in component output, so stable unlocalized markers are a real output
  contract rather than a nicety.

That correction was not available from the repository, the research, or any amount of model
reasoning. It is the case the standard's human-ownership rule exists to capture.

**Resolved 2026-07-29:** the probe-volume ceiling, previously open, is now criterion 20 — a
hard 1,000-probe total and 25/sec sustained rate, enforced in pre-flight, no override. Nothing
in the criteria is open.

Scope: `rmm-traceroute.exe trace <target> [--json]`. IPv4 only. No TCP probing, no extended
analysis, no interpretation engine, no reverse DNS, no RMM wrapper.

Each criterion below names an observable condition that can fail.

### Route discovery

1. **Lowest-TTL rule.** Given probe replies where TTL 3 and TTL 4 both return `Success` from
   the destination, the reported destination TTL is 3, and TTL 4 is recorded as a
   post-destination response rather than as an additional hop.
2. **Silent hops are preserved, not inferred.** Given TTL 2 returning `TimedOut` while TTL 1
   and TTL 3 return `TtlExpired`, the result contains an explicit timeout record at TTL 2,
   the reported destination TTL is unaffected, and no output claims forwarding loss at TTL 2.
3. **A silent hop does not serialize the run.** With one hop timing out at the configured
   per-probe timeout, total discovery elapsed time stays under (max TTL × dispatch spacing)
   + per-probe timeout + 1s. It must not approach the sequential worst case.
4. **Multiple responders are retained.** Given two probes at the same TTL answering from
   different addresses, both are present in the result; neither overwrites the other.
5. **Resolution happens once.** For a hostname target, exactly one DNS resolution occurs per
   run, and the selected address does not change mid-run. Other resolved candidates are
   recorded.

### Lifecycle and failure containment

6. **One probe failure does not fail the batch.** With a probe raising `PingException`, the
   run completes and that TTL carries a structured failure record with error type and
   message — no raw exception object, no faulted aggregate.
7. **No overlapping sends per `Ping` instance.** Concurrent probes never share a `Ping`
   instance. A test that would trigger `InvalidOperationException` from overlapping use fails.
8. **The global deadline terminates the process.** With probes that never complete, the
   process exits at the global timeout, retains partial results, emits a global-timeout
   warning, and leaves no unobserved task exception.

### Output

9. **JSON is machine-valid and stable.** Output parses, carries `schemaVersion`, uses ISO 8601
   UTC timestamps and numeric milliseconds, and preserves raw `IPStatus` values.
10. **Culture cannot alter JSON.** Under a locale using comma decimal separators, emitted JSON
    numbers still use `.` and parse identically.
11. **Diagnostics never contaminate structured output.** With `--json`, stdout contains only
    the JSON document; logs and warnings go to stderr.
12. **Exit codes separate "did not run" from "ran and found a problem."** Two bands, and the
    band boundary is the contract:

    | Code | Meaning | Band |
    |---|---|---|
    | 0 | Ran; destination reached | Diagnostic completed |
    | 1 | Ran; destination not reached, or result inconclusive | Diagnostic completed |
    | 10 | Invalid arguments | Execution failure |
    | 11 | DNS resolution failed | Execution failure |
    | 12 | No usable address for the requested family | Execution failure |
    | 13 | Global timeout with no usable partial result | Execution failure |
    | 14 | Local ICMP could not be executed (permissions, host firewall) | Execution failure |
    | 15 | Required runtime prerequisite missing | Execution failure |
    | 19 | Unexpected internal error | Execution failure |

    **`<= 1` means the tool worked. `>= 10` means it could not do its job.** A gap is left at
    2–9 so the bands never blur. Each code is asserted by a test, and a global timeout that
    still produced usable hop data exits 1, not 13 — partial results are a result.

    This split exists because Datto RMM treats a component's nonzero exit as *the component
    failed*, not as *the network is unhealthy*. An unreachable destination is a finding; if it
    exited nonzero, every real network problem would present as a broken component and the
    signal would be lost. See criterion 13 for how findings are surfaced instead.

13. **Warning markers are stable, greppable, and unlocalized.** In text mode, each finding
    emits a single line of the form `RMMTR-WARN: <CODE>` or `RMMTR-INFO: <CODE>` using the
    stable codes from `doc/decisions.md` (for example `RMMTR-WARN: PERSISTENT_DOWNSTREAM_LOSS`).
    The token is ASCII, never translated, never reworded, and never wrapped mid-token, because
    Datto RMM raises warnings by matching strings in component output. Renaming or reformatting
    a marker is a breaking change to every monitor that matches on it.

    In `--json` mode no markers are printed — criterion 11 keeps stdout pure JSON — and the
    wrapper is responsible for deriving markers from `findings[]`.

14. **Output files are written atomically.** With `--output`, the file is written to a temp
    path and renamed, so a terminated process never leaves a partial JSON file at the target
    path. (RMM agents forcibly terminate components.)

### Argument handling

15. **Unknown options are rejected.** An unrecognized flag exits 10 with a message and does not
    run a diagnostic.
16. **Out-of-range values are rejected, not coerced.** A negative timeout or a max-hops above
    255 exits 10. Where a value is clamped, the clamp is reported in output rather than applied
    silently.
17. **Never blocks on input.** No prompt, no wait on stdin, under any argument combination.

### Deployment shape

18. **No GUI, web server, Node, npm, or Vite** in the build or at runtime.
19. **Targets `net48`** and uses only APIs present in the .NET Framework 4.8 reference
    assemblies — notably not cancellation-token overloads of `SendPingAsync`.

### Safety limits

20. **The probe budget is enforced before any probe is sent.** Two ceilings, checked in
    pre-flight validation:

    - **Total: 1,000 ICMP probes per invocation**, computed as
      `(hops_analyzed × samples_per_hop) + destination_samples + tcp_attempts`.
    - **Sustained rate: 25 probes/second**, derived from concurrency and inter-probe interval.

    Exceeding either exits **10** — the execution-failure band — with a message naming the
    computed value and the ceiling it breached. **Zero probes are sent.** Values are never
    silently clamped, and there is no override flag.

    For compliant runs, the computed total and pace appear in both text and JSON output, so a
    reader can see how hard the network was probed when interpreting the result.

    Rationale: at the handoff's extended defaults a run is ~450 probes, so 1,000 is roughly 2×
    headroom — normal use never touches it, but a mistyped component variable does. The rate
    ceiling sits just above what the current defaults produce (~16–20/sec), so the design is
    already compliant. Both exist because aggressive probing is self-defeating as well as
    impolite: routers rate-limit ICMP error generation, so pushing harder returns *misleading
    loss data* — the exact failure this tool exists to prevent — and a fast burst of TTL-limited
    probes from a managed endpoint reads as network reconnaissance to an IDS or EDR.

    Milestone 1 implements the check and the reporting. It is cheap now and retrofitting a
    safety limit after Phase 4 exists is how limits end up not existing.

### Explicitly out of scope for Milestone 1

Extended per-TTL analysis, TCP service probing, the interpretation engine, reverse DNS, IPv6,
route-change comparison, the Datto wrapper, and release packaging. Each has its own milestone
in `doc/plan.md`.

---

## Rigor tier

**Full rigor.** Category: supply-chain trust. This ships as a binary that executes on client
endpoints as LocalSystem, delivered through an RMM wrapper that downloads release assets.

Full-rigor paths, enforced by CI per the standard §4:

```
packaging/**
.github/workflows/release.yml
src/RmmTraceroute.Cli/ExitCodes.cs
```

Plus, once it exists, the installer and anything that manages the canonical install directory.

`ExitCodes.cs` is included because RMM automation branches on those values; a silent change to
one is a behavioral break in every component that consumes it.

The install path is the real reason this repo is full-rigor: the binary is installed
persistently on managed endpoints, invoked with high privilege, and its directory permissions
are a security control rather than setup. The traceroute logic itself is ordinary; the install
path is not. Rationale and requirements are in the private install convention doc.

Full-rigor changes require the evidence set from the standard §3 step 5: dry-run output, a
before/after diff of intended changes, a validated rollback, and a **blast-radius count** —
for a release, how many endpoints receive this build and whether it can be pulled back once
installed.

## Verification approach

Unit tests inject deterministic fakes through `IIcmpProbe`; no unit test sends live network
traffic. Integration tests against real targets — loopback, gateway, a public IP, an
ICMP-blocking host, a blackhole address — are environment-gated and not required in CI.
Scenarios A–G in `doc/ref/development-handoff.md` §53 are the seed cases.
