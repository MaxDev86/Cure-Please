# Changelog

Curated, high-level entries — one line per meaningful change, newest first within a
release. Update with every commit (or commit batch). Commit messages carry the detail;
this file carries the narrative. See TODO.md for what is planned but not done.

## 3.0.0 (pre-alpha, unreleased)

Full rewrite of legacy CurePlease 2.0.4.4 (WinForms/.NET 4.8) as a WPF app on
.NET 10, driven by FFXI.Memory.

### Main window
- New dark look for every window, with a violet accent that sets it apart from VanaScope, and a
  redesigned main window. A status bar says what the healer is doing and why, or what to do
  next; the Start/Pause/Resume button is larger and turns amber while paused.
- The party list is grouped by party, shows HP and MP as numbers and percentages, marks the
  watched and followed characters, and updates in place instead of being rebuilt twice a
  second. The TP and slot number columns are gone.
- Each party row has a menu (right-click, or its "⋯" button) to set high priority, follow,
  buffs, and the Geo, Entrust, and Devotion targets without typing names in Settings. The row
  shows what a character is chosen for.
- The activity log has three views: Actions (one plain line per action, with the target's HP),
  Problems (failures and anything that needs you, with a count of new ones), and Everything
  (the full messages). The view is remembered. Long lines wrap, and scrolling up to read is no
  longer interrupted by new lines. The log file is unchanged.
- Healer tabs show the job and a colored status. "Pause all" appears with two or more healers
  and also works while one of them is zoning, as do the in-game `/pause` and `/stop`.
- Each line in the log file names the healer it came from, so sessions with several healers
  can be told apart.
- Character info, automatic profile switching, and the Cure Please 2 import moved into the
  "⋯" menu. The job mastery line is now only in Character Info.

### Job abilities
- When a selected stance (Afflatus Solace or Misery, Light or Dark Arts, an Addendum, or
  Composure) stays down for 30 seconds, the log and the Problems view say why: paused, turned
  off, on recast, not available, and so on. Before, nothing explained it.

### Settings window
- Each page starts with the everyday options; the rest is in an "Advanced" section whose title
  says what is inside. Opening or closing it is remembered. No setting was removed.
- HP and MP percentages have sliders; typing the number still works.
- If a mistake stops a save, its page and Advanced section open to show it. Before, leaving a
  page with a number out of range dropped that number without a word. The
  section on the General page also opens when the addon port is not available.
- Fixed: the Rapture options on the Scholar page did nothing and were never saved.

### Addon port
- Settings checks the addon port as you type: it says when a port is taken, suggests a free
  one, and refuses to save a change to a taken port. If the port is taken when the app
  starts, the main window says so.
- The port is now one setting for the whole app and applies on Save, without a restart.
  Before, only the one in the `default` profile was ever used.

### Platform
- The app is now 64-bit only. It requires the x64 .NET 10 Desktop Runtime instead of the x86
  one, and a version of FFXI.Memory that supports 64-bit programs. Settings, profiles, and
  the addon are unchanged.
- Added `AGENTS.md`, a guide to the repository for AI coding agents.

### Priority fixes
- The default grace period after a spell is now 2.6 seconds instead of 0.4. Live logs showed
  the game refusing spells and job abilities for about 2.5 seconds after a spell, and each
  refused spell lost about 2.7 seconds. Profiles still on the old default are upgraded when
  loaded; other values are kept.
- Convert now works at its default threshold. A swap into emergency HP is allowed from
  healthy HP when the PL is still, a self-cure is ready, and the new minimum HP (50)
  is left. Convert goes before everything except emergency cures and Doom removal.
- New PL Buff Upkeep MP reserve (20% by default): PL and per-player buffs wait instead of
  spending the MP cures and removals need. Self Refresh is exempt, only Convert's minimum is
  kept back while Convert is ready, and songs and Geomancy are unaffected. Legacy
  `mpMinCastValue` now produces an import warning pointing to it.
- Minor debuff removals wait while a member at or below 50% HP (configurable) can be cured.
  Doom, Petrification, Paralysis, Silence, Zombie, and sleep wakes never wait.
- Updated for FFXI.Memory's corrected inventory semantics: owned-item scans use real
  container capacities with a safe 80-slot fallback, rather than treating item count as
  the last occupied slot. Spell-recast diagnostics identify raw client counters instead
  of presenting them as seconds.
- Curaga now scores from the combined urgency of covered members, each at their own
  priority and with a capped coverage bonus, so a valid two-member cluster is not starved
  by single-target cures and a lightly hurt group does not outrank Doom removal. Clusters
  covering an emergency-HP member compete in the emergency tier, where only the emergency
  members set the score and spell tier. Accession prep is never an emergency action and is
  skipped while its follow-up cure cannot be sent (silence, suspension, quarantine). Rate-limited
  diagnostics expose injured/covered counts, center, score, and emergency arbitration.
- Persistent removals now feed both per-character and party-wide aura detection. Three
  reports within 15 seconds suppress that spell/debuff pair across the party for 30
  seconds, preventing encounters such as Zerde from causing an endless Erase cycle.
- A configurable PL safety threshold (60% HP by default) defers routine Erase actions
  whenever a direct PL cure is available; other removals and recovery items continue.
  Emergency dispatch and missing-cure diagnostics now expose PL HP, active locks, and
  per-tier cure readiness, while full incapacitation is logged without per-tick spam.
- CurePlease3 v2.5 acknowledges commands consumed by GearSwap. GearSwap's `blocked=true`
  means it injected its own action, not that Windower failed to receive the command;
  action packets remain the execution authority.
- Emergency cures at or below the configured HP threshold now outrank routine debuff
  removal, upkeep, and optional preparation JAs. This prevents high-severity ailments
  from delaying a critical cure; Silence recovery items remain available when spells
  are blocked.
- Zombie/Curse (Recovery), status 20, now uses Sacrifice under automatically prepped
  Afflatus Solace instead of Cursna. It is restricted to other own-party members,
  excluded from AoE removal, and migrated from the former `Curse2` profile option.
- CurePlease3 v2.4 reports its version and resolves exact local `Interrupted!` messages when
  completion packets are absent. Outgoing-text acknowledgments handle empty modified text,
  warn after ten unacknowledged actions, and log recovery. Cast diagnostics use fresh vitals,
  timestamped events, and real self coordinates; player-data messages no longer duplicate.
  Coverage repairs track confirmed casts per spell/member and pause a third unconfirmed repair
  for 60 seconds while preserving other members. Publish output now includes the current addon.
- FFXI.Memory now exposes a non-breaking `TrySendString` path that reports busy or
  unavailable Windower channels instead of silently dropping commands. CurePlease3 v2.3
  acknowledges outgoing /ma, /ja, and /item commands and forwards broader client rejection
  reasons; action packets remain the execution authority and the cast bar is never used.
- Repeated spell failures with no acknowledgment or action event quarantine only the affected
  target after three attempts; cross-target failures suspend spells for ten seconds while
  preserving job abilities and items. Fresh acknowledgments or confirmed actions recover
  dispatch, and memory outages clear stale failure state before decisions resume.
- The stationary check refreshes position before every decision, distinguishes read failure
  from movement, and cannot bypass its 500 ms settle with stale state. Failure diagnostics
  include PL/target identity and status; duplicate profile/lifecycle logs are removed.
- The folder publish profile now produces one framework-dependent 3.39 MiB executable
  instead of a 65 MiB self-contained ReadyToRun binary. It requires the .NET 10
  Desktop Runtime and omits separate debug and XML-documentation files.
- Addon UDP traffic now requires a random per-application-run token supplied through
  `//cp3 settings`; stale name slots evict cleanly, subscriber exceptions are isolated,
  and socket shutdown disposes its cancellation source without spurious errors.
  Numeric settings validate against their actual ranges before Save/Save As, and
  General, Debuff Removal, Red Mage, Scholar, and White Mage pages scroll when clipped.
- Cure-tier undercure/overcure fallback now honors disabled tiers. Curaga and grouped
  -na/Erase removal select verified target-centered 10-yalm AoE clusters instead of
  counting everyone in PL casting range; uncovered debuff recipients remain eligible
  for single-target removal. Convert now requires post-swap HP above the Cure emergency
  threshold, and its settings text explains the safeguard.
- Added `docs/research/code-review-issues.md`, consolidating prioritized static-review findings
  and November 27 runtime evidence, including residual low-value self-cure limitations.
- Cast events and item/ability completions now use ordered evidence queues; items and
  abilities no longer report success without packet, expected-buff, or fresh-recast proof.
  Bard distinguishes complete immunity and exact same-family song landings, recovers
  known three-or-more-recipient deficits, and uses the correct Boost-CHR buff. Assigned
  buffs reject dead targets, Devotion/Entrust enforce own-party eligibility, failed
  profile loads retry in context, and unreadable job/recast state fails closed.
- Logged-in player reads now use one validated job/level/max-HP/MP/buff record per snapshot.
  Temporarily unreadable data holds new actions and retains the last good UI instead of
  publishing job 0/0 or producing a false capability audit; rate-limited failure/recovery
  diagnostics include party-slot context. Capability checks use the validated snapshot,
  and valid dead-player job data survives HP 0. A second party-slot identity/job/level
  cross-check rejects valid-looking mismatches, while secondary action-gate read failures
  emit their own explicit rate-limited warnings instead of silently skipping actions.
- Self-cures learn the lowest max HP observed during a cast so aftercast idle gear cannot
  overwrite the healing-set ceiling. Later non-emergency self-cures use that learned cap;
  the first-ever equipment mismatch remains reactive without a GearSwap set feed.
- Sublimation no longer underflows when current MP exceeds max MP during gear changes.
  Settings validation now covers all numeric behavior fields with finite/range limits.
  Main-window logs retain at most 2,000 lines, and tab shutdown closes Character Info
  and Buffs popups. Item-use attempts invalidate cached ownership after resolution.
- The regression harness now lives in `tests/BardTest` and `CurePlease.slnx`, using
  project references rather than absolute build-output paths.
- Cast outcome diagnostics now include raw casting4 category/param evidence. Started
  disproves stray pre-start rejections, post-start rejections cannot fail an active cast,
  and duplicate legacy completion events are suppressed. JA/item failure diagnostics
  report the correct resource id/recast and freshly sampled movement.
- Continuous movement now defers spells across fresh engine ticks with rate-limited
  logging instead of repeated three-second NotStarted failures; the normal 500 ms
  stationary settle still applies before sending.
- Persistent or quickly cleared/reapplied removals trigger a 30-second aura circuit
  breaker after three distinct attempts within 15 seconds. Suppression is scoped to
  the affected character and debuff rather than globally disabling the removal spell.
  Addon health uses sender-keyed packets per character instead of expiring the attach
  handshake or borrowing another tab's traffic.
- Spell-learning display now clamps invalid levels to 1–99, formats consistently,
  and keeps enemy-only/gear-gated classifications distinct and regression-checked.
  Invalid HP/MP percentage bindings preserve the prior brush instead of showing 0% HP.
- General settings can optionally pause new actions when the PL dies. Raising does not
  automatically resume them; Resume and `/start` clear the latch, while Stop/detach resets it.
- Started casts now convert the resource's quarter-second cast-time units correctly,
  then add grace and a three-second packet allowance instead of always waiting 20 seconds.
  Gear-based cast reductions are deliberately not modeled. Failure-only diagnostics
  include target/range/MP/recast/addon health and emergency-candidate ineligibility.
- Completed debuff removals now verify the target debuff before repeating, with bounded
  escalating retries and landing-recipient diagnostics. Removal items share the gate,
  preventing immediate duplicate Remedy/item consumption.
- Player Buffs popups can optionally show only spells available to the attached PL's
  current main/sub jobs and levels; hidden assignments remain intact.
- Added PL Buff Upkeep → Buff Coverage Repair (on by default). It gates only party
  buff gap repair, never songs or normal upkeep; repair casts require a missing
  member within the native -ra (10') or Accessioned single-target (21') range.
- PL clients can start/resume with `/start` and pause with `/pause` or `/stop`.
  CurePlease3 captures only the PL's outgoing text and sends a name-keyed command;
  monitored characters, incoming player chat, and anonymous command packets are ignored.
- Interrupted/rejected spells now observe a 2.2-second recovery window; casts with no
  matching start retry after four seconds instead of blocking for 20. The addon forwards
  "Unable to cast spells at this time." as a name-keyed rejection fallback.
- Player job/vitals/buff reads now reject stale LuaCore lookalike records against the
  local party record, preventing valid WHM/SCH profiles from being audited as another job.
- Pre-cast movement checks now poll live position while waiting; continued movement
  restarts the 500 ms settle window instead of letting a stale snapshot timer expire.
- Legacy import now preserves PL buff enables, tiers, durations, stratagem options,
  casting priority, pause/follow settings, and disabled GEO spell selections. Party Erase
  import honors each `na_*` selection under its master instead of enabling every ailment;
  Devotion target mode and import report counts are corrected.
- PL Buff Upkeep can reread the attached PL's current main/sub jobs and levels into its
  filter on demand; the button is disabled while detached.
- Renamed Buff Upkeep to PL Buff Upkeep. PL Buff Priority now combines enabled buffs
  with every selected job-available JA in one persistent drag order; off-job abilities
  and sub-job main-only, merit, and 1-hour abilities are hidden. One-spell preparation
  buffs such as Accession are also excluded from the page but retain their automatic
  sequencing. The order preserves higher-priority party actions and preparation sequences.
- Per-player buff assignment windows hide party-only spells for other-party targets;
  the engine also rejects stale assignments. Alliance-capable Protect/Shell/Haste/
  Flurry remain available, including when viewing a monitored party the PL is not in.
- Native Protectra/Shellra coverage gaps now recast the original -ra spell on the PL,
  even when single-target Protect/Shell are disabled, instead of patching with a single.
- PL self-cures and Curaga use direct HP/HPP/max-HP reads instead of stale party-slot
  estimates. Self-cures that restore less than half the reported deficit are treated as
  gear-capped and wait for at least 100 HP or 5% of current max HP in additional damage,
  preventing chip damage from immediately restarting low-value cures. Emergencies still
  bypass the guard, and no GearSwap set prediction is required.
- WHM main can auto-detect Yagrush in equipment or portable containers for grouped
  -na/Erase without Accession; the setting is opt-out and GearSwap must equip it.
- PL Buff Upkeep now offers Reraise I–IV with 60-minute tracking and job-level filtering;
  resource levels above 99 correctly require main-job level 99 instead of becoming uncastable.
- Party rotation, dummy, and Pianissimo song pickers now list beneficial songs only,
  excluding Requiem, Elegy, Threnody, Lullaby, Virelai, and Magic Finale.
- Settings now has an existing-profile dropdown that reloads every editor page,
  with unsaved-change confirmation and failed-load state preservation.
- Added concise tooltips for attachment roles, cure tiers, song timing, MP thresholds,
  buff grids, profile actions, and character popups.
- Party rows gain legacy-style enable checkboxes (checked by default); unchecked
  members are excluded from targeted support and AoE recovery trigger counts.
  Job cells now show abbreviations and levels, such as BRD99/NIN49.
  Character Info marks Honor March and Aria of Passion as Gear Required and names
  their required Marsyas/Loughnashade instruments.
- Cast outcomes now come exclusively from spell-correlated action packets,
  never the cast bar; missing completions return Unknown and use live
  buffs/recasts plus a short retry rather than a genuine-failure strike.
  BRD no longer waits ~11 s on stale fast-cast bar progress between songs.
  A configurable General grace period controls post-completion spacing for every spell;
  existing Bard values migrate automatically.
  Cold-start rotations also advance from observed buffs when outcome packets
  are lost, so remaining real songs overwrite dummies instead of stalling.
- PL song refresh reads exact remaining times directly from the client's buff
  memory block, with the CurePlease3 0x63 feed as fallback; other recipients retain
  configurable landing-time estimates.
- PL and monitored processes now have independent Attach/Switch/Detach rows;
  the large right-hand Start/Pause/Resume button requires both attachments, and
  either detach or a monitored switch stops the engine. Start always resumes saved
  and zone pauses. A draggable splitter resizes the party grid and log.
- An out-of-party PL can display and single-target cure the monitored client's
  party, matching legacy cross-client behavior. An opt-in also allows Accession
  party cures through an injured monitored-party target; native AoEs stay blocked.
- BRD now uses persistent, immutable rebuild/maintenance/recovery plans with a pure
  per-step slot simulator, dispatch correlation, action3 landing verification, and
  lifecycle cancellation. Stage-specific Daurdabla/Loughnashade declarations replace
  inventory guessing; ambiguous legacy instruments require an explicit migration.
  Canonical Middle/First rebuilds retain the post-Clarion dummy and delayed-NiTro paths.
- BRD maintenance anchors NiTro to the PL's full expiring/Soul Voice set, requires both
  NiTro components ready, never schedules dummies, and refuses unknown full-capacity
  overwrites. Duplicate-family exact timers associate by expiry order. Troubadour
  doubles duration; Soul Voice/Marcato duration scaling is limited to Hymnus, Mazurka,
  and Scherzo. Soul Voice still suppresses the weaker Marcato.
- BRD recipients reconcile by stable server-id/name keys with alive/selected/party/
  visibility/range gates. Known zero/partial states recover through Pianissimo; ordered
  overrides link into fresh AoE plans, while maintenance restores only overrides it
  actually displaces. Enemy family state persists per mob across target switches and
  distinguishes landed/resisted/no-effect/immune/unknown action3 outcomes.
- Debuff removal skips out-of-range targets and backs off failed casts instead of
  repeatedly winning the action queue.
- A monitored client exiting detaches monitoring and stops the engine until both
  characters are attached and Start is pressed again.
- Corrupt/unreadable profiles no longer activate or report a successful switch.
- Legacy import honors singing/debuff master switches and no longer restores
  default removals when the legacy configuration had none selected.
- BRD landing reports are caster/spell/target correlated through action3 even when they
  arrive before cast feedback; action2 remains a compatibility fallback.
- Curaga counts only reachable own-party members; alliance injuries no longer
  trigger party-only Majesty; Clarion overflow songs wait for their extra slot.
- GEO Entrust works without a luopan, and GEO spells check their MP cost.
- Session-buff assignments are thread-safe and replace sibling tiers; failed
  settings saves restore prior live state; Curaga member count is clamped.
- Native follow stops/resets cleanly and closed tabs stop their preview timers.

### GEO/BRD fixes (uncommitted)
- Restored legacy `GeoWhenEngaged` as the optional luopan engagement gate, including
  settings UI and legacy import; successful GEO/BRD casts no longer incur the 15-second
  failure retry backoff.

### Party debuff parity (uncommitted)
- DebuffModule scans the PL, monitored character, and addon-reported own-party
  buffs every tick; Evasion Down and Magic Defense Down now map to Erase.
- Empty addon buff reports clear prior state; stale entries expire, and per-tab
  roster filtering no longer prunes other instances' party data.
- Legacy import includes Magic Defense Down in the Erase group and honors the
  legacy addon enable switch.

### Review hardening (uncommitted)
- Window close now uses cancel-then-close: tab shutdown (engine stop, addon unload,
  PID release) always completes before the process exits. The final Close is queued
  through the dispatcher so synchronous cleanup cannot nest WPF close operations.
- Engine lifecycle: Start chains onto a still-unwinding previous loop instead of
  silently no-op'ing; StopAsync disposes the CTS safely; module registration is
  rejected while running; zone-pause flag is volatile.
- CastingService: typed addon-event decode (no magic +1 ints), Detail on
  SendFailed/Timeout outcomes, stale-event reset moved to just before SendCommand.
- AddonListener: name-keyed dictionaries capped at 64 entries (loopback spoofing
  cannot grow them unboundedly).
- SettingsService: failed saves clean up the .tmp file; a corrupt settings file is
  preserved as .bad before any save can overwrite it.
- UI log lines include the exception type; engine tick floor is a named constant;
  Converters empty catch narrowed to the three convertible exceptions.
- Source: Claude-Sonnet5_5-Review-November18.md (docs/research/).

### Core engine
- Single decision loop with one immutable GameSnapshot per tick; modules offer
  scored candidates, highest score wins, every decision logged.
- CastingService: awaitable cast state machine with guaranteed unlock;
  spell-correlated addon action events determine outcomes without the cast bar;
  unresolved completions reconcile through live buffs/recasts; post-JA/item lockout delays.
- Incapacitation gates per tick (sleep/stun/terror/charm/petrify block all;
  silence/mute/Omerta block spells; amnesia/impairment block JAs).
- StratagemIntents: engine-owned claim registry so prep JAs (Accession, Divine
  Seal, Rapture, Perpetuance, Majesty) are consumed by the intended spell.
- CapabilityAudit: per-tick hard gate plus a logged audit of configured-but-
  unavailable actions when job/level/master-level context changes.

### Modules
- Cure (Rapture/Divine Seal/Majesty preps, emergency intent), Curaga (Accession
  party-cure), Debuff (group -na AoE via Yagrush/Accession, Addendum: White gate,
  PL self-removal items), BuffUpkeep (family exclusivity, -ra coverage repair,
  Perpetuance/Accession preps, gear-aware durations), Bard (song rotation, dummy
  songs, instruments, Pianissimo, enemy debuffs, NiTro/Soul Voice/Marcato/Clarion),
  GEO (Indi upkeep, luopan management, enmity-spell handling), per-player session
  buffs, WHM/SCH/RDM job abilities (incl. configurable Convert threshold).

### UI
- Tabbed multi-instance: one InstanceView per attached process, "+" tab to add,
  per-tab close; PID registry prevents double-attach; one shared loopback UDP
  listener (port 19771) routes addon messages by character name.
- WPF settings window with nav tree, job pages, profile auto-switch by job combo
  (opt-in), Save As/Duplicate/Delete, dirty-check on close; legacy XML importer.
- Main UI: HP/MP bars, pause button (attached + running only), job/mastery line,
  party rows with follow buttons; Character Info window (Status/Jobs/Spells/
  Abilities tabs, learned vs learnable vs gear-gated).
- Serilog file logging to <exe>\logs\ with global exception capture.

### Addon
- CurePlease3 Windower addon: party buff feed, cast outcome events, action landing
  reports, handshake, in-client log function; loaded on attach, unloaded on detach.

## Legacy
- 2.0.4.2 and earlier: see git history (legacy\ folder, frozen).
