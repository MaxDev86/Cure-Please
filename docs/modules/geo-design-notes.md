# GEO Support — Design Notes

Cure-Please sends ordinary `/ma` and `/ja` commands and observes game state through
FFXI.Memory and the addon. It does not inject or read packets in the application,
manage equipment, or use cast-bar data to decide whether a spell completed.

The governing implementation contract is the agreed Gemini4 GEO v3.1 specification,
with two clarifications:

- Spawn grace, verification, pending-spawn, and retry windows are anchored to **result
  receipt**, not command dispatch. Dispatch time is retained for diagnostics.
- `Stop` and `Pause` clear only the active attempt. Zone, detach, shutdown, profile,
  settings, monitored-character, and PL-death resets clear the full GEO state.

There are no GEO UI changes; the existing settings are sufficient.

GEO main is required for Geocolure placement, luopan management and enmity assist, Entrust,
and Radial Arcana. Sub-GEO is limited to self-Indicolure upkeep. The shared capability
filter also rejects `Geo-` candidates when GEO is not the main job.

## Observation contracts

### Pet and luopan identity

`GameSnapshot.Pet` carries read validity, entity index/server ID, name, HP, XYZ,
entity type, race, spawn flags, raw Face diagnostics, and this classification:

- `NoPet`: a successful read confirmed pet index zero.
- `VerifiedLuopan`: a resolved owned entity named `Luopan` (case-insensitive) with
  entity type 2 and a nonzero server ID.
- `OtherPet`: any other valid owned pet.
- `Unknown`: a read exception, failed entity resolution, or zero server ID.

Face is deliberately not a classifier: live Geo-Regen and Geo-Fury luopans had Face
values 2856 and 2850. Live comparisons covered both luopan types, Carbuncle, a wyvern,
an automaton, and the jug pet VivaciousVickie. No-pet was also verified after Full
Circle. A genuine pet-read exception was not reproduced; its fail-safe path is covered
offline.

`Unknown` is non-authoritative. It blocks placement and management but never clears
per-luopan metadata. `OtherPet` also blocks all luopan placement and management.
The legacy `PetIndex`, `PetHealthPercent`, and `PetDistance` snapshot fields remain as
compatibility data only; `GeoModule` uses `GameSnapshot.Pet`.

### Target snapshots and pre-dispatch validation

`GameSnapshot.MonitoredTarget` comes from the monitored process target API and is
resolved by exact server ID in the PL entity array. Live verification confirmed that
different targets remain distinct, matching targets resolve to the same server ID and
entity index, and clearing the monitored target does not alter the PL target.

GEO candidates opt into engine-owned fresh validation with target server ID, expected
zone, 3D range, and resource valid-target mask. Immediately before dispatch the engine:

1. Reads fresh PL XYZ/zone.
2. Re-resolves the exact target server ID.
3. Rejects dead, inactive, wrong-zone, wrong-type, coordinate-invalid, or out-of-range
   targets.
4. Rejects enemy commands with `AmbiguousDuplicateEnemyName` when multiple living,
   hostile, in-range namesakes exist.
5. For enemy-targeted GEO spells, selects the exact validated entity, verifies the PL's
   current target server ID, and sends `/ma "spell" <t>`. Enemy names are never used as
   chat-command targets. Target-selection failure sends no command.

A validation or target-selection failure invokes neither `OnActionDispatched` nor
`OnActionExecuted`. No active GEO attempt is created. Other modules' candidates retain
their existing behavior unless they opt into this metadata.

## Decision pipeline

`GeoModule.AddCandidates` performs observation reconciliation, builds a read-only tick
context, and offers at most one candidate. Offering a candidate changes no persistent
action intent, so losing arbitration is harmless.

