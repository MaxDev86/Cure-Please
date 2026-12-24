# BRD Support — Design Notes for the Port

**Standing design rule (whole app, not just BRD): Cure-Please sends actions;
it never manages gear.** The decision layer reads game memory and emits
`/ma` / `/ja` (and at most `/target`) commands; equipment is owned by the
player's client-side tooling (typically a GearSwap lua). Reproducing
GearSwap would require packet reading *and* injection — out of scope
permanently. Consequence for instruments: the user declares which
instruments they own (`BardSettings.OwnedInstruments`) and we trust their
lua to equip the right one per song; the live equipped slot is only a
fallback signal for players without GearSwap, never an override — equipped
state at decision time is transient GearSwap *output*, not input.

Design reference:
[Obamiwannabuffya: A Bard Guide by Funkworkz (BG-wiki)](https://www.bg-wiki.com/ffxi/Obamiwannabuffya:_A_Bard_Guide_by_Funkworkz)
(major update 2022-11-23). This file distills the bot-relevant mechanics so
the design does not depend on the live page. Gear-set content of the guide
is out of scope (the player gears the character; the bot sings).

## Non-negotiable packet rules

- **NEVER use the cast bar to decide whether a spell started, finished, or was
  interrupted.** Fast Cast, song cast-time reductions, and Troubadour make its
  ramp unreliable and can leave stale progress after the spell has landed.
  Completion authority is the CurePlease3 addon's `0x028` action feed, using
  `CUREPLEASE_casting4_<caster>_<spellId>_<outcome>_<category>_<param>`:
  category 4 = finished, category 8/9 / 24931 = started, / 28787 = interrupted,
  and other params = rejected. Start/reject packets take the spell id from the
  target action. A rejection gets 1.5 s for a subsequent start or finish because
  GearSwap duplicate commands can produce a stray reject first; a rejection after
  Started is ignored. Unrelated spell ids are ignored, and legacy duplicate
  completion events are suppressed. The addon also maps local rejection text (cast
  lockout, range, target, silence, MP, ability/item rejection) to a caster-keyed rejection
  with spell id 0 and a plain-text reason for commands that never start. An exact local
  `Interrupted!` message resolves a started cast when its completion packet is missing.
  Outgoing /ma, /ja, and /item acknowledgments prove only that Windower saw the command;
  they never replace action-packet evidence. GearSwap's consumed-text `blocked=true` still
  acknowledges receipt because GearSwap injects the action itself. Ten actions without any acknowledgment log
  a degraded-health warning, and a later acknowledgment logs recovery. Interruptions hold
  the next action for 2.2 s; rejected casts get the same total recovery window including
  the 1.5 s disprove period. No matching start within 4 s returns `Unknown` for a short
  retry instead of stalling for 20 s. Once started, the wait is base cast time + grace +
  a three-second packet allowance, bounded by 20 s, and returns `Unknown`, never a
  genuine-failure strike: BRD uses a short reconciliation delay, then live buffs and
  recasts decide whether the spell landed or should be retried. Failure logs include
  acknowledgment state and timestamped recent raw events.
- Singer (`D:\FFXI\Windower4\addons\Singer`, source files only, not the zip)
  follows the same packet-driven principle: 1.2 s after issuing a command and
  its configurable 4 s default after a completed song. It does not wait for a
  cast-bar idle state. Cure-Please retains its engine queue and a configurable
  General grace period after every completed spell (default 0.4 s)
  instead of copying those fixed delays.
- Exact local buff expiry timestamps come primarily from the client's 192-byte
  memory block: 32 u16 ids followed by 32 u32 timestamps on the 60 Hz Vana'diel
  clock. `FFXI.Memory` resolves the block from the client's unique buff-getter
  signature and preserves duplicate ids for same-family songs. Local packet `0x63`
  supplies the same data as a fallback: the addon converts it using Singer's
  Vana'diel/Unix epoch formula and sends
  `CUREPLEASE_bufftimes_<name>_<buffId:remainingSeconds,...>`. A valid empty memory
  block suppresses stale fallback timers; an unavailable block selects the addon.
  PL refresh decisions use exact remaining time when present. Party packet `0x076`
  contains no timestamps, so other recipients use the configured landing-time
  estimate and refresh margin.

Legacy state: bard code in `legacy/Form1.cs` is partial and buggy
(see ../research/legacy-assessment.md section 2, findings 5–7: wrong-name song guards,
one-song-per-tick `else if` recovery, songs counted on the monitored player
instead of the bard). Replace wholesale with a real song engine; keep only
the config *concepts* (song1–4 slots, dummy songs, clarion song,
pianissimo targets already exist in legacy Form2).

## Song slot model (core mechanic the engine must implement)

- Base: **2 song slots** per character.
- **Clarion Call** adds a 3rd slot. Clarion Call songs *always take the
  third slot*.
- Instruments granting extra songs (Daurdabla, etc.) take the **4th/5th
  slots**, or 3rd/4th when Clarion Call is not active.
- **Overwrite rule:** singing on a character already at max songs
  overwrites their **lowest-remaining-duration** song.
- **Exception:** re-singing a song already on the target overwrites *that
  song* regardless of remaining duration or potency (no "has no effect"
  message). This is what makes refresh-by-resing safe.
- Consequence: slot position cannot be freely re-applied — if the "second
  slot" song was dispelled from a 5-song character, re-singing it without
  the right ability/instrument active overwrites the lowest-duration song
  instead. The engine must track *which ability/instrument produced each
  slot*, not just which songs are present.

## Job abilities and how the engine should sequence them

- **Troubadour** — 1.5x cast time, doubles song duration, adds accuracy
  (5/5 = elemental-seal-level accuracy). JP: +20 s song duration.
- **Nightingale** — reduces song cast/recast; 5/5 = 100% Quick Magic.
  Stacks with Troubadour ("NiTro") — the standard pre-buff combo.
- **Marcato** — boosts next song; typically paired with Honor March
  (naturally longest song when Marsyas-equipped).
- **Clarion Call** — extra song slot (see above); JP: +40 s song duration.
  Clarion songs can be kept up indefinitely by resinging before they wear.
- **Soul Voice** — doubles song effects; ~3.5 min duration with relic +2
  body. Stacks with Song+ gear/merits.
- **Pianissimo** — single-target song, **5 s recast**. The tool for
  individual top-ups and dispel recovery.
- **Tenuto** — keeps a song on the bard (e.g. Ballad for MP), 5 s recast;
  use before singing on others.

## Durations & timing (for the bot's refresh model)

- Party buff songs last ~3 minutes flat with no bonuses; Carnwenhan
  (Mythic) extends by 50% (→ ~4:30); Troubadour doubles; Song+ gear and
  Song-Effect-Duration gear extend further. **No known cap.**
- Songs differ in length from each other depending on per-song Song+ gear
  and Marcato pairing — the engine cannot assume uniform durations.
- **Miracle Cheer** (Mog Bonanza instrument): all songs fixed at 15 min,
  does not stack with other duration gear; with Soul Voice + Clarion Call
  and a re-apply pass before SV wears (~20 s), party SV durations reach
  ~18 min.
- The guide explicitly warns third-party timers are unreliable (gear not
  picked up, lag). The bot tracks conservative duration estimates per recipient
  and refreshes with margin rather than trusting external timers. Estimates apply
  Troubadour to every song, but Soul Voice/Marcato duration multipliers only to
  Hymnus, Mazurka, and Scherzo. Exact local memory/packet timers override estimates.
- Relevant existing API surface: party-member song buffs are visible in
  buff data (same mechanism as debuff tracking — addon packet 0x076 today;
  see ../research/legacy-assessment.md section 3). Duration remaining is NOT in buff
  data → estimation is unavoidable.

## Recommended buff sequence (from the guide's walkthrough)

Full-party buff (NiTro active):
1. Nightingale + Troubadour
2. Sing in order: **Minuet IV → Minuet V → Minne V → Victory March →
   Marcato + Honor March** (DDs first for max damage potential)
3. **Pianissimo Minne IV → Pianissimo Ballad III** on the tank
4. **Pianissimo Ballad II → Pianissimo Ballad III** on supports (or Etudes
   etc. as configured)

Dispel/death recovery (per affected character only — never re-dummy the
whole party):
1. Pianissimo + dummy song(s) if slot structure was lost
2. Pianissimo + re-sing the lost song
3. (Guide steps assume fast-cast gear; recast gaps are negligible)

"Dummy songs" (low-value songs used to fill slots so later real songs land
in the right slot) are only needed when a character *lost* a song —
death, dispel, zone, natural expiry.

The guide's own cold-start walkthrough is a two-pass variant: sing the full
set *unboosted* in any order (the unboosted copies act as the dummies), then
NiTro and re-sing each song — each boosted copy overwrites its own unboosted
one via the overwrite-same rule, so dummy duration is irrelevant. The
implemented engine instead uses dedicated dummy songs + the
overwrite-lowest-duration rule (see below), which converges in fewer casts
but requires GearSwap to sing dummies WITHOUT the duration midcast set so
they are always the lowest-duration song on the player.

## Ranges & targeting

- AoE song max range: **9.9 yalms** (with Horn). Bot must range-check every
  intended recipient before singing an AoE song, or sing on a central
  target.
- Lullaby: string instruments = wide AoE (Horde Lullaby I: 8-yalm radius
  at 154 string skill); wind instruments = narrow fixed AoE. Single-target
  Lullaby should use Gjallarhorn/Marsyas (accuracy), not harp.
- Song debuff duration also benefits from Song Duration+ gear.

## Implemented engine architecture (V4)

The current implementation is split across `BardModule.cs`,
`BardModule.Plans.cs`, `BardModule.Maintenance.cs`, `BardModule.Recipients.cs`,
`BardModule.Enemies.cs`, `BardSongPlan.cs`, and `BardSlotPlanner.cs`. The repository's
`tests/BardTest` harness covers the pure planner and the real executor.

- **Immutable plans, persistent execution.** Rebuilds, AoE maintenance,
  single-member recovery, and Pianissimo overrides use immutable plan/step
  definitions. Runtime state tracks dispatch, execution, JA verification,
  landing verification, retry, completion, and cancellation. Losing global
  arbitration reoffers the same step without consuming an attempt; Pause,
  Stop, detach, shutdown, zone, profile changes, and BRD death cancel safely.
- **Pure per-step slot simulation.** Every rebuild/recovery step carries an
  explicit instrument role and expected next recipient state. Base, instrument,
  and Clarion provenance is retained. A final-state proof rejects unintended
  overwrites. Honor March requires Marsyas; Aria requires Loughnashade 119 II/III,
  and its slot-opening effect counts only in a valid position.
- **Canonical rebuilds.** `Middle` uses immediate NiTro and good x2 → dummies →
  remaining real songs, including the post-Clarion dummy. `First` fills all base
  slots, adds the Clarion dummy when needed, then applies Soul Voice/NiTro before
  the real pass. Sequential dummy reuse is allowed; simultaneous dummy slots
  require distinct names. Dummies are never used for routine maintenance.
- **Conservative maintenance.** Same-song refreshes require current buff evidence.
  A different song is allowed only when observed count and capacity prove that no
  overwrite is possible, or the simulator proves the overwrite. Unknown full
  capacity remains blocked with a bounded diagnostic. Clarion overflow cannot be
  reopened while Clarion Call is unavailable, and stale tracking alone never
  proves that its song is still active.
- **Full-maintenance NiTro anchor.** The BRD's desired AoE set and exact family
  timers determine a full refresh or Soul Voice upgrade pass. NiTro is offered only
  for that pass and only when both Nightingale and Troubadour are ready. Live
  recasts, including merit-reduced values, remain authoritative.
- **Correct duration mechanics.** Troubadour doubles duration. Soul Voice and
  Marcato multiply duration only for Hymnus, Mazurka, and Scherzo (2.0x and 1.5x);
  Soul Voice's ordinary-song benefit is potency, not generic duration doubling.
  Marcato is suppressed under Soul Voice and otherwise reserved for its configured
  song. Lullaby estimates use 30/60-second bases. Exact local duplicate-family
  timers are associated with tracked songs by estimated expiry order rather than
  giving every tier the family's minimum timer.
- **Per-recipient reconciliation.** `RecipientKey` uses server id plus display
  name. Alive, selected, in-party, visible, zone, and range gates are checked before
  targeted work. Zero-song and confidently known partial states can recover through
  Pianissimo plans; unknown visibility, equal counts with unknown identities, and
  uncertain displacement cannot become zero-song or overwrite evidence. Member
  death clears only that member; BRD death clears self.
- **Ordered Pianissimo continuation.** Fresh AoE plans link their configured target
  overrides so restoration cannot be indefinitely preempted. Continuations wait for
  a fresh post-AoE recipient observation. Maintenance simulates the recipient's
  actual songs and restores only an override that the pass would displace; an
  unaffected same-song refresh does not re-sing it. Intentional displacement is
  remembered to prevent immediate AoE repair loops.
- **Family-aware enemy state.** Active debuffs key by `(mob_id, family)`; cast
  history keys by `(mob_id, spell_id)`. State survives A→B→A target switches.
  Landed, resisted, no-effect, immune, and unknown action3 outcomes stay distinct:
  resists get bounded per-spell backoff, no-effect preserves a stronger tier, and
  only explicit immunity suppresses future casts. Death, expiry, zone, dispel, and
  mob identity reuse clear the appropriate state.
- **Shared engine boundaries.** All packet decoding stays in CurePlease3.lua. The
  addon sends caster/spell-correlated cast outcomes and typed per-target `action3`
  landings; `action2` remains a compatibility fallback. The cast bar is never read
  for outcomes. Songs and JAs remain ordinary candidates in the serialized engine,
  and this BRD's cures are suppressed only while its party rotation is active.

### Current limits and live-QA gates

- Three or more recipient deficits settle for two seconds and then remain safely
  blocked with a diagnostic; an automatic party-wide destructive rebuild is not yet
  implemented.
- `GameSnapshot` does not carry addon observation timestamps. Recipient freshness
  therefore distinguishes visible/unavailable data but is not a complete stale-age
  model.
- Instrument swaps, every Clarion persistence/loss case, retail slot-source behavior,
  Pianissimo displacement, and live `action3` loading still require in-game QA. Lua
  syntax cannot be checked by the .NET harness.
- Instrument-granted songs skip the known/level mask because GearSwap equips their
  instrument only mid-cast. Declared/equipped instrument capability and recast are
  the gates; repeated genuine failures disable a song for the session.
- Party packet `0x076` has no timestamps, so non-local recipients use landing-time
  estimates. Out-of-party monitored characters are never assumed to be in range.

## Singer comparison (why the design diverges)

Singer (Windower lua, Ivaar) estimates expiry from packets and a gear/JP duration
table. CurePlease observes real buff presence, uses exact local timers when
available, and retains conservative per-recipient estimates elsewhere. Its slot
planner additionally models instrument/Clarion provenance and refuses uncertain
overwrites. Singer's instrument tables predate Loughnashade; CurePlease declares
the exact stage (119 II = +1/Aria, 119 III = +2/Aria), with equipped-item reading
only as the no-declaration fallback.

## GearSwap contract (dummy songs)

CurePlease sends only /ma and /ja commands — equipment is the player-side
lua's job. Rebuild/recovery plans depend on one contract:

**Dummy songs must use the multi-song instrument WITHOUT duration gear.** Dummies
are the overwrite targets; full-duration dummies invalidate the simulation.

For the user's Mote-Include BRD lua, the named `sets.midcast['Army\'s Paeon']`
overrides equip `info.ExtraSongInstrument` without the duration set. Configure the
same dummy names in Cure-Please and declare the exact instrument stages GearSwap
can use, for example `["Marsyas", "Daurdabla (99)"]`. Ambiguous `"Daurdabla"`
and `"Loughnashade"` declarations intentionally block multi-slot plans until the
user selects a stage. Cure-Please never scans inventory to infer GearSwap behavior.
