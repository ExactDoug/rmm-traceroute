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

**Status: UNRATIFIED.** These were drafted by an agent from the design handoff, which was
itself produced from an AI-assisted design conversation. Under the Coherence Standard §1.3
they are not criteria until a human owns them, and §5 is explicit that skim-and-approve is
not ownership — ratification means adding or explicitly rejecting at least one specific case.
Until that happens, implementation does not start.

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
12. **Exit codes are deterministic and documented.** Destination reached → 0; not reached → 1;
    invalid arguments → 2; DNS failure → 3; global timeout → 5. Each is asserted by a test.
13. **Output files are written atomically.** With `--output`, the file is written to a temp
    path and renamed, so a terminated process never leaves a partial JSON file at the target
    path. (RMM agents forcibly terminate components.)

### Argument handling

14. **Unknown options are rejected.** An unrecognized flag exits 2 with a message and does not
    run a diagnostic.
15. **Out-of-range values are rejected, not coerced.** A negative timeout or a max-hops above
    255 exits 2. Where a value is clamped, the clamp is reported in output rather than applied
    silently.
16. **Never blocks on input.** No prompt, no wait on stdin, under any argument combination.

### Deployment shape

17. **No GUI, web server, Node, npm, or Vite** in the build or at runtime.
18. **Targets `net48`** and uses only APIs present in the .NET Framework 4.8 reference
    assemblies — notably not cancellation-token overloads of `SendPingAsync`.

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

`ExitCodes.cs` is included because RMM automation branches on those values; a silent change
to one is a behavioral break in every component that consumes it.

Full-rigor changes require the evidence set from the standard §3 step 5: dry-run output, a
before/after diff of intended changes, a validated rollback, and a **blast-radius count** —
for a release, how many endpoints receive this build and whether it can be pulled back once
installed.

## Verification approach

Unit tests inject deterministic fakes through `IIcmpProbe`; no unit test sends live network
traffic. Integration tests against real targets — loopback, gateway, a public IP, an
ICMP-blocking host, a blackhole address — are environment-gated and not required in CI.
Scenarios A–G in `doc/ref/development-handoff.md` §53 are the seed cases.