The engine assigns every GEO offering a fresh attempt ID. `OnActionDispatched` ignores
non-GEO owners and captures the winning attempt's action, target, related enemy/pet or
Entrust recipient, dispatch time, current luopan ID, bound Entrust intent, and BoG state.
`OnActionExecuted` ignores mismatched owners, candidate attempt IDs, and result attempt
IDs. The matching active attempt is cleared after handling, including `Cancelled`.

BoG and Ecliptic Attrition therefore belong to the luopan observed at dispatch, not to
whatever buff or pet happens to exist when a delayed result arrives. A verified new
luopan observed before the result still inherits dispatch-time BoG without creating a
second placement window.

## Priority order and scoring

Base score is `Priorities.GeoWeight`.

1. **Radial Arcana** — base +5; enabled independently of luopan placement, requires a
   verified luopan within 9 yalms and MP at/below the configured threshold.
2. **Entrust and its bound Indi** — entrusted Indi is base +15; the prep JA is base.
3. **Self Indi upkeep** — base.
4. **Offensive hate probe** — base.
5. **Placement and management** — active-BoG Geo placement is base +10; Life Cycle is
   base +5; Full Circle, Dematerialize, Ecliptic Attrition, normal Geo, and prep JAs are
   base.

Emergency cures and higher-priority modules remain free to win arbitration.

## Entrust intent

Entrust never casts merely because buff 584 is visible. The JA candidate carries the
configured spell and validated own-party recipient into dispatch. A `Success`, `Timeout`,
or `Unknown` result creates an intent from that dispatch metadata; uncertain outcomes
create a provisional intent.

- Verification lasts 4 seconds from result receipt.
- Observing buff 584 promotes a provisional intent and binds the cast to the recorded
  spell and exact recipient server ID.
- The entrusted spell cannot be redirected by later settings edits.
- Recipient death, invalidation, or range failure holds only the entrusted cast; self-Indi
  remains suppressed while non-Indi GEO work can continue.
- Successful entrusted Indi or buff loss clears the intent. After success, a briefly lingering
  Entrust buff has up to 4 seconds to clear without being misclassified as unknown intent;
  self-Indi remains held during that grace period.
- A verification timeout clears the intent and applies a 5-second prep backoff.
- `Interrupted`, `NotStarted`, `SendFailed`, and `Cancelled` create no intent and retry
  after 1.5 seconds.
- Buff 584 without an intent produces `UnknownEntrustIntent`: self-Indi and duplicate
  Entrust are suppressed, the intent is not guessed, and non-Indi work continues.

The Entrust recipient is the explicit setting, then the monitored character. There is no
implicit `<me>` fallback. An explicitly configured valid self recipient remains valid.

## Blaze of Glory and Geo spawn reconciliation

Blaze of Glory `Success`, `Timeout`, and `Unknown` enter a 4-second verification window.
Geo placement is held during verification. Observing buff 569 activates BoG; a timeout
without the buff clears pending state and permits normal placement, with bounded retry
for the JA.

Geo placement captures BoG at dispatch. `Success`, `Timeout`, and `Unknown` create a
pending-spawn window expiring at **result +6 seconds**. The result +2.5-second grace is
only a duplicate-suppression diagnostic interval; it does not shorten the six-second
window.

- A new verified luopan before expiry reconciles the attempt and transfers the captured
  BoG flag to that luopan.
- Expiry is unconditional during `NoPet`, `Unknown`, or `VerifiedLuopan`.
- A late pet never inherits expired BoG metadata.
- If no pet exists at expiry, placement retries after the expiry +3 seconds. Delayed ticks
  do not extend this to an unbounded `late tick +3 seconds`.
- Rejected, interrupted, send-failed, and cancelled casts create no pending spawn.

A BoG-spawned luopan uses the 45% HP threshold for Dematerialize and Ecliptic Attrition;
other luopans use 90%.

## Targeting and enmity

Engaged enemy names are split on semicolons, commas, or newlines and trimmed. Name lookup
is case-insensitive and treats FFXI's `・` separator as an ordinary space, so a configured
`Glowering Ladybug` matches entity/action data containing `Glowering・Ladybug`. A named
engagement requires a valid nearby engaged hostile. With no name list, offensive target
selection is monitored-first, then local, always by exact server ID.

