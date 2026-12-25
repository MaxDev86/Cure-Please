# Cure-Please code review and runtime issues

Review baseline: commit `6e2f546` (`Filter Bard party song pickers`). Runtime evidence:
`cureplease-20261127.log`, covering 20:12–23:20 on November 27, 2026.
Line references below refer to the review baseline and may move as fixes land.

Priorities reflect gameplay impact, not just implementation effort. **High** means a
plausible path to death, incorrect disabled behavior, or spending a scarce AoE resource
without covering the intended recipients. **Medium** means incorrect automation,
wasted actions, or a significant functional gap. **Low** means robustness, maintainability,
or bounded operational problems.

## High priority

### H1 — Disabled cure tiers remain available to fallback selection

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/SpellBook.cs:56-75`.
- The initial tier match honors `CureTierSettings.Enabled`, but both undercure and
  overcure loops call `IsCastable` for every other tier without checking `Enabled`.
  A player can therefore disable a tier and still have Cure-Please cast it whenever
  the matched tier is unavailable.
- **Required fix:** every direct and fallback selection path must honor `Enabled`.
  Add tests for both fallback directions and for an all-disabled list.

### H2 — Curaga counts injured players outside the selected target's AoE

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/CuragaModule.cs:77-105`.
- The injured count includes everyone within 21 yalms of the PL. Curaga and an
  Accessioned cure instead affect allies within roughly 10 yalms of the spell's
  target. A group spread across the battlefield can satisfy `RequiredMembers` while
  the actual cast heals only the center.
- **Required fix:** evaluate entity-to-entity distance around every viable center,
  require the configured number of covered injured members, and preserve the existing
  PL casting-range, same-party, same-zone, alive, enabled-member, and urgency rules.

### H3 — Grouped debuff removal does not prove AoE coverage

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/DebuffModule.cs:536-552` and `628-634`.
- Candidates are grouped only by spell name. The highest-scoring candidate is retained
  and all others are discarded without checking whether those recipients are within
  the removal AoE around that target. This can waste Yagrush, Accession, or Divine
  Seal on a cast that leaves most intended recipients afflicted.
- **Required fix:** form groups around a target using entity-to-entity AoE distance.
  Keep uncovered candidates as ordinary single-target removals and only spend a prep
  ability when a qualifying AoE group exists.

### H4 — Convert can leave the PL at a fatal HP total

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/RdmModule.cs:58-61`.
- Convert is gated only by MPP, recast, availability, and Weakness. Because Convert
  swaps current HP and MP, using it at very low MP can leave the PL with almost no HP,
  especially after max-HP-changing equipment swaps.
- **Required fix:** reject dead/invalid HP states and require current MP (the post-swap
  HP) to keep the PL above the configured emergency-HP threshold. Document the guard
  in the Red Mage settings page and test boundary, dead, and invalid-max-HP cases.
- **Follow-up:** that guard blocked Convert at its default threshold on most characters.
  A swap into emergency HP is now allowed with a minimum HP and a ready self-cure.

## Medium priority

### M1 — One pending cast-event slot can lose a completion or rejection

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/CastingService.cs:109-120`.
- A later start/rejection could overwrite a finished event before the 50 ms watcher
  consumed it. The cast then waited or retried despite a known outcome.
- **Resolution:** ordered, locked queues preserve cast events and action completions;
  stale events are cleared immediately before dispatch instead of sharing one slot.

### M2 — Job abilities and items report success without execution evidence

- **Status:** Fixed in code; Release build and regression harness passed. In-game packet verification remains pending.
- **Code:** `src/CurePlease/Core/CastingService.cs:217-239` and `254-283`.
- `SendCommand` followed by a 2.5-second delay was treated as Success without action
  packet, buff, recast, item-count, or other execution evidence.
- **Runtime evidence:** Accession was reported successful at 21:34:17 and again at
  21:34:30, and at 23:15:32 and 23:15:44, without the expected follow-up Regen between
  the paired attempts. Similar pairs occur around 21:35.
- **Resolution:** CurePlease3 forwards matching category-5 item and category-6/14/15
  ability action IDs. Items require their matching packet. Abilities accept a matching
  packet, their expected buff, or a fresh zero-to-positive recast transition; an already
  running shared stratagem recast is not evidence. Unverified attempts return Unknown.

### M3 — Bard immunity handling is unreachable

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/AddonListener.cs:550-574`; consumer in
  `src/CurePlease/Core/Modules/BardModule.Enemies.cs:184-187`.
