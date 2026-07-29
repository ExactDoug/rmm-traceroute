# RMM-Traceroute

Fast asynchronous traceroute and path-quality diagnostics for Windows RMM automation.

A headless .NET Framework 4.8 command-line tool that discovers a route by dispatching
TTL-limited ICMP probes concurrently rather than sequentially, measures the destination
independently of intermediate hops, and reports conservatively — because a router that
deprioritizes ICMP replies is not a router dropping your traffic.

**Status: pre-implementation.** Specification and acceptance criteria are in `doc/`. No code yet.

## Why

`tracert` probes TTLs one at a time and stalls at silent hops. `pathping` takes minutes. Both
emit localized human-readable text that is awkward to parse, and both invite the same
misreading: treating intermediate ICMP response loss as end-to-end packet loss.

## Planned usage

```
rmm-traceroute.exe trace example.com --json
rmm-traceroute.exe analyze example.com --samples 20 --tcp-port 443
```

## Documentation

| File | Contents |
|---|---|
| `doc/spec.md` | Problem, scope, acceptance criteria, rigor tier |
| `doc/plan.md` | Phased implementation plan |
| `doc/decisions.md` | Decisions and their rationale, plus what is still open |
| `doc/ref/development-handoff.md` | Full design research (3,400 lines) |
| `AGENTS.md` | Agent and contributor operating rules |

## License

MIT. See `LICENSE` and `THIRD_PARTY_NOTICES.md`.