With hate assist enabled, the configured hate player's engaged target becomes
authoritative:

- Blank name list: the hate target is used even when monitored and local characters are
  idle.
- Non-empty name list: hate and placement targets must have equal server IDs; a name-only
  match is insufficient.
- Missing, invalid, or mismatched targets fail closed for offensive placement.

A blocking probe is required for a new enemy or a fresh bubble. Periodic probes are
optional while a verified luopan exists. Only a correlated successful hate result updates
the enemy ID, confirmation time, and per-bubble hate state. If a required blocking probe
cannot be offered, placement and Full Circle are suppressed, but Life Cycle and other
survival work remain available. Periodic-probe failure does not block management.

Hate and entrusted Indi ranges come from spell resources with a 20.5-yalm fallback. Geo
placement uses 20.5 yalms; Radial Arcana uses 9 yalms. Enemy-targeted commands carry the
exact ID through validation and native target selection, then use `<t>`. The candidate keeps
the enemy's real name for diagnostics, correlation, and duplicate-name safety.

## Active luopan management

With a verified luopan and no pending removal:

1. **Full Circle** reclaims an off-position luopan when its anti-thrash gates pass.
2. **Life Cycle** runs at pet HP 5–30% and PL HP at least 90%.
3. **Dematerialize** requires engagement, the applicable healthy-HP threshold, and no
   buff 518.
4. **Ecliptic Attrition** requires engagement, the applicable healthy-HP threshold, no
   buff 516, and no prior correlated success for the same luopan server ID.

Full Circle requires the fight anchor to remain within a 0.5-yalm movement delta for at
least 2 seconds. It triggers at 10 yalms, retains off-position state through 8.5–10 yalms,
and resets at 8.5 yalms. Success starts a 10-second cooldown.

Full Circle and Radial Arcana success share a 5-second pending-removal window. It
suppresses placement and all management until confirmed `NoPet` or timeout. `Unknown`
pet data cannot complete removal early.

## Outcomes and lifecycle

- `Interrupted`, `NotStarted`, `SendFailed`, `Cancelled`: no success intent; 1.5-second
  retry.
- `Timeout` and `Unknown`: no ordinary success commit; bounded retry plus the specific
  Entrust, BoG, or Geo-spawn reconciliation described above.
- Repeated uncertain outcomes do not permanently session-disable a spell.
- Confirmed luopan loss or a changed verified luopan server ID resets per-bubble hate,
  Ecliptic confirmation, BoG inheritance, and Full Circle off-position state. `Unknown`
  never causes this reset.
- `Stop` and `Pause`: clear only the active attempt.
- Zone change, `Detach`, `Shutdown`, `ProfileLoad`, `SettingsChanged`,
  `MonitoredCharChanged`, and `BRDDeath`: clear active, pending, target, hate, prep, and
  per-luopan state. If Entrust remains visible afterward, it reconciles as unknown intent.

## Settings and verification

Existing `GeoSettings` remain unchanged: master enable, Indi and engagement gate, luopan
placement and engagement gate, beneficial/offensive targets, BoG, Ecliptic Attrition,
Dematerialize, Life Cycle, Full Circle, Entrust spell/target, Radial Arcana/threshold, and
hate spell/player/mode/refresh. Legacy import continues to map the old combo indices and
split the dual-purpose luopan target into beneficial and offensive settings.

Offline verification includes all 40 specification acceptance cases plus stale-result and
early-pet races. The full custom harness and Release build must pass before publishing.
Live Phase 5 GEO behavior checks are still required; passing offline tests does not claim
live Entrust recipients, BoG thresholds, hate pulses, multi-floor placement/removal,
duplicate-name dispatch, or main/sub GEO behavior has been reverified in-game.