- `ClassifyActionMessage` never returned `Immune`, although the Bard enemy module handles
  that outcome.
- **Resolution:** complete-resist messages 655 and 656 now map to Immune, as verified
  against Windower's `res/action_messages.lua`; ordinary resists remain Resisted.

### M4 — Boost-CHR checks the wrong buff id

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/BuffCatalog.cs:216`.
- The entry checked buff 86 instead of 125 (`CHR Boost 2`). Legacy uses `CHR_Boost2`,
  and Windower's buff resources confirm id 125.
- **Resolution:** Boost-CHR now checks buff 125.

### M5 — Player-assigned buffs can target dead characters

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/PlayerBuffModule.cs:82-86` and `178-189`.
- The target filters omitted the alive checks used by the other support modules.
- **Resolution:** assigned-buff target lookup now rejects members with zero current HP.

### M6 — Devotion and Entrust have incomplete recipient eligibility gates

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/WhmModule.cs:138-174` and
  `src/CurePlease/Core/Modules/GeoModule.cs:200-207`.
- Party membership, alive, same-zone, and range checks were incomplete, particularly
  when the displayed roster belongs to the monitored character rather than the PL.
- **Resolution:** Devotion requires an own-party recipient. Entrust validates an alive,
  selected, same-zone, own-party, in-range recipient before both the JA and the spell;
  invalid pending casts are held instead of executing.

### M7 — An earlier same-family Bard landing can prove a later song step

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/BardModule.Plans.cs:512-524` and
  `src/CurePlease/Core/Modules/BardModule.cs:852-860`.
- `RecentlyLandedOn` tracked only family and recipient, so two songs in one family could
  be conflated.
- **Resolution:** landings retain the exact action spell ID, and step/recipient proof
  requires both the song family and that exact ID.

### M8 — Three or more deficient Bard recipients can block automatic rebuilding forever

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/BardModule.Recipients.cs:176-192`.
- The planner settled and remained blocked when at least three recipients had persistent
  deficits and no safe automatic AoE rebuild was proven.
- **Resolution:** after the two-second settle, known safe recipient states enter the
  existing per-recipient simulator and can link into a rebuild. Unknown or unsafe
  identities still refuse destructive recovery.

### M9 — Automatic profile-load failure is not retried in the same context

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Settings/ProfileService.cs:215-224`.
- `_lastContextKey` was updated before the load succeeded, so a transient failure prevented
  another automatic attempt until the context changed.
- **Resolution:** the context key is recorded only after a successful load, or for a
  no-match/suppressed context. Failed loads remain eligible for retry.

### M10 — Memory-read failures can fail open

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/GameStateService.cs:661-674` and `1143-1204`.
- Job-read failure could be treated as a valid read, while ability/stratagem recast
  failures could report ready/max charges.
- **Resolution:** unavailable job data fails spell-level checks, unknown ability recasts
  return -1, and negative stratagem recasts yield zero available charges.

### M11 — Self-cure gear-cap protection is reactive, so isolated low-value casts remain

- **Status:** Repeat-cast handling fixed in code; Release build and regression harness passed. The first mismatch remains inherently reactive; in-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/CureModule.cs:296-331` and `397-426`.
- The guard measured HP immediately after completion and suppressed another non-emergency
  self-cure after less than half the reported deficit was restored. Aftercast idle gear
  could overwrite the healing-set max-HP observation.
- **Runtime evidence:** Cure V restored 139 HP against a 744 HP deficit at 20:27:35,
  0 HP against 685 at 21:29:42, 308 against 962 at 22:53:41, and 95 against 700 at
  23:07:59. The follow-up suppression messages show that the anti-spam guard did engage.
