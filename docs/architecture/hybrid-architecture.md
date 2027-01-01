# Hybrid architecture — Windower addon + native memory, by design

Status: **current architecture, deliberate.** Cure-Please reads game state through
FFXI.Memory (part LuaCore-anchored, part FFXiMain-anchored) and exchanges events
and actions with the game through the CurePlease3 Windower addon. This doc is
the design rationale and the long-term shape. The offset-level detail lives in
FFXI.Memory/docs/windower-dependency.md (dependency map + removal plan) and
FFXI.Memory/docs/maps.md (offset provenance).

## The decision

"Hybrid" means each data flow uses the strongest channel available for it:

| Flow | Channel | Why |
|---|---|---|
| State reads (HP/MP, buffs, party/alliance, recasts, master levels, …) | **Memory** via FFXI.Memory | Polling is continuous; lua→app latency on every tick is the net-lag we want to avoid. Reads are idempotent — a stale byte fails safe. |
| Event push (cast outcomes, per-target landings, chat feed) | **Addon → UDP** (127.0.0.1:19771/19770) | Events are inherently push, not poll. The addon sees them the frame they happen; memory would need high-rate polling and still miss transients. Name-keyed protocol v2 (multi-instance safe), wrapped in a per-application-run authentication token. |
| PL control (`/start`, `/stop`, `/pause`) | **PL outgoing text → addon → name-keyed UDP** | Only the PL client's own outgoing text is captured; incoming chat and anonymous command packets never control a tab. |
| Action commands (`/ma`, `/ja`, items) | **App → game input** via Windower shared memory (`TrySendString`) | The client executes them as if typed; server sees normal player input. Busy/unavailable channels return an explicit failure instead of silently dropping the command. |
| In-game alerts to the user | **App → `//cp3 log` → `add_to_chat`** | Client-side chat-log write only. Never `/echo` — that round-trips the FFXI server (outgoing chat packet 0x0B5). |

## What we verified before committing to this

- **No detours anywhere in the lineage.** The 2020 EliteAPI was pure
  ReadProcessMemory/WriteProcessMemory on data structures (full site table in
  Dism getter_semantics.md); its single code-execution case (SetTarget's
  remote-thread thunk) was replaced in FFXI.Memory by a direct target-index
  write. Windower's Hook.dll detours; neither EliteAPI nor we ever did. A
  native-reads future is therefore an offset-mapping exercise only — no hook
  infrastructure to rebuild.
- **2020 EliteAPI's fixed offsets went stale** — the failure mode that pushed
  us to LuaCore anchoring. Every native offset we add must be signature-scanned
  or live-verifiable, never a bare constant without provenance.
- **Master levels are natively readable** (u8 array at FFXiMain+0x9CE2C0,
  job-id indexed; live-verified on 3 clients 2026-11-16) — proof that
  post-2021 client additions are still findable in FFXiMain without Windower.
- **The game reports effective sub-job level** (ML-raised cap baked into the
  party/player structs), so consumers never need ML math for level gates.
- **Alliance layout live-verified**: 18-slot party struct, slots 0-5 own
  party, TargetIndex = member's own entity index (legacy docs were wrong).

## Phases

**Phase 0 — now (Windower required).** Player struct, bags, recasts, masks are
LuaCore-anchored; commands via Windower MMF; events via the addon. Ship
Cure-Please in this state.

**Phase 1 — native reads.** Port the LuaCore-anchored reads to sig-scanned
FFXiMain structures, in the order listed in windower-dependency.md (buffs →
recasts → masks → bags). Each port: sig-scan + live probe verification on
multiple clients + provenance entry in maps.md. FFXiMain offsets break on
monthly client updates — that is the accepted trade, mitigated by signature
scans and the SmokeTest harness; LuaCore reads remain as fallback until a port
proves stable across a client update.

**Phase 2 — native SendString.** The client has a native text-input buffer (the
2020 EliteAPI wrote to it). Until this lands, *casting* stays Windower-only even
with all reads native. This is the true cut-over gate for a Windower-free
build.

**Phase 3 — provider split.** Introduce a provider interface behind GameMemory
(Windower / native / maybe AshitaCore) only when a second provider actually
exists — no speculative abstraction before that.

**Stays event-driven regardless**: cast outcomes, landing reports, chat feed.
Even fully native reads can't replace a push channel for these; on a bare
client this becomes a small injected/shim component or an Ashita addon — the
protocol (name-keyed, UDP) stays identical.

