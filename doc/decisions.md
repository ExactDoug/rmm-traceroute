# Decisions

Newest first. Each entry states the decision, then why. Rejected alternatives are recorded so
a later session does not re-litigate them.

---

## 2026-08-04 — Signing mechanism for Phase 7, and the entity question that gates it

**Decision:** Authenticode signing in Phase 7 goes through the organisation's existing
`signing-publisher` workflow — the Azure Artifact Signing certificate and its
PE-metadata/signature-description convention — rather than a mechanism invented for this repo.

**Why record it now, five phases early:** the *requirement* was already settled (see the
install-once decision below: an unsigned binary at a fixed path on managed endpoints is not
acceptable, which is also the grounds for this repo's full-rigor tier). The *mechanism* was not
written down anywhere, and the plan reads as though it were an open implementation choice. It is
not — the organisation already has one signing path and this binary uses it. Recording it costs
nothing now and stops Phase 7 relitigating a settled question.

**Consequences, in the order they will bite:**

1. **The MIT copyright holder must be resolved before the first signed release.** `LICENSE`
   currently names Exact Technology Partners; the signing certificate's subject is a different
   legal entity, with "Exact Technology Partners" carried as DBA branding. Those two have to
   agree. This is a legal-entity question, not a technical one, and it is the item most likely
   to be discovered at the worst moment — it is already in Open below and is now also a signing
   prerequisite rather than only a release-hygiene one.
2. **Signing does not discharge the full-rigor evidence set.** The signing workflow enforces its
   own convention checks and refuses to proceed when branding is wrong, which is a good fit for
   this tier — but it produces none of the standard's §3 step 5 evidence. Dry-run output, the
   before/after diff, a validated rollback, and the blast-radius count are still separate work
   in Phase 7, and a green signing run must not be mistaken for having produced them.
3. **The signing path is zone-sensitive.** This tree is on ext4 and reaches Windows only over the
   UNC share, which Windows classifies as a remote zone; signing tools distrust files there. The
   organisation's wrapper already handles this, which is the practical reason to use it rather
   than calling `signtool` directly.

**Rejected:** deferring the mechanism to Phase 7 (the entity question has a lead time this
project does not control, and finding it while trying to cut a release is the expensive path);
a repo-local signing script (duplicates a solved problem and would drift from the convention the
rest of the estate is verified against); self-signed or unsigned interim builds for testing (the
install path is the reason this repo is full-rigor — an unsigned binary at the canonical path is
the exact thing the tier exists to prevent, even temporarily).

---

## 2026-08-04 — Phase 2 review round (PR #3)

Four defects a cross-model review of the Phase 2 diff surfaced. None changes a ratified
criterion; each is a case where the code did not yet mean what the criterion says.

**1. Whether a probe was outstanding is recorded when the deadline fires, not read back
afterwards.** The deadline cancels the run's probes and waits 250 ms for them, and a real probe
honours that by *completing* with a cancelled record — so a moment later every task has run to
completion and nothing looks outstanding. The run reported "0 of 6 probes did not complete"
while also reporting that it timed out, and the per-probe records named the service's own
teardown instead of the deadline. `DispatchedProbe.OutstandingAtDeadline` is now snapshotted
before `Cancel()` and wins over whatever the task reports later, which is what item 1 below
already said should happen.

**Rejected:** widening the cleanup grace so probes finish "properly" (the deadline exists to
bound the run); treating a cancelled record as equivalent to a `GlobalTimeout` one downstream
(the difference is exactly what a reader needs — one is the caller stopping, the other is the
ceiling).

**2. The dispatch stagger is bounded by what remains of the deadline.** Dispatch checked the
budget before each send, but the wait *between* sends ran to completion regardless, so a run
could sit inside one `Task.Delay(--spacing-ms)` long after its ceiling had passed. At the 50 ms
default the overrun is invisible; `--spacing-ms` is a caller option, and a ceiling an unrelated
option can exceed is not a ceiling. Item 4 below is only half true until this holds.

**3. `SystemPingProbe` records a cancelled probe as `ProbeResult.CancelledErrorType`, not as the
literal `"OperationCanceledException"`.** The two producers of a cancelled record disagreed, and
`TraceCommand.LocalIcmpUnavailable` filters on the constant to tell "cut short" from "this host
cannot ping" — so the probe's own string slipped through a filter written to catch it. Latent
rather than observed: the `HasUsableHopData` gate happens to return 13 first in every path that
reaches it today. It is one refactor away from telling a technician their firewall is broken
because they pressed Ctrl+C.

**4. The `--output` file is written before stdout, because writing it can change the exit code.**
The document carries `exitCode`, and it was serialized and emitted to stdout before the file
write was attempted — so an unwritable path produced a document claiming `exitCode` 0 from a
process that exited 19. stdout is the intended way to read this tool (criterion 11); a consumer
parsing it would have concluded the run succeeded. The field is worth nothing if it can disagree
with the status it names.

**5. `maximumTtlTested` reports what was dispatched, not what was configured.** A run cut short
after four sends still claimed thirty. That makes a TTL that was probed indistinguishable from
one that never was — the distinction item 1 below exists to preserve, one level up.

**6. A probe that settles after the deadline fired keeps its measurement; the warning is what
gets fixed.** A second review round pointed out that probes can complete between the deadline
firing and the awaiting method resuming, so they are not marked outstanding. That is correct
behaviour and deliberately left alone — the reply genuinely arrived, and discarding real data to
make a count tidier is the worse error. What was wrong is that the run could then emit "0 of 10
probes did not complete and the results are partial", which contradicts itself. The zero case is
not merely a race, either: a ceiling spent staggering dispatch expires with every probe sent
already answered, deterministically. The warning now names the real condition — the sweep stopped
before the remaining TTLs were probed at all.

**Rejected:** snapshotting inside a synchronous continuation on the deadline task so the instant
is exact (adds a concurrent writer to `OutstandingAtDeadline` racing the `all`-wins path, to
relabel measurements that are genuinely valid); relabelling late arrivals as `GlobalTimeout`
(throws away a real reply).

**7. A remaining budget under one millisecond counts as spent.** `Task.Delay` resolves to whole
milliseconds, so a sub-millisecond remainder became a delay of zero and dispatch could fire
several probes back to back in the final fraction of a millisecond — a burst, which is the one
thing the stagger exists to prevent (criterion 20).

**8. Dispatch stopping at the deadline is a timeout in its own right, carried out of dispatch
explicitly.** A third review round caught this as a regression introduced by item 7: dispatch now
gives up at a sub-millisecond remainder, but the await still treated only a non-positive
remainder as spent. If every probe that went out had already answered, the probes won the awaited
race, `TimedOutGlobally` stayed false, and a run that stopped at TTL 10 of 30 reported no
timeout, no warning, and a route that simply ends. `DispatchOutcome.StoppedAtDeadline` now says
why dispatch ended, and the run is not "completed" when the answer is the deadline.

**Rejected:** applying the same sub-millisecond floor inside `AwaitWithDeadlineAsync` (makes the
two thresholds agree but reports a false timeout for a fully dispatched sweep that merely
finished within a millisecond of its ceiling); treating an already-completed `all` task as
decisive (cements exactly the silent truncation this fixes).

**9. The service stamps TTL, sequence and destination onto completed probe records.**
`IIcmpProbe.SendAsync` takes no sequence parameter, so `SystemPingProbe` can only ever report
`Sequence = 0` — it genuinely does not know which sample of the TTL it is. With
`--probes-per-hop` above 1 every record at a hop serialized as `sequence: 0` and a consumer could
not tell the samples apart (criterion 9). The fakes hid it by numbering attempts internally,
which is the one thing the real probe cannot do. Where a probe sat in the sweep is the service's
fact, and it already carried those values for the failure paths.

**10. A broken local ICMP stack is diagnosed before a global timeout is.** Both conditions are
real at once on the host this tool is built for: ICMP blocked by policy makes every probe fail
instantly, and instant failures mean dispatch is the only thing consuming the clock, so a short
`--global-timeout-seconds` truncates the sweep too. The timeout branch ran first and returned 13,
whose message tells a technician the run needed longer — when nothing was ever going to answer
and 14 names the firewall and the account privileges. Both codes sit in the could-not-run band,
so this was a misdiagnosis rather than a contract breach; it is still the difference between
raising a timeout and checking the thing that is actually wrong. The reorder is safe because
`LocalIcmpUnavailable` only fires when a probe actually reached the local ICMP stack and every
such probe failed there — a run the deadline genuinely cut short has no such probes to judge and
still falls through to 13.

**Open, needs a human:** JSON property order is currently whatever `Dictionary<string, object>`
yields. It is stable in practice and object member order is semantically irrelevant per
RFC 8259, but no criterion requires byte-stability and nothing enforces it. If a consumer ever
diffs documents byte-wise, that has to become an explicit contract first.

---

## 2026-08-04 — Phase 2 implementation choices

Five decisions the implementation forced. None changes a ratified criterion.

**1. A probe that fails, or that never settles, still produces a record at its own TTL.**
Dispatch now carries the TTL and sequence alongside each task, so a faulted probe becomes a
structured failure record (criterion 6) and one still in flight at the deadline becomes a
`GlobalTimeout` record (handoff §32.2). Previously such tasks were dropped, which silently
shortened the route and made a TTL that was probed indistinguishable from one that never was.

**Rejected:** dropping incomplete probes (loses the distinction above); synthesizing a
`TimedOut` status for them (a timeout is an observation about a hop, and these are not — nothing
was measured).

**2. Cancellation shares exit code 13 rather than getting its own.** Handoff §32.3 suggests
"the global-timeout or a separate code". A new code would have to land in the 10+ band, and
`ExitCodes.cs` is a full-rigor path; more to the point, 13's stated condition — cut short with no
usable partial result — describes cancellation exactly. A cancelled run that did measure
something exits 1, like any other partial result.

**3. `--output` writes the JSON document whether or not `--json` was given.** The text report is
for the console and the file is for whatever reads it afterwards; requiring both flags would be a
trap with no upside. A path that cannot be written exits 19 rather than succeeding silently — a
component told to read the file would otherwise find nothing there and no reason why.

**4. The global timeout is measured from the start of the run.** Measuring from the end of
dispatch made the ceiling mean "the timeout plus however long dispatch took", which at default
spacing is an extra 1.5s on a 30-hop sweep. Dispatch also stops at the deadline: a probe whose
reply can no longer be awaited is noise on the client link.

**5. A run that hits its deadline cancels its probes and waits a bounded 250 ms for them.**
net48 cannot cancel `SendPingAsync`, so the token is the only channel for telling an abandoned
send to tear itself down. Without it a `Ping` survives to process exit, the runtime fails during
shutdown, and the process returns a code outside both ratified bands — observed as exit 5 from a
run that had measured 16 hops and reported exit 0 in its own JSON. The wait is bounded because
the point of a deadline is that the run ends; cleanup must not become a second open-ended wait.

**Rejected:** waiting for the probes unconditionally (reintroduces the hang the deadline exists
to prevent); relying on finalizers (handoff §32.4 is explicit that an RMM agent may kill the
process first).

---

## 2026-08-03 — Phase 1 implementation choices

Four decisions the implementation forced. None changes a ratified criterion.

**1. The rate ceiling raises the minimum dispatch spacing to 40 ms, above the handoff's
suggested floor of 25 ms.** Criterion 20 caps sustained pace at 25 probes/sec, and probes are
dispatched one per interval, so 25 ms spacing sustains 40/sec and is refused. The handoff §20.3
recommends a configurable range of 25–100 ms; the usable range is now 40–100 ms. The ratified
ceiling governs, and the default of 50 ms was already compliant, so nothing in normal use
changes. Recorded because the handoff still says 25 ms and a later session will otherwise read
that as a contradiction.

**2. Hop round-trip time for a Time Exceeded reply is measured locally.** Windows reports
`PingReply.RoundtripTime` as 0 for a TTL-expired reply, so trusting it would print every
intermediate hop at 0 ms. `SystemPingProbe` substitutes its own stopwatch measurement when the
API reports 0 for a non-Success status. That is a locally observed value rather than a
fabricated one, and hop latency is read by technicians. Successful destination replies still use
the API's value.

**Rejected:** reporting 0 (a fabricated measurement); reporting null (discards a real
observation and would print every hop as `*`, which criterion 2 makes actively misleading).

**3. Options this milestone does not implement are rejected, not accepted and ignored.**
`--json` exits 10 with a pointer to Phase 2, rather than being silently accepted. An accepted
flag that does nothing is worse than a refused one: an RMM component would exit 0 having
measured something other than what was asked for. Same rule for the `analyze` command.

**4. `RouteDiscoveryOptions.ProbesPerTtl` exists in Milestone 1, defaulting to 1.** Criterion 4
(multiple responders at one TTL) cannot be exercised through the real sweep with one probe per
TTL, and testing it through a private aggregation method would test the test rather than the
product. It is also the `samples_per_hop` term criterion 20's budget formula already names.

---

## 2026-07-29 — Hard probe budget: 1,000 total, 25/sec, no override

**Decision:** Pre-flight validation refuses any configuration whose computed total exceeds
**1,000 ICMP probes** per invocation or whose sustained dispatch rate exceeds **25
probes/second**. Exit 10, message naming the computed value and the ceiling, zero probes sent.
No clamping. No override flag.

**Why:** The handoff proposes soft defaults but never a hard ceiling, so nothing stopped a
mistyped RMM component variable from turning a diagnostic into a scan — `--samples 100
--max-hops 64` computes to roughly 6,500 packets.

1,000 is about 2x the extended-mode default of ~450, so ordinary use never touches it. The rate
ceiling sits just above what current defaults produce (~16-20/sec), so the design is already
compliant and the limit costs nothing today.

Three reasons, and the first is the one that actually decided it:

1. **Aggressive probing is self-defeating.** Routers rate-limit ICMP error generation, so
   probing harder returns more apparent loss that is a measurement artifact — the precise
   misreading this tool exists to prevent. A ceiling protects data quality, not just etiquette.
2. **Traffic shape matters.** A fast burst of TTL-limited probes from a managed endpoint reads
   as network reconnaissance to an IDS or EDR. A rate ceiling keeps the shape diagnostic.
3. Courtesy to the client link.

**Rejected:** 500 (barely above default, so any deliberate increase hits the wall and the limit
becomes an irritant that gets removed); 2,500 (a sustained burst that size against a client link
is the thing being guarded against); warn-only with no cap (relies entirely on variable hygiene,
and the failure mode is silent); clamping (returns results that do not match what was asked for,
which is worse than refusing); an override flag (an escape hatch on a safety limit is how the
limit stops existing — reintroduce only if a real lab need appears).

**Implemented in Milestone 1**, not deferred to Phase 4 when extended analysis arrives. A safety
limit retrofitted after the thing it limits is a limit that never ships.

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

## 2026-07-29 — Install once to a fixed path; do not bundle per deployment

**Decision:** The signed executable is installed once to a stable canonical path under
`%ProgramData%` and RMM components invoke it there. It is **not** bundled with each component
deployment.

**Why:** Datto RMM places component files in a directory named after a per-deployment GUID, so
that path is unpredictable and changes every deployment. Our endpoint security tooling requires
a stable absolute path in order to be configured correctly for a persistently installed binary.
A per-deployment directory cannot satisfy that.

The specific path, the endpoint-security rationale, and the required directory permissions are
recorded privately — they are operational detail we do not publish. See the install convention in the
internal tooling repository.

**Consequences:**

1. **Authenticode signing is required, not optional.** The handoff §42 lists signing under
   Phase 8 "optional enhancements"; it becomes a prerequisite of the install path.
2. **The wrapper gains a bootstrap responsibility.** Check the canonical path, compare version,
   install or update if absent or stale, then invoke. Requires a machine-readable `--version`
   plus assembly file version metadata, and an idempotent installer.
3. **The installer must set and verify directory permissions explicitly** rather than inheriting
   them. `%ProgramData%` defaults are not adequate. Details in the private convention doc.
4. **The install path is a full-rigor path** and is added to the declared list.

**Rejected:** bundling with each component (cannot satisfy the stable-path requirement);
installing under `%ProgramFiles%` (`%ProgramData%` is the established convention here).

---

## 2026-07-29 — Two-layer delivery: CLI plus a thin RMM wrapper

**Decision:** The product is the CLI. The Datto RMM component is a separate thin
PowerShell/batch wrapper that invokes it, translates the exit band, and emits warning markers.
The wrapper never reimplements traceroute logic.

**Why:** Datto components must be PowerShell or batch, but may invoke any executable bundled
alongside the script in the same working directory. That keeps the diagnostic logic in tested
C# rather than in an untestable script, and keeps the CLI usable outside RMM entirely.

**Superseded in part:** an earlier draft of this entry proposed bundling the executable with the
component. That is now rejected on endpoint-security grounds — see the install-once decision
above. The wrapper instead bootstraps against a fixed canonical path.

SHA-256 verification is still required, because the wrapper installs the executable rather than
merely finding it there. Verify before writing to the canonical path, not after.

---

## 2026-07-29 — Repository is public, with operational detail held back

**Decision:** `ExactDoug/rmm-traceroute` is public, MIT licensed, with
`THIRD_PARTY_NOTICES.md` for PingTracer attribution. Deployment specifics — the canonical
install path, the endpoint-security rationale for it, and the required directory ACL — live in
the private internal tooling repository, referenced from here but not reproduced.

**Why:** Recommended by the handoff §2.1, and it has a direct consequence for the Coherence
Standard: GitHub gates branch protection behind a paid plan for private repositories but
provides it free on public ones. Tier 1 therefore costs nothing here, which makes this project a
clean test of the standard independent of the GitHub Pro subscription.

The tool itself is unremarkable — a traceroute utility. What is worth withholding is where we
install it on managed endpoints and how endpoint security is configured around that path, which
is why that material sits in the private repo instead.

**Rejected:** private (the code and design have no disclosure value, and going private would
have cost the free branch protection that makes this a clean Tier 1 pilot); fully public
including operational detail (publishing the absolute paths our endpoint security treats
specially is a needless disclosure).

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
  the correct legal entity before the first public release. This now also gates signing: the
  certificate subject is a different entity carrying that name as DBA branding, and the two must
  agree before a signed build ships. See the signing decision above.
