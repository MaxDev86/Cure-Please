# CurePlease3 — QA Test Plan (pre-alpha 3.0.0)

Prerequisites for every session: Windower running with the target character(s) logged
in; the `CurePlease3` addon available under `Windower4/addons/CurePlease3`; a profile
directory next to the exe (`profiles\`); logs land in `<exe folder>\logs\`.

Legend: **[UI]** visual/layout, **[MEM]** verifies memory reads against the in-game
client, **[ENG]** engine behavior while Started, **[CFG]** settings persistence.

Where a step quotes a log message, look under Everything in the activity log, or in the log file.

---

## Part 1 — Launch, Attach, Detach

1. [UI] Launch CurePlease3 with no game running. Expect: one tab named
   "Healer 1 · Not connected" with a grey dot, Healer and Watching dropdowns empty or
   showing nothing attachable, status bar "NOT CONNECTED — Choose your healer and press
   Attach", Start disabled, "Character info…" greyed out in the "⋯" menu. Every window,
   including its title bar on Windows 11, is dark.
2. [MEM] With one client logged in: open the Healer dropdown — the character name/PID
   appears. Attach. Expect: status "Connected", title bar becomes
   `CurePlease3 - <name> <MAIN><lvl>/<SUB><lvl>`, "Character info…" in the "⋯" menu becomes
   available, the status bar says to choose the character to watch, and Start remains disabled. Attach the monitored character too; once both are attached
   and the PL is Connected, the shared Start/Pause/Resume button becomes enabled.
3. [MEM] On PL attach, the game client receives `lua load CurePlease3` — confirm the
   addon greeting in the FFXI chat log.
4. [ENG] Press Start, then Pause: no new actions fire, but HP/buff displays keep
   updating, the button turns orange and reads Resume, and the status bar and tab show
   Paused. Press Resume to resume actions. The shared button is disabled whenever
   either attachment is lost; detaching either character stops the engine.
5. [MEM] Detach: addon receives `lua unload CurePlease3` (chat confirms unload),
   title resets to `CurePlease3`, Start/Pause disabled, "Character info…" greyed out.
6. [MEM] Close the app while attached: the addon is unloaded on the way out
   (no orphan addon left loaded).
7. [MEM] Kill the game process while attached (or log out): app transitions to
   Lost/Detached without crashing; reattach works after relog.
8. [UI] Zone the character while attached: app stays attached, no crash, values
   recover after zoning.
9. [ENG] On the PL client, type `/start` while stopped and while paused: the engine
   starts/resumes. Type `/start` while actively running: it must NOT pause. Verify
   `/pause` and `/stop` each pause new actions while status updates continue. Repeat
   these commands on the monitored or another client: the PL tab must not change.
   Incoming chat from another player containing these strings must also do nothing.
10. [ENG] Load GearSwap before attaching the PL, confirm addon **v2.5** in the CurePlease3
    log, and execute at least ten spells/JAs. GearSwap's consumed commands must still
    produce acknowledgments: the ten-action degraded-delivery warning must not appear.
    A missing action packet must still remain unresolved rather than being treated as a
    success merely because an acknowledgment arrived.
11. [UI] While running, the status bar names each action as it is sent ("Casting Cure V →
    Name", with HP% for cures and "emergency" when it applies), then its result for about four
    seconds, then "Watching the party". A cast cancelled by a detach must not stay there.
12. [UI] Addon status at the right of the status bar: orange "Waiting for the addon" after
    attaching, then green "Addon connected". Unload the addon in game: after ten actions it
    turns orange, "Addon not answering".
13. [UI] Party list: groups for your party and each alliance party; the watched and followed
    characters are tagged; numbers match the game; jobs without MP show "–". Scroll an
    alliance list and hover a button while HP changes: no jump to the top, no flicker. Have
    someone join, leave, and change party.
14. [UI] Untick a character: their row dims at once, they receive no cures or buffs, and they stay
    unticked as the list updates and after zoning. Detaching resets it and empties the list.

15. [CFG] Addon port: start a second copy of Cure Please. Its status bar says in red that the
    addon port is not available, and Settings → General says so under the port and names a free
    one. Choose that port and save: the message goes away without a restart. In the first
    copy, try to change to the second copy's port: Save is refused.
16. [CFG] While attached, change the port and save. The game chat shows the new port from the
    addon, and the status returns to "Addon connected". Restart the app and switch profiles:
    the same port is used everywhere.
17. [UI] Member menu: right-click a party row, then press its "⋯" button. Both open the same
    menu, and it stays open while HP changes. Your healer's row has no Follow. As GEO it also
    offers the Geo and Entrust targets, as WHM the Devotion target; Entrust and Devotion are
    missing for other parties.
18. [CFG] Tick High priority for two characters and a target for each job choice. The row names
    them after the job, and Settings (Priorities, Geomancy, White Mage) shows the same names.
    Choosing another target moves it. Restart the app: the choices are still there.
19. [ENG] With two characters equally hurt, neither of them watched, the high-priority one is
    healed first. As GEO the luopan and Entrust go to the chosen characters, and as WHM
    Devotion goes only to the chosen one. Untick each: the normal choice returns.
20. [UI] Activity log: Actions shows one line per spell, ability, or item with the target's HP for
    cures, and when healing starts, stops, or pauses. Everything shows the full messages. Pick
    a view and restart the app: the same view is open.
21. [UI] Move during a cast to interrupt it: the line turns orange in Actions, and Problems counts
    it as new until you open that view. Scroll up in any view: new lines do not pull you back
    down until you return to the bottom. Select lines and press Ctrl+C: they paste in order.

## Part 2 — Multi-Instance (tabs)

1. [UI] With two+ clients logged in: the `+` button next to the tab adds a new
   instance tab. Attach each tab to a different character. Each header shows the name, job,
   and status: green running, orange stopped/paused/waiting, red lost connection.
2. [ENG] Each tab runs its own engine: start tab A only — only character A acts.
3. [MEM] Both tabs share the single UDP listener; each addon talks to its own
   instance (verify per-tab addon load/unload chat messages on attach/detach).
4. [UI] Closing a tab via its `✕` detaches that instance only; the first tab has
   no `✕`.
5. [CFG] Attach two tabs to characters whose job combos map to the same profile
   name — the profile-collision warning appears in the log.
6. [MEM] The same PID cannot be attached in two tabs (PID registry blocks it).
7. [ENG] Start both tabs with different profiles — each follows its own settings
   (e.g. different cure thresholds visible in the log).
8. [ENG] "Pause all" is hidden with one tab. With two running healers it pauses both, then
   greys out; each is resumed from its own tab. Repeat while one healer is zoning: it must
   still be paused after zoning in.

## Part 3 — Character Info Window

Open via "⋯" → "Character info…" (available only while connected).

### 3a. Status tab (live, refreshes ~2/sec)

1. [MEM] Name, main job (full name + level), sub job + level match the in-game
   status window.
2. [MEM] At level 99 main: shows `(Mastered, ML n)` or `(spent/2100 JP)`.
   Verify against the in-game Job Points menu.
3. [MEM] Mastered main: Exemplar shows `current / needed` matching the in-game
   status panel exactly (e.g. `904,594 / 1,379,407` at ML 43). At ML 50 it reads
   "(to ML cap)". Non-mastered main: no exemplar line at all.
4. [MEM] HP/MP/TP and percentages track live (take damage, use MP).
5. [MEM] Zone line shows `Name (id)` matching the current zone; zone and re-check.
6. [MEM] Buffs list shows `Name (id)` pairs matching active buffs; unknown ids
   show as `#id`.
7. [MEM] Pet: with a pet out (PUP automaton, SMN avatar, BST jug, DRG wyvern),
   shows name, HP%, MP%, TP; dismiss pet — line reads "Pet: none".
8. [MEM] Entity status flips Standing/Engaged when entering/leaving combat.

### 3b. Jobs tab

1. [MEM] All 22 jobs listed with correct levels; current main/sub in bold.
2. [MEM] Level-99 jobs show Mastered Yes/No, ML, and JP spent — spot-check against
   the in-game Master Levels menu.

### 3c. Spells tab

1. [MEM] Job dropdown shows `JOB<level>`; per-job spell lists grouped in 5-level
   buckets.
2. [MEM] Learned/Learnable/Locked states match the in-game spell list; enemy-only
   spells (Hastega, Slowga, Paralyga, Silencega, Banishga III) never appear.
3. [UI] Impact shows the blue "Gear Required" state with a tooltip naming
   Twilight/Crepuscular Cloak.
4. [UI] "Learnable only" and "Show locked" filters behave correctly.

### 3d. Abilities tab

1. [MEM] Current main/sub job: learned abilities show green "Learned".
2. [MEM] Off-job tabs show gray "Unknown" for level-met abilities (mask limits),
   "Locked" below level; a set bit from earlier in the session still shows Learned.
3. [MEM] SCH tab: stratagems classify by level on every job tab — with no Arts
   active they still show "Learned" (not "Learnable"), with a tooltip noting the
   required Arts. Activate Light Arts in game, then Dark Arts — displayed states
   must NOT change.
4. [MEM] COR tab: rolls show Learned only after the matching die was used;
   regular COR abilities (Phantom Roll, Double-Up, Quick Draw, Random Deal) show
   correctly without dice.
5. [UI] Merit abilities show "Merit" with the allocation tooltip; main-only
   abilities (Afflatus, Composure) carry the "main job only" tooltip.

## Part 4 — Profiles & Settings Shell

1. [CFG] Save a profile, edit a setting, reload — value persists.
2. [CFG] Auto-switch on: change main or sub job in game — profile matching
   `CHAR_JOB_SUB` (or `JOB_SUB`) activates; a log line records the switch.
3. [CFG] Auto-switch off: job change does NOT switch; the suppressed-switch
   notice is logged.
4. [CFG] Manually picking a profile sticks until the next job/character change
   (or forever with auto-switch off).
5. [CFG] Legacy import: import a legacy CurePlease profile XML — values map onto
   the new settings. Check cure thresholds and song lists; PL buff enabled states,
   tiers/durations, stratagem options, and priority order; pause/follow settings.
   Confirm party Erase requires both naErase and each selected na_* ailment, and
   review warnings for unsupported Temper/Spikes/Klimaform/Utsusemi or fixed Curaga
   targets. Save, reload, and confirm the imported values persist.
6. [UI] Settings window opens large enough that no grid is clipped
   (PL Buff Upkeep table fully visible without resizing).
7. [UI] General, Priorities, Healing, Debuff Removal, Scholar, Bard, and Geomancy have an
   "Advanced" section, closed at first. Open one: it is open on the other pages too, and
   still is after restarting Cure Please. Close it: the same.
8. [UI] Move an HP slider: the number follows, and is kept after Save and reopening. Type a
   number: the slider follows. Arrow keys move the slider by 1. 101 or an empty field is
   marked and does not move the slider.
9. [UI] Enter 101 in an Advanced field, close the section, and press Save: nothing is saved
   and the section opens at the marked field. Again, but go to another page before Save: the
   first page comes back with 101 still marked.

## Part 5 — Settings Pages (per-job logic)

### 5a. General
- [CFG] Pause-when-zoned option exists and persists; with it on, zoning pauses
  actions until Resume. Pause-when-dead is off by default and persists when enabled:
  death latches the pause, raising does not resume automatically, Resume/`/start`
  restores actions, and Stop/detach clears the latch.
- [CFG] Healing exposes both the emergency-HP threshold and the PL safety threshold.
  The latter defaults to 60%, persists after Save/Reload, accepts only 0–100, and explains
  that zero disables it and that it defers Erase only when a direct PL cure is available.
- [CFG] Healing's "Minor debuffs wait for cures" threshold defaults to 50%, accepts only
  0–100, persists after Save/Reload, and zero disables it.
- [CFG] The grace period defaults to 2.6 seconds. A profile from before this change that
  still has the old 0.4-second default loads as 2.6; any other value is kept. In game, cast
  several spells in a row and confirm few or none are refused with "Unable to cast spells at
  this time", and that Convert right after a spell goes off.

### 5b. White Mage
- [UI] Only one Afflatus (Solace XOR Misery) selectable — picking one clears
  the other. Both carry the "main job only" note.
- [UI] Devotion shows the merit/main-job note. Divine Seal configurable.
- [ENG] As WHM with Solace selected, let it wear off on its own after 2 hours while healing is
  started and not paused: it is used again within seconds. Repeat with Light Arts as SCH and
  Composure as RDM. Cancelling the buff by hand is a quick first check, but does not replace this.
- [ENG] Pause, then cancel Solace by hand. After 30 seconds Problems says once that it is missing
  because the app is paused. Press Resume: it is used again. Repeat with the White Mage page
  turned off: the line names that page.

### 5c. Scholar
- [UI] Light Arts and Dark Arts are mutually exclusive.
- [UI] Selecting Addendum: White forces Light Arts on; Addendum: Black forces
  Dark Arts on; clearing the Arts clears the addendum. All combinations behave.
- [UI] Rapture options: enable, HP% threshold, minimum HP loss, harvest-at-full-
  charge. Notes mention sub-job access requires a mastered job.
- [CFG] Turn Rapture on, change each of its options, save, and reopen: all are kept (before,
  they were never saved).
- [ENG] With Rapture on and its conditions met, it is used before a big cure and the reserve
  charges are kept.

### 5d. Red Mage
- [UI] Composure carries the "main job only" note.
- [CFG] Convert threshold configurable (default 10% MP) with a minimum HP (default 50);
  both persist per profile.

### 5e. PL Buff Upkeep
- [CFG] "Keep MP% for cures and removals" defaults to 20%, accepts only 0–100, and persists.
- [UI] Job filter dropdown pre-filters the spell list by main+sub (WHM/SCH 99/59
  must NOT offer Regen V — SCH-main-only).
- [UI] Grouped dropdowns: Protect, Shell, Bar-element, Bar-status, Gain-stat,
  Boost-stat, Regen, Refresh, Haste, En-spell, Storm.
- [UI] Exclusivity: only one Gain-, one Boost-, one En-spell, one Storm, one
  Protect-or-Protectra, one Shell-or-Shellra, one Bar-element-or-Bar-ra,
  one Bar-status-or-Bar-ra-status selectable at a time.
- [UI] Accession column present; incompatible spells (Haste, Refresh II/III,
  Boost-*) reject Accession. Perpetuance only offered on SCH-castable spells
  (Phalanx II must NOT offer it).
- [UI] Tier-2 storm note reads "SCH99 Main + 100JP"; Embrava note references
  SCH 1hr (Tabula Rasa).
- [CFG] Duration/fallback timers persist per buff.
- [UI] With no attached PL, Read Current Job is disabled. Attach a PL, change its
  main/sub job in game, then click Read Current Job: all four job/level fields update
  from the PL and the grid refreshes. Existing search and enabled-only filters remain.
- [UI] PL Buff Priority immediately follows PL Buff Upkeep and lists enabled PL buffs
  plus every selected job ability available to the current main/sub combo. The Type
  column distinguishes Buff from Job Ability. Drag rows to reorder them; row numbers
  update and the top row has highest priority. Save/reload and confirm the order persists.
- [CFG] Disable a prioritized buff or deselect an ability and Save/Reopen: it disappears
  from the priority page. Re-enable/reselect it: it returns to its former relative
  position. Enable a new buff or ability: it appears at the bottom.
- [UI] With BRD as sub job and Soul Voice/NiTro selected, PL Buff Priority must NOT show
  Soul Voice, Nightingale, or Troubadour. With BRD as main, all selected entries appear.
  PL Buff Upkeep remains a spell grid and never lists 1-hour abilities from either job.
- [ENG] With several buffs missing and selected JAs ready, eligible PL actions follow the
  shared priority order. Higher-scored cures, debuffs, songs, and other party actions
  still win; preparation JAs still land before their dependent spell or song.

### 5f. Debuff Removal
- [UI] Ailments (-na family), Erase-only status effects, Sleep-via-cure, and
  Zombie (ST20)-via-Sacrifice are all represented; Doom/Mute correctly excluded or item-gated.
- [UI] Zombie explains its WHM-main, Afflatus Solace, and own-party target requirements.
- [UI] PL-silenced item fallback configurable (Echo Drops / Remedy).
- [UI] Yagrush note: -na spells (incl. Erase) become AoE — Accession not needed.

### 5g. Geomancy
- [UI] Indi and Geo bubble selection, sub-job filter for the hate-establish spell
  ("Any" lists all sub-job-obtainable spells; a chosen sub filters the list).
- [UI] Player-cast vs enemy-cast hate methods; enemy list accepts multiple names
  with newline/comma delimiters; fields not clipped (text on its own line).

### 5h. Bard
- [UI] Party/dummy/debuff song lists; enemy debuff dropdown filtered to debuff
  songs only; Pianissimo target dropdowns contain beneficial songs only.
- [UI] Party Songs is the ordered base set and Clarion Song is separate. Confirm
  excess base entries show a bounded diagnostic and are not cast.
- [UI] Owned Instruments distinguishes Daurdabla (90/95)/(99) and every
  Loughnashade stage. Empty uses only the equipped Range item, never inventory.
  Legacy ambiguous Daurdabla/Loughnashade names show the migration warning and
  block affected multi-slot plans until an exact stage is selected.
- [CFG] Import legacy four/five-song profiles. An unambiguous fifth song migrates
  to Clarion Song; duplicate, blank, conflicting, and >5-entry cases preserve the
  required user decision rather than silently dropping songs.
- [ENG] Honor March (Marsyas-gated) and Aria of Passion (Loughnashade 119 II/III)
  are sent despite the idle known-spell mask; verify GearSwap equips the declared
  instrument and the casts fire in game.
- [UI] Timing text must not claim generic Soul Voice duration doubling: only
  Hymnus, Mazurka, and Scherzo receive Soul Voice/Marcato duration scaling.

### 5i. Priority
- [UI] Page ordering: per-member priority list editable and persists.

### 5j. Nav order
- [UI] Pages ordered by the agreed grouping (cures first, then buffs/debuffs,
  then jobs).

## Part 6 — Engine Behavior (in game, Started)

Setup: party with at least one damaged member; PL attached and started.

1. [ENG] Cures: correct tier chosen by threshold and estimated HP loss; priority
   order respected; no casts on full-HP members.
2. [ENG] Alliance: members of other alliance parties show in the grid and are
   cured (HP visible even though their buffs are not).
3. [ENG] Curaga: with two members required, two equally injured members in the same
   10-yalm cluster must outscore a single cure. With only one reachable injured member,
   or no center covering two, a single cure must be used. Repeat with both members below
   the emergency threshold: Curaga must compete as an emergency action. Rate-limited logs
   must show in-zone/reachable counts, covered count, center, score, emergency state, and
   any emergency action selected instead.
4. [ENG] Accession (buffs): with Light Arts up and Accession enabled for a buff,
   the engine chains Light Arts → Accession → buff; party members in range
   receive it. Accession is NOT wasted on a cure queued in between (the
   claim/intent system holds it) — verify in the log.
5. [ENG] Accession (cures): qualifying Cure I–IV becomes party-wide under
   Accession per settings.
6. [ENG] Accession (-na): with Addendum: White active, enabled -na removals go
  AoE under Accession; without the addendum they stay single-target (SCH main).
7. [ENG] Perpetuance: SCH-main-only buffs cast under Perpetuance get the
   extended duration; it is never attempted via /SCH.
8. [ENG] Rapture: fires only when the best cure meets BOTH the HP% threshold and
   minimum HP loss; harvest-at-full-charge fires Rapture when charges cap even
   without a qualifying cure; charges are never drained below the reserve.
9. [ENG] Divine Seal: fires ahead of a big cure per settings; never double-
   burned (recast respected).
10. [ENG] Convert (RDM): fires at the configured MP threshold when not Weakened, before
    routine cures, removals, and buffs but after emergency cures and Doom removal. A swap
    into emergency HP must be followed at once by a self-cure, and must be withheld while
    moving, silenced, at emergency HP, below the minimum HP, or with no cure ready.
11. [ENG] Stratagem bookkeeping: charges regenerate per the level/JP table
    (1/2/3/4/5 charges; 4:00 → 0:33 recharge); the engine never queues a
    stratagem with zero charges.
12. [ENG] Buff upkeep: buffs recast at the configured fallback timer even when
    no wear-off message arrives (the other-player-overwrite case); when the
    wear-off message does arrive, recast is immediate. Buffs that would drop MP below
    the reserve wait while cures and removals continue; self Refresh still casts. With
    Convert ready, buffs may spend further down to the Convert threshold.
13. [ENG] -ra upkeep: a member missing Protect/Shell after Protectra/Shellra
    causes the original -ra spell to recast on the PL, including when the single-
    target rows are unchecked. The missed member must be within 10'; beyond that,
    no repair is cast. Accessioned single-target Protect/Shell coverage uses a plain
    single only within 21'. Turning off PL Buff Upkeep → Buff Coverage Repair stops
    all of these repairs but not normal missing-buff recasts; songs are unaffected.
    If two confirmed casts for the same spell/member still leave that member apparently
    uncovered, a third attempt within 60 seconds must be suppressed and logged while
    another member remains eligible. Observing the buff, saving settings, or zoning
    clears the member repair history. Repair descriptions must include member range.
14. [ENG] Debuff removal: poison → Poisona, etc.; Erase-only effects (e.g. stat-
    down, helix) removed by Erase; Sleep removed by a cure; silenced PL uses
    Echo Drops/Remedy; no attempt on Doom/Mute. A completed removal must not repeat
    during its verification window. If the debuff remains, confirm the log names its
    landing recipients and the retry is delayed; a silenced PL must not consume two
    Remedies/items while the first use is awaiting verification. Against an aura,
    three persistent removals or observed clear/quick-reapply cycles within 15 seconds
    must suppress that character + debuff and also that spell/debuff pair party-wide for
    30 seconds, even when the three reports came from different members. An unrelated
    Erase effect must remain eligible, and removal resumes after the cooldown. At or below
    the PL safety threshold, an available direct PL cure must win over every routine Erase;
    -na removals and recovery items remain eligible. While anyone at or below the
    serious-HP threshold can be cured, Poison, Blind, Erase effects, and similar wait;
    Doom, Petrification, Paralysis, Silence, Zombie, and sleep wakes do not. With no direct PL cure available,
    Erase continues. Full incapacitation and missing-cure intervals must produce the new
    rate-limited HP/lock/cure-readiness diagnostics.
15. [ENG] Bard: verify the complete V4 plan behavior in game:
    - Without Clarion, a four-song Middle rebuild uses real x2 → dummy x2 → real x2;
      First uses dummy x4 → NiTro → real x4. The final state contains only real songs.
    - With Clarion, Middle inserts Clarion plus the reusable post-Clarion dummy before
      song five; First uses dummy x4 → Clarion → dummy five → NiTro → real x5. Test
      Clarion ready, on recast, expired intact, and expired after losing one song.
    - Routine maintenance never casts dummies or guesses a full-capacity overwrite.
      NiTro fires only for a full expiring/Soul Voice pass with both components ready;
      one ready component is not spent alone. Merited recasts must match the client.
    - Attach to an already-buffed BRD with unknown provenance. Same-song refreshes may
      proceed, but a different song at uncertain full capacity must remain blocked.
      Two same-family tiers with different exact timers refresh independently.
    - Dispel one member and confirm targeted Pianissimo recovery; dead, unselected,
      invisible, out-of-party, or out-of-range members do not spend JAs. With three or
      more deficient recipients, confirm the two-second settle and then per-recipient
      recovery for known safe states. Unknown or unsafe song/slot identities must remain
      blocked with a diagnostic rather than causing a destructive overwrite.
    - Fresh AoE plans restore ordered Pianissimo overrides after a fresh recipient
      observation. Same-song maintenance must not re-sing an unaffected override;
      intentional displacement must not cause an AoE repair loop.
    - Enemy A→B→A retains A's family timer. Verify landed tier replacement, resist
      backoff, no-effect preserving a stronger tier, explicit immunity suppression,
      and unknown outcomes not creating debuff state.
    - Pause/Stop/detach/zone/profile change cancel the active plan and release prep
      intents. BRD/WHM cures remain suppressed during party rotations and resume after
      completion/cancellation. Ordinary member death must not clear other recipients.
    - With two game instances, action3 reports route by caster and target server id;
      completion before landing, landing before completion, and late landing all
      reconcile without blind duplicate casts.
16. [ENG] GEO: luopon placed on the configured enemy list; hate-establish spell
    fires first (cure on the configured player OR offensive cast on the enemy,
    per mode); indi bubble upkept.
17. [ENG] Capability audit at Start: any configured-but-unavailable spell/JA is
    logged once (e.g. ML-gated Rapture via /SCH without a mastered job) — no
    command-error spam in the FFXI chat; addon-side log lines appear in chat
    without reaching the server.
18. [ENG] An action whose target moves out of range is skipped/retried cleanly —
    no crash, no infinite spam (attempt throttling works).
19. [ENG] A JA already active is not re-sent (no "already active" chat errors).
20. [ENG] Keep the PL moving while a spell is queued: no command is sent while
    movement continues, targets/HP keep refreshing, and one deferral message appears
    per movement episode (or every 15 seconds), not a NotStarted failure every three
    seconds. Stop moving and confirm the cast starts only after at least 500 ms
    stationary; start moving again during that window and confirm the wait restarts.
    Repeat while follow mode stops the PL for a queued cast.
21. [ENG] Interrupt a spell and confirm the next spell waits about 2.2 seconds.
    Separately force "Unable to cast spells at this time." (for example by casting
    during the post-JA lockout): the active cast returns NotStarted after the recovery
    window rather than waiting 20 seconds. Confirm a subsequent Started disproves that
    rejection, and a rejection after Started does not abort the in-flight cast. With all
    outcome reporting suppressed, a command with no matching Started returns Unknown
    after four seconds and retries. After Started without Finished, confirm the wait
    follows the resource's quarter-second cast time divided by four + grace + three
    seconds, not a fixed 20 seconds. For example, Cure III's raw value 10 means a
    2.5-second base. An exact local `Interrupted!` message must resolve a started cast
    through the recovery window even when its completion action packet is absent.
    Unknown/rejected outcomes should log target/range/MP/recast, freshly sampled movement,
    addon health, and timestamped recent raw category/param events. Self-target failures
    must show fresh PL XYZ coordinates, not `XYZ=unavailable`. Player-data failure and
    recovery messages must appear only once in the file log. JA/item diagnostics must show
    the correct resource id and recast. Health must come from the PL's sender-keyed traffic,
    not the old attach handshake or another tab. An emergency cure that disappears should
    log its exact ineligibility reason.
22. [ENG] Open Buffs for a member of another alliance party: Regen, Refresh,
    Phalanx II, Adloquium, storms, and Animus are hidden; Protect/Shell/Haste/Flurry
    remain. Confirm no hidden pre-existing assignment is cast. Repeat for a monitored
    party the PL is not in; the same party-only restrictions apply. Enable **Show Spells
    for Current Job** and confirm only spells available to the PL's current main/sub
    jobs and levels remain; disable it to restore the full target-eligible list without
    losing assignments.
23. [ENG] With a lower-HP cure set, take damage and confirm a low-progress self-cure
    arms the guard. Additional damage below 100 HP or below 5% of the learned in-cast/
    healing-set max HP must not trigger another non-emergency cure; the requirement is
    whichever of those two amounts is greater. Reaching it re-enables curing, while
    dropping to the emergency HP threshold bypasses the guard immediately. The result
    is judged only once the PL's HP has updated (up to 2 seconds), so a cure that worked
    must never be logged as having restored 0 HP.
24. [MEM/ENG] With pause-on-death off, let the PL die and confirm its job/levels and the
    last good roster remain displayed rather than changing to 0/0 or producing a capability
    audit. Raise and confirm normal decisions resume. If a live player read is temporarily
    unavailable, new actions must be held without a zone/detach transition; the log reports
    the failure with party-slot context, repeats at most every 30 seconds, and reports recovery
    when valid data returns. Valid-looking player data that disagrees with the party's name,
    server id, job, or level must also be rejected and logged. A failed secondary action-gate
    read must log "Secondary job/level memory read failed; action check skipped" with the same
    raw party context and 30-second rate limit.
25. [ENG] Use CurePlease3 v2.4 and confirm its version handshake is logged. Normal casts
    must still complete through action packets. Ten actions without any acknowledgment must
    log a degraded-health warning with the addon version; a later acknowledgment must log
    recovery. If commands repeatedly produce Unknown with neither an outgoing-command
    acknowledgment nor an action event, the third failure must quarantine only that target
    for 30 seconds; other party members must remain eligible. Silent failures across two
    or more targets must suspend spells for ten seconds while leaving valid JAs/items
    available. After the cooldown, one probe is allowed; a fresh acknowledgment or confirmed
    action clears the suspension. An unqueued/busy-MMF SendFailed result must name the
    transport error and suspend spells immediately without disabling JAs/items. Diagnostics
    must include acknowledgment/action evidence, PL entity status, and target server/entity
    identity. Player-data outages clear this state and resume with a fresh probe.
26. [ENG] With the emergency-HP threshold at 25%, simultaneously inflict Blindness,
    Poison, and Paralysis on the PL/party and drop two members below 25%. The highest-scored
    emergency action must execute before higher-scored Blindna/Poisona/Paralyna, routine
    buffs, and optional Accession/Rapture/Divine Seal prep. A Curaga cluster covering an
    emergency member participates in this arbitration, scored only from its members below
    25%; with just one such member, that member's single cure wins. Otherwise the highest-scored emergency cure
    target wins. Once no emergency remains, ordinary score arbitration resumes. Repeat with
    the PL silenced: no emergency spell command may be sent, while the configured Silence
    recovery item remains eligible. On SCH with Curaga Accession enabled, Accession must
    not be used while silenced.

## Part 7 — Follow & Misc

1. [ENG] Follow: press Follow beside a party member; they are tagged "Following" and the PL
   trails at the configured distance, recovers from obstacles; Stop releases.
2. [UI] Main window title shows `CurePlease3 - <name> <job>` per active tab.
3. [CFG] Version reads 3.0.0.
4. [UI] Logs are written to `<exe folder>\logs\` (not AppData). With two healers running,
   every line names its character, or "Healer 1"/"Healer 2" before one is connected.

## Part 8 — Regression / Stability

1. Run attached + started for 2+ hours: no memory growth spike, no log flood,
   no missed recasts.
2. Attach → detach → reattach 20× across tabs: no leaked handles, addon state
   consistent.
3. All settings pages: change a cure's "Min HP loss" and a buff's "Min" value in their
   tables and save; both are kept after reopening. Open/close 10× — no exceptions; SettingsWindow
   NullReference regression (fixed earlier) stays fixed.
4. Character Info window: open/close repeatedly while zoning — no stale-data
   exceptions.

---

### Known limitations QA should NOT file as bugs (retest notes)

- Ability "Learned" state for non-current jobs reads "Unknown" unless the job
  was used earlier in the login session (client mask limitation).
- Merit-stratagem allocation (Altruism etc.) is not consumed by Character Info;
  classified "Merit" until seen under Arts.
- Exemplar points display only for a mastered main job (client struct tracks
  the current main job only).
- Alliance member buffs are not detectable (HP is).
- BRD recipient recovery refuses uncertain song/slot identities and unproven destructive
  overwrites. Three or more known safe deficits can recover per recipient after settling;
  only unknown or unsafe states remain blocked with a diagnostic.
- BRD recipient freshness currently distinguishes visible/unavailable addon data but
  does not carry a complete observation-age model.
- Instrument swaps, all Clarion persistence/loss cases, retail slot provenance,
  Pianissimo displacement, and live action3 routing require retail verification;
  the .NET harness does not validate Lua syntax or live packet behavior.