- **Resolution:** the cast watcher samples max HP immediately and every 50 ms while the
  command is in flight. A successful self-cure learns the lowest valid in-cast value,
  preferring it over aftercast idle gear; later non-emergency deficit estimates use that
  healing-set ceiling, while emergencies retain the direct HP deficit. The first-ever
  equipment mismatch can still produce one oversized cure without a verified GearSwap
  set feed, but the learned cap prevents the repeated oversized-cast pattern.

## Low priority

### L1 — Sublimation MP arithmetic can underflow

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/Modules/SchModule.cs:120`.
- Unsigned subtraction was unsafe when current MP exceeded MPMax during gear/status transitions.
- **Resolution:** recovery computes a zero deficit unless MPMax is greater than current MP;
  a transient MP-over-max reading can no longer trigger Sublimation.

### L2 — Numeric settings validation is incomplete

- **Status:** Fixed in code; Release build and regression harness passed.
- **Code:** `src/CurePlease/Settings/SettingsService.cs:165-196`.
- Not every numeric field was range-checked or normalized consistently.
- **Resolution:** load, save, adopt, and legacy import now share finite/range validation
  for engine and addon limits, percentages, group sizes, scoring weights, buff/song
  durations and ranges, charge reserves, HP/MP thresholds, and Perpetuance. Negative
  grace periods retain the existing safe-default behavior.

### L3 — UI log grows without a bound

- **Status:** Fixed in code; Release build and regression harness passed. Interactive verification remains pending.
- **Code:** `src/CurePlease/InstanceView.xaml.cs:941-949`.
- Long sessions continually increased memory and rendering cost.
- **Resolution:** the visible log retains at most 2,000 lines and batch-trims to the
  newest 1,000 when full. Rolling file logs remain untouched.

### L4 — Auxiliary windows can outlive their instance tab

- **Status:** Fixed in code; Release build and regression harness passed. Interactive verification remains pending.
- **Code:** `src/CurePlease/InstanceView.xaml.cs:290-316`.
- Character Info and buff popup windows were not explicitly closed during tab shutdown.
- **Resolution:** shutdown closes those windows and clears their references before
  engine/client cleanup; a window-close failure is isolated from the remaining cleanup.

### L5 — Regression tests are outside the repository and solution

- **Status:** Fixed; Release solution build and in-repository harness passed.
- **Code:** `CurePlease.slnx:1-5`; `docs/modules/bard-design-notes.md:163-164`.
- The comprehensive harness previously lived only in `D:\Code\tmp\BardTest`.
- **Resolution:** `tests/BardTest` now contains the harness, uses a project reference
  instead of absolute DLL paths, and is included in `CurePlease.slnx`.

### L6 — Inventory cache is not invalidated after item use

- **Status:** Fixed in code; Release build and regression harness passed. In-game verification remains pending.
- **Code:** `src/CurePlease/Core/GameStateService.cs:943-994`.
- The 30-second cache could report the last item as owned after it had been consumed.
- **Resolution:** every successfully dispatched item command invalidates ownership after
  its outcome resolves, including cancelled or uncertain attempts, forcing a fresh scan
  before the next ownership decision.

## Other runtime-log observations

- Six spell attempts reported `Unknown` after no matching action-packet start within four
  seconds; later retries succeeded. This is consistent with M1/M2's uncertain-outcome risk,
  not enough evidence to claim that the original casts landed or duplicated.
- Movement caused repeated `NotStarted` results, and combat caused ordinary `Interrupted`
  results. Those outcomes are expected safeguards, not defects by themselves.
- Repeated Paralyna/Erase/Poisona attempts were generally separated and followed by either
  a retry-delay message or later success. The log alone cannot distinguish an aura or
  immediate reapplication from a failed removal; no new issue is assigned without packet
  and debuff-timeline evidence.
- No exception, error-level event, attach failure, or capability-audit failure appears in
  this log.

## Verification boundary

The review used static code inspection and the repository's `tests/BardTest` regression
harness. Live retail behavior, Lua syntax, instrument swaps, Clarion Call behavior, and
real packet flows were not verified. Each fixed item still needs the targeted in-game
scenario in addition to build and harness coverage.