The cast bar is never an outcome source. A spell with no correlated Started event
returns Unknown after four seconds. Once Started arrives, the completion wait is
the resource's quarter-second cast-time value divided by four, plus configured grace
and a three-second packet allowance (20 seconds remains an absolute cap). Fast Cast
and other reductions are deliberately not modeled; the base is only an upper bound.
Started or Finished disproves an earlier stray rejection; a rejection after Started
cannot fail the in-flight cast. The local client's exact `Interrupted!` message is a
caster-keyed interruption fallback when no completion action packet arrives. Failure-only
diagnostics use a fresh snapshot and include PL and target identity, status/range, MP/recast,
freshly sampled movement, addon health, command acknowledgment, and timestamped recent raw
cast events. Self-target coordinates come from the validated PL record rather than an entity
placeholder. Health uses recent sender-keyed packets for the specific PL, not a stale attach
handshake, anonymous packets, or another tab's traffic. While the PL
keeps moving, spells defer across fresh engine snapshots with one rate-limited message
rather than producing three-second NotStarted retry loops. The final settle check always
refreshes position before evaluating its 500 ms timer. Completed removals verify the
intended debuff against fresh state before repeating; item removals use a five-second
verification window so a stale Silence read cannot consume duplicates. Three persistent
or clear/reapplied removal reports within 15 seconds suppress that spell/debuff pair for
30 seconds both per character and across the party, so a party-wide aura cannot sustain
an Erase loop. At the configurable PL safety threshold (60% HP by default), an available
direct PL cure suppresses routine Erase candidates while other removals remain eligible.
Emergency commands log their dispatch-time PL HP, active locks, and every cure tier's
readiness. Full incapacitation and an injured PL with no eligible cure also produce
rate-limited diagnostics instead of silent gaps.

Below the emergency tier, Convert goes before every action except Doom removal. When the
swap would land in emergency HP it is offered only from healthy HP, while stationary, with
the configured minimum HP left and a castable self-cure; it is dropped whenever that cure
could not be sent. Minor removals (severity below 0.80) and their prep abilities wait while
a cure is available for a member at or below the serious-HP threshold (50% by default).
PL and per-player buffs may not spend the MP reserve (20% by default); self Refresh is
exempt, and only Convert's minimum is kept back while Convert is ready.

Curaga still requires its configured number of selected, same-party members below its HP
threshold within casting range and a 10-yalm AoE cluster. Its score weights each
covered member's urgency by that member's own monitored/high-priority multiplier. The top
member counts in full and the others together add at most the group's worst raw urgency, so
two useful recipients can outscore a single cure but many lightly hurt members cannot
outrank Doom removal. A cluster covering anyone at or below the emergency-HP threshold
competes in the emergency tier; there only the emergency members count toward the score,
and the spell tier is sized from the largest HP loss among them. If only an undersized
fallback tier is castable, the Curaga is offered as a routine action. Accession preparation
is never an emergency action, and it is dropped while its follow-up cure is blocked by
silence, spell suspension, or target quarantine. Rate-limited evaluation logs
report reachable/in-zone counts, coverage, center, score, and emergency status; emergency
arbitration logs a deferred Curaga's score alongside the selected action.

CurePlease3.lua remains the only packet decoder. Its `casting4` feed correlates cast
start/finish/interruption/rejection by caster and spell and includes the raw action
category and param. Only one completion event is sent; the app also suppresses the
legacy duplicate emitted by older addons and accepts casting3/casting2/casting input.
Name-keyed `ack` reports prove Windower saw an outgoing command, and name-keyed `rejected`
reports preserve the client's plain-text rejection reason. Neither is completion evidence.
GearSwap consumes outgoing text and injects its own action, which downstream addons see as
`blocked=true`; CurePlease3 v2.5 still acknowledges that command receipt and leaves execution
proof to action packets. The `version` handshake reports the addon version. Ten actions without any acknowledgment
log a degraded-health warning with that version, and a later acknowledgment logs recovery.
Three Unknown spell results with no acknowledgment or action event quarantine that target
for 30 seconds without blocking other targets. Three recent failures across at least two
targets suspend spells for ten seconds; job abilities and items remain eligible, and fresh
acknowledgment or confirmed action evidence recovers delivery. An unqueued shared-memory
send triggers the spell suspension immediately. Player-data outages and lifecycle/zone
resets clear stale circuit state.

`action3` adds target server id, result code, message id, and
landed/resisted/no-effect/immune/unknown outcome for each recipient. The .NET listener
parses that typed UDP payload but never decodes game packets. Bard plans use these
reports for reconciliation: completion alone does not prove an enemy debuff landed,
and unknown target outcomes never become dispel, immunity, or overwrite evidence.
`action2` name-only reports remain a compatibility fallback.

## Risks and honest costs

- **Monthly client updates** can break every FFXiMain anchor at once. Windower
  absorbs that treadmill today; going native means owning it. Mitigation:
  signature scans (not bare offsets), SmokeTest verification, and keeping the
  LuaCore path compiled in as fallback until a native port survives an update.
- **LuaCore layout fragility** (accepted today): ctx sub-struct offsets are
  fixed values; if LuaCore changes, re-derive from its `get_*` function bodies
  (Dism luacore_re/ has the access-site dumps).
- **Two channels to keep alive**: memory anchors AND the addon protocol. The
  protocol is versioned (v2 name-keyed); parsers accept v1 fallbacks, so old
  addon/new app combinations degrade gracefully.

## Related docs

- FFXI.Memory/docs/windower-dependency.md — dependency map + removal plan (offset level)
- FFXI.Memory/docs/maps.md — offset provenance, live-verification notes
- [Multi-instance design](multi-instance-design.md) — name-keyed protocol rationale, tabbed future
