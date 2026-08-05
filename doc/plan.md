# Plan

Companion to `doc/spec.md`. Phased and MVP-incremental: each phase ends in a state that builds,
tests, and does something demonstrable. Phases are gated on the previous one being stable, not
on a date.

---

## Phase 0 — Repository and gate (in progress)

Deliverables: repo, license, third-party notices, `AGENTS.md`, `.gitignore`, solution with
`RmmTraceroute.Core`, `RmmTraceroute.Cli`, and two test projects targeting `net48`; CI workflow
that can fail; branch protection enabled.

Deliberately: **CI exists before the first line of implementation.** That ordering is the point
of this project as a Coherence Standard pilot — the gate is not retrofitted.

Exit condition: an empty solution builds in CI, `dotnet format --verify-no-changes` passes, the
test projects run (zero tests is acceptable), and a deliberately broken commit fails the check.

## Phase 1 — Minimal route discovery (complete 2026-08-03, PR #2)

**Status: IMPLEMENTED.** Criteria 1–5, 12 and 15–20 pass; 65 tests, CI green. Criterion 3 was
written first and observed failing against a sequential stub before the sweep existed — the
failure output is in PR #2. A live 30-hop trace including a silent hop completed in 1.88s.

Carried out of this phase: criterion 3's elapsed bound does not discriminate at the 50 ms default
spacing (dispatch spacing alone accounts for 1.5s of the 3.7s bound, and a fully sequential run
slips under it). The test uses 10 ms spacing so the bound bites. The criterion is unchanged and
the spec already anticipates it tightening once real timings exist; the measured timings now
exist. Human decision, not an agent edit.


`rmm-traceroute.exe trace <target>` — IPv4, DNS resolution, TTL 1..30 asynchronous sweep,
per-probe timeout, dispatch spacing, destination-TTL detection, text output, exit codes, and the
probe-budget pre-flight check.

Exit condition: acceptance criteria 1–5, 12, and 15–20 in `doc/spec.md` pass. Criterion 3 (a
silent hop does not serialize the run) is the one that proves the core premise; write it first,
watch it fail against a stub, then implement.

## Phase 2 — JSON and lifecycle robustness (complete 2026-08-04)

**Status: IMPLEMENTED.** Criteria 6–11 and 14 pass; 90 tests, CI green. Criterion 8 was written
first and watched fail against the Phase 1 sweep — the failure output is in the PR.

JSON output with schema version, global timeout, Ctrl+C handling, structured error records,
atomic file output, unit test suite over `IIcmpProbe` fakes.

Exit condition: criteria 6–11 and 14 pass. Scenario G (global timeout with never-completing
probes, no unobserved task exception) is the hard one. Criterion 13 (warning markers) waits for
Phase 5, since there are no findings to mark until the interpretation engine exists.

Two defects the criteria did not name, both found by running the exe rather than by a test:

1. The global timeout was measured from the end of dispatch, so `--global-timeout-seconds 1`
   permitted a 1.87s run and reported no timeout. It now runs from the start, and dispatch stops
   at the deadline too.
2. A run that hit its deadline left `Ping` instances mid-send until process exit, and the process
   then returned **exit 5** — outside both ratified bands — while its own JSON reported 0. The
   deadline now cancels the probes and allows a bounded settle. This one is invisible to a unit
   test; only the real binary shows it.

Both are recorded in `AGENTS.md` gotchas, because the second in particular would recur in any
later phase that abandons a probe.

## Phase 3 — Destination statistics

Configurable destination ping series independent of hop probing. Loss, min/mean/median/max RTT,
standard deviation, P95, loss-burst analysis.

Statistics decisions to make explicit and document when implemented: percentile method
(nearest-rank or interpolated), population versus sample standard deviation, and jitter reported
as two labeled values (RTT standard deviation, mean consecutive RTT delta) rather than one
ambiguous number.

## Phase 4 — Extended per-TTL analysis

