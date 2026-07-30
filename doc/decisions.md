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

## 2026-07-29 — Install once to a fixed absolute path; do not bundle per deployment

**Decision:** The signed executable is installed once to a stable canonical path under the
standard directory — `C:\ProgramData\ETP\apps\rmm-traceroute\rmm-traceroute.exe` — and RMM
components invoke it there. It is **not** bundled with each component deployment.

**Why — this is an antivirus-exclusion constraint, not a packaging preference.** Datto RMM
drops component files into a folder named after a per-deployment GUID. That path is
unpredictable and changes every deployment. The endpoint AV (N-able / BD MAV) enforces at least
two kinds of protection with different exclusion granularity:

- Scan exclusions that accept a **directory** and cover it recursively.
- Behavioral protection whose exclusions are **absolute-file-path specific** — a directory
  exclusion does not satisfy them.

The project's own audit of the exclusion model confirms the split: exclusions live in four
separate stores, and the behavioral ones (`IAtcAl.json` `whitelist.file_paths`,
`BehavioralScan.exc` `userDefined`) key on file paths. See
`../n-able-nsight-bd-mav/docs/audits/exclusion-model-2026-05-11/`.

A GUID-named per-deployment directory therefore *cannot* be granted the behavioral exclusion,
which is the class of runtime interference an ICMP-heavy diagnostic is most likely to trip. A
fixed absolute path can be excluded once, permanently.

**Consequences:**

1. **Authenticode signing becomes required, not optional.** The handoff §42 lists signing under
   Phase 8 "optional enhancements." It moves to a prerequisite of the install path — an
   unsigned binary at an AV-excluded location is not acceptable.
2. **The wrapper gains a bootstrap responsibility.** Check for the executable at the canonical
   path, compare its version, install or update if absent or stale, then invoke. This requires
   a machine-readable version (`--version` emitting a parseable value, plus assembly file
   version metadata) and an idempotent installer.
3. **`C:\ProgramData\ETP\apps\rmm-traceroute\` is a full-rigor path** and is added to the
   declared list.

**Rejected:** bundling with each component (defeats behavioral exclusion, as above); installing
under `%ProgramFiles%` (needs elevation the RMM agent has, but ProgramData is the established
convention here and `ETP\apps` already exists across the fleet).

---

## 2026-07-29 — The install directory ACL is a security control, not housekeeping

**Decision:** The installer must explicitly set and verify the ACL on
`C:\ProgramData\ETP\apps\rmm-traceroute\`: write restricted to `SYSTEM` and
`BUILTIN\Administrators`; `BUILTIN\Users` limited to read and execute. Inherited permissions
are not assumed, and the installer repairs a wrong ACL rather than proceeding.

**Why:** An absolute-path antivirus exclusion is a privileged location by construction — code at
that path runs without behavioral inspection. `%ProgramData%` is not a safe default for this:
its root grants `Users` create-file and create-directory rights, and `CREATOR OWNER` receives
full control of whatever it creates. If an unprivileged process can replace or shim the
executable at an AV-excluded path, the exclusion we added to prevent runtime problems becomes a
way to run arbitrary code unscanned, on every managed endpoint, as LocalSystem.

This is the actual justification for the repo's full-rigor tier. The traceroute logic is
low-stakes; the install path is not.

**Open:** whether this ACL enforcement belongs in this project's installer or in a shared
`ETP\apps` provisioning step used by every tool that installs there. The shared option is
better if more than one tool needs it, and `ETP\apps` already has other occupants.

---

## 2026-07-29 — Two-layer delivery: CLI plus a thin RMM wrapper

**Decision:** The product is the CLI. The Datto RMM component is a separate thin
PowerShell/batch wrapper that invokes it, translates the exit band, and emits warning markers.
The wrapper never reimplements traceroute logic.

**Why:** Datto components must be PowerShell or batch, but may invoke any executable bundled
alongside the script in the same working directory. That keeps the diagnostic logic in tested
C# rather than in an untestable script, and keeps the CLI usable outside RMM entirely.

**Superseded in part:** an earlier draft of this entry proposed bundling the executable with the
component. That is now rejected on antivirus-exclusion grounds — see the install-once decision
above. The wrapper instead bootstraps against a fixed canonical path.

SHA-256 verification is still required, because the wrapper installs the executable rather than
merely finding it there. Verify before writing to the canonical path, not after.

---

## 2026-07-29 — Repository is PRIVATE (reverses the earlier public decision)

**Decision:** `ExactDoug/rmm-traceroute` is a **private** repository. MIT license and
`THIRD_PARTY_NOTICES.md` are retained so it can be opened later without rework.

**Why:** The handoff §2.1 recommended public, and an earlier entry here agreed on the grounds
that public repositories get branch protection free. That reasoning was cost-driven and it was
outweighed once the delivery model was settled: this repository now documents the absolute
filesystem path that is excluded from antivirus behavioral protection on every managed endpoint,
the reason for the exclusion, and the ACL that guards it. That is operational detail worth
keeping to ourselves regardless of the code being unremarkable. `doc/ref/development-handoff.md`
is also marked "Prepared for: Internal development environment."

**Consequences:**

- **Branch protection now depends on the GitHub Pro subscription**, so this project no longer
  tests Tier 1 independently of it. Until protection is enabled, CI produces a red X that can be
  merged past — advisory, not a gate. Enable protection on this repo as soon as Pro is active.
- If the tool is ever released publicly, split first: code and CLI documentation to a public
  repo, install path and exclusion rationale stay private (or move to
  `../n-able-nsight-bd-mav/`, where that material already lives).

**Rejected:** public with the operational specifics redacted — the specifics are load-bearing
for anyone maintaining the deployment, and a split-brain doc set diverges.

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
