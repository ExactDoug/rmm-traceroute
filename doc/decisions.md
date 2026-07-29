# Decisions

Newest first. Each entry states the decision, then why. Rejected alternatives are recorded so
a later session does not re-litigate them.

---

## 2026-07-29 — Exit codes are banded, because Datto RMM reads nonzero as "component failed"

**Decision:** Two bands with a deliberate gap. `0` = ran, destination reached. `1` = ran,
destination not reached or inconclusive. `10`–`19` = could not perform the diagnostic. Nothing
uses `2`–`9`, so the bands cannot blur as codes are added.

The wrapper rule is then a comparison rather than a lookup table: CLI exit `<= 1` maps to RMM
exit `0`; CLI exit `>= 10` maps to a nonzero RMM exit.

**Why:** Datto RMM treats a component's nonzero exit as *the component failed to run*, not as
*the monitored thing is unhealthy*. It surfaces concerning-but-successful results through a
separate mechanism — matching strings in component output to raise a warning. If an unreachable
destination exited nonzero, every real network fault would present as a broken component and
the actual signal would be lost in noise.

This also means findings must be emitted as **stable, unlocalized, greppable markers**
(`RMMTR-WARN: <CODE>`) rather than only as prose, because string matching is the warning
mechanism. Renaming a marker breaks every monitor matching on it. See `doc/spec.md` criteria 12
and 13.

**Rejected:** the handoff §31 scheme (`1` = not reached, `2` = invalid args, …). It conflates
the two bands, so the wrapper would need per-code knowledge and any new code risks landing on
the wrong side of the boundary.

**Consequence for the CLI's own semantics:** exit `1` remains meaningful for a human at a
prompt or for non-RMM automation — the tool still reports "ran fine, did not reach it." Only
the wrapper collapses that to `0`.

---

## 2026-07-29 — Two-layer delivery: CLI plus a thin RMM wrapper

**Decision:** The product is the CLI. The Datto RMM component is a separate thin
PowerShell/batch wrapper that invokes it, translates the exit band, and emits warning markers.
The wrapper never reimplements traceroute logic.

**Why:** Datto components must be PowerShell or batch, but may invoke any executable bundled
alongside the script in the same working directory. That keeps the diagnostic logic in tested
C# rather than in an untestable script, and keeps the CLI usable outside RMM entirely.

**Open, and it changes the packaging phase:** because the component can bundle the executable
in its working directory, the handoff's assumption of *download a release asset and verify
SHA-256* may be unnecessary. Bundling removes the download path, the network dependency, and
the checksum-verification step at once — a smaller attack surface and simpler offline story.
The tradeoff is that updating the tool means re-uploading the component. Decide before Phase 7.

---

## 2026-07-29 — Repository is public

**Decision:** `ExactDoug/RMM-Traceroute` is a public repository, MIT licensed, with
`THIRD_PARTY_NOTICES.md` for PingTracer attribution.

**Why:** Recommended by the design handoff §2.1, and it has a direct consequence for the
Coherence Standard: GitHub gates branch protection behind a paid plan for private repositories
but provides it free on public ones. Tier 1 therefore costs nothing here, which makes this
project a clean test of the standard independent of the GitHub Pro subscription.

---

## 2026-07-29 — Full rigor, on the supply-chain-trust grounds

**Decision:** Full-rigor tier. Declared paths: `packaging/**`,
`.github/workflows/release.yml`, `src/RmmTraceroute.Cli/ExitCodes.cs`.

**Why:** The product is a binary that runs on client endpoints as LocalSystem, delivered by an
RMM wrapper that downloads release assets. That is the standard's supply-chain-trust category
regardless of what the code does. `ExitCodes.cs` is included because RMM automation branches on
those values, so changing one silently breaks every consuming component.

**Rejected:** standard rigor (the release path reaches client endpoints and deserves the
scrutiny); release-path-only (`ExitCodes.cs` belongs in scope and sits outside `packaging/`).

---

## 2026-07-29 — Newtonsoft.Json for serialization

**Decision:** Use Newtonsoft.Json, pinned, shipped as a DLL alongside the executable.

**Why:** JSON output is a headline feature consumed by automation, so correctness outranks
zero-dependency purity. `System.Text.Json` is not in the net48 framework runtime. The handoff
§30.3 explicitly warns against casual hand-rolled JSON and lists escaping, Unicode, control
characters, nulls, and float formatting as the risks.

**Rejected:** internal JSON writer (owning escaping correctness forever for no real gain);
`DataContractJsonSerializer` (framework-native but awkward to shape for the nested hop/probe
model). Revisit only if single-file deployment becomes a hard operational requirement.

---

## 2026-07-29 — Handoff document split per Coherence Standard §6

**Decision:** The 3,397-line `RMM-Traceroute-Development-Handoff.md` is preserved unedited at
`doc/ref/development-handoff.md` and split into `doc/spec.md`, `doc/plan.md`, and this file.

**Why:** An 83 KB fused research/plan/spec/decision document is read once and then diverges
silently. The standard requires the working artifacts to be separable and small enough to stay
current. The original remains the authoritative source for the research and API detail that
does not belong in a working document.

---

## Settled during design (from the handoff, recorded here for durability)

- **.NET Framework 4.8**, not modern .NET — broad availability on managed Windows endpoints
  without deploying a separate runtime. Consequence: no cancellation-token `SendPingAsync`
  overload; use manual deadline patterns with `Task.WhenAny`.
- **Headless CLI**, not a GUI conversion of PingTracer. The fork is a design reference; its
  head commit is `d51a57bb6270bcc25d66a6d07983d0ce5879cc28`.
- **Managed `System.Net.NetworkInformation` APIs**, never parsing `tracert`/`ping` output —
  avoids locale brittleness and command injection.
- **Asynchronous TTL sweep**, not sequential probing. TTL values do not need to be tested in
  order, and the path length need not be known before dispatch.
- **Lowest successful destination TTL** is the reported hop count; higher-TTL destination
  replies were already in flight and are not additional hops.
- **Destination-directed TTL-limited probes** for per-hop analysis, not direct pings to
  intermediate router addresses — those may be filtered, unreachable as destinations, or take
  a different return path.
- **Independent destination measurement** is the authoritative source for end-to-end loss and
  latency.
- **Core/CLI project split** so algorithms are testable without spawning a process.
- **`IIcmpProbe` abstraction** with injected fakes; unit tests never send live traffic.
- **One `Ping` per probe** to start. Pooling only if profiling shows object churn matters.

---

## Open

Carried deliberately; each blocks a specific milestone rather than the whole project.

- **Discovery completion (§48.3)** — await all TTLs, or return early once the destination is
  known? Milestone 1 awaits all, since each probe has a short timeout and the total is
  bounded. Revisit if measured elapsed time disappoints.
- **`DontFragment` default (§48.5)** — PingTracer uses `true`. Do not inherit it; lab-test on
  IPv4 and IPv6 before choosing. Blocks the IPv6 milestone, not Milestone 1.
- **Exact route selection (§48.7)** — managed best-effort interface enumeration, UDP
  local-endpoint inspection, or P/Invoke to `GetBestRoute2`. Start best-effort; escalate only
  if tests show it is insufficient.
- **Output package shape (§48.6)** — EXE + core DLL + Newtonsoft DLL, versus a merged single
  assembly. Deferred to the packaging milestone.
- **TCP failure and exit codes (§31)** — should a TCP probe failure make the process exit
  nonzero only when TCP testing was explicitly requested? Affects RMM status mapping.
- **MIT copyright holder** — the `LICENSE` currently names Exact Technology Partners. Confirm
  the correct legal entity before the first public release.