Repeated destination-directed TTL-limited probes with bounded concurrency, per-TTL statistics,
multiple-responder retention, route snapshots at start and end.

The probe budget from criterion 20 (1,000 total, 25/sec) binds hardest here — this is the phase
whose defaults compute to ~450 probes. Check the arithmetic against the ceiling when choosing
sample and concurrency defaults rather than discovering the conflict at runtime.

Use cycle-based probing (probe each TTL once per cycle, N cycles) rather than TTL-series
workers. Temporal alignment matters: measuring TTL 1 for a long interval and TTL 20 much later
compares different network conditions, and cycle-based probing also makes responder variability
and route changes easier to observe.

## Phase 5 — Interpretation engine

Findings with stable codes: `INTERMEDIATE_ICMP_SUPPRESSION`, `PERSISTENT_DOWNSTREAM_LOSS`,
`PERSISTENT_DOWNSTREAM_LATENCY`, `MULTIPLE_RESPONDERS`, `ROUTE_CHANGED`, and the rest from the
handoff §19.6.

This phase carries the project's main analytical risk — false attribution. Every finding must
describe an approximate path region and must not name a router as defective. Scenarios D and E
in the handoff §53 are the discriminating tests: the same shape of per-hop loss must produce
*different* findings depending on whether it persists to the destination.

## Phase 6 — TCP service probing

Configurable port, repeated connect measurements with `Task.WhenAny` timeout control, socket
error classification, reported separately from ICMP. A successful TCP connect does not imply
good ICMP behavior and the reverse also holds.

## Phase 7 — RMM packaging (full rigor)

Datto RMM PowerShell wrapper, release ZIP, component variable documentation, offline deployment
variant.

The wrapper is thin by design: validate component variables, invoke the installed executable,
translate the exit band (CLI `<= 1` → RMM `0`; CLI `>= 10` → nonzero), emit `RMMTR-WARN:`
markers derived from `findings[]` so RMM raises warnings on concerning-but-successful results,
and optionally save full JSON to a known path. It never reimplements traceroute logic.

**Settled (see `doc/decisions.md`):** do not bundle per deployment. The signed executable
installs once to a canonical path under `%ProgramData%`, because Datto RMM's per-deployment GUID
directories cannot satisfy the stable-absolute-path requirement our endpoint security needs. The
wrapper bootstraps: check the canonical path, compare version, install or update if needed, then
invoke.

This phase therefore also needs: Authenticode signing (a prerequisite, not optional), a
machine-readable `--version`, an idempotent installer, and explicit directory-permission
enforcement rather than inherited defaults. The exact path and permission set are in the private
install convention doc.

Signing goes through the organisation's existing `signing-publisher` workflow and its Azure
Artifact Signing certificate, not a mechanism built here — settled, see `doc/decisions.md`. Two
things that entry makes explicit and that are easy to get wrong: the MIT copyright holder must be
reconciled with the certificate subject **before** the first signed build, and a successful
signing run produces none of the full-rigor evidence set below.

This phase is entirely inside the declared full-rigor paths, so it needs the full evidence set,
including a blast-radius count for any release: how many endpoints receive the build, and
whether it can be pulled back once installed.

Watch RMM job-output size limits — full raw JSON can exceed them. Default to a compact summary
with raw probes opt-in.

## Phase 8 — Optional, unscheduled

IPv6 hardening, `GetBestRoute2` route selection, PMTU mode, CSV output, long-duration monitor
mode.

Authenticode signing was moved **out** of this phase and into Phase 7 as a prerequisite: the
executable is installed persistently at a fixed path on managed endpoints, and an unsigned binary
there is not acceptable. See `doc/decisions.md`.

---

## Sequencing note

Phases 1 and 2 are the whole product for RMM purposes — a fast finite trace with parseable
output. Everything from Phase 3 onward is refinement of a working tool. If the project stalls
after Phase 2, it is still useful, which is the property worth preserving.
