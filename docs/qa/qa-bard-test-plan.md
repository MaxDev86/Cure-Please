# CurePlease3 — Bard (BRD) Testing Guide

This guide checks that CurePlease3 sings bard songs correctly. Anyone can run these
tests — no programming knowledge needed. Each test tells you what to do and what you
should see. If what you see is different, write down the test number and what happened.

**Words used in this guide:**

- **Song rotation** — the list of songs the bard keeps active on the party, in order.
- **Dummy song** — a cheap, throwaway song (Army's Paeon) sung only to hold a song
  slot open so a real song can replace it later.
- **Buff** — the icon a song gives you, shown at the top of the game screen.
- **Log** — the text box at the bottom of the CurePlease3 window. It tells you what
  the program is doing and why.
- **JA (Job Ability)** — bard abilities like Nightingale, Troubadour, Marcato,
  Clarion Call, Pianissimo.

**Your bard's instruments and what they do:**

| Instrument | What it does |
|---|---|
| Marsyas | Needed to sing Honor March; grants no extra song slots |
| Loughnashade (119 II) | Needed for Aria of Passion; lets you keep 3 songs instead of 2 |
| Loughnashade (119 III) | Needed for Aria of Passion; lets you keep 4 songs instead of 2 |
| Daurdabla (90/95) | Lets you keep 3 songs instead of 2 |
| Daurdabla (99) | Lets you keep 4 songs instead of 2 |

Normally a bard keeps 2 songs up. A +1 instrument allows 3 songs and a +2 instrument
allows 4. Clarion Call adds one more slot, so a four-song instrument setup can keep 5.
Select exact instrument stages in CurePlease3; generic `Daurdabla` and `Loughnashade`
entries are ambiguous and cannot be used for these multi-slot tests.

---

## Before you start (IMPORTANT — read fully)

CurePlease3 only *says* the song commands. Your **GearSwap script** (a lua addon in
the game) is what actually changes your instruments. Before testing, make sure your
GearSwap script does these three things:

1. Puts on **Marsyas** when you sing Honor March.
2. Puts on **Loughnashade (119 III)** when you sing Aria of Passion.
3. Puts on **Daurdabla (99)** when you sing the dummy songs (Army's Paeon I and II) —
   and does NOT use any song-duration gear for them. The dummies must wear off
   quickly so the real songs replace them and not each other.

**Now set up CurePlease3:**

1. Attach both the PL and monitored characters and open **Settings**.
2. On the **Bard** page, turn Bard **on**.
3. In the instruments list, add: `Marsyas`, `Daurdabla (99)`, `Loughnashade (119 III)`.
4. In the party songs list, add exactly these 4 base songs in order:
   `Honor March`, `Aria of Passion`, `Valor Minuet V`, `Valor Minuet IV`.
5. In the dummy songs list, add: `Army's Paeon II`, `Army's Paeon`.
6. For the 5th-song test later, set the separate Clarion song to `Blade Madrigal`;
   do not add it to the base party-song list.
7. Save the profile.
8. Be in a party with at least one other player for these tests.

---

## Test 1 — Singing from scratch (4 songs)

*Checks: the bard builds up songs correctly when starting with no song buffs.*

1. Zone into a new area or re-log so you have **no song buffs at all**.
2. Use all 4 party songs. Set dummy placement to **Middle**. Keep the dummy songs
   listed.
3. Press **Start** in CurePlease3.
4. Watch the log. You should see the songs being sung in this rough order:
   Honor March, Aria of Passion, then the two dummy songs, then Minuet V and
   Minuet IV (each real song replaces a dummy).
5. When it finishes, check your buffs in game. **You should see:** all 4 real songs
   on you and every party member, and **no Paeon dummy left over**.
6. Set dummy placement to **First** and add `Army's Paeon III` and `Army's Paeon IV` so four
   distinct dummies are configured, then zone or re-log for another clean start. The singing
   order changes: four dummies come first, followed by the real pass, with NiTro between them
   when that option is enabled and both abilities are ready. The end result must be the same:
   4 real songs, no dummies. With fewer than four dummies, the planner intentionally warns
   and falls back to Middle instead of performing this test.

**Pass:** both placements end with exactly the 4 real songs up on everyone.

---

## Test 2 — The 5th song (Clarion Call)

*Checks: the 5th song works using the Clarion Call ability.*

1. Keep only the original 4 songs in the base party-song list. Turn **Clarion Call on**
   and set the separate Clarion song to `Blade Madrigal`.
2. Make sure Clarion Call is ready in game (not on cooldown). Enable NiTro and make sure
   Nightingale and Troubadour are also ready for the expected sequences below.
3. Zone or re-log so you have no song buffs, then press **Start**.
4. With **Middle** placement, **you should see:** good songs 1–2, dummies 1–2,
   good songs 3–4, Clarion Call, one dummy, then good song 5. The post-Clarion
   dummy is required; it prevents good song 5 from overwriting a real song.
5. For **First** placement, add `Army's Paeon III`, `Army's Paeon IV`, and
   `Army's Paeon V` so five distinct dummies are configured. **You should see:**
   dummies 1–4, Clarion Call, dummy 5, then NiTro and good songs 1–5. NiTro must
   not fire before or during the dummy phase.
6. Use Clarion Call yourself manually, wait a few seconds, then strip your songs
   (re-log) and press Start again while Clarion Call is still on cooldown.
   **You should see:** the bard keeps 4 songs up and does NOT spam errors trying
   to sing the 5th. A dummies-first rebuild falls back to real songs after four
   dummies instead of waiting with only dummies active.
7. On BRD/WHM, keep a party member injured during a rebuild. **You should see:**
   no Cure/Curaga from the BRD until the song rotation completes.

**Pass:** exactly 5 real songs and no dummy remain when Clarion Call is ready;
a clean 4-song rotation when it is not; no cures interrupt either rotation.

---

## Test 2A — Loughnashade for every song (no Daurdabla)

*Checks: Loughnashade 119 III grants 2 extra song slots, so a bard can sing everything
with Loughnashade and only swap to Marsyas for Honor March.*

1. In settings, remove `Daurdabla (99)` from the instruments list so only `Marsyas`
   and `Loughnashade (119 III)` remain. Keep all 4 base party songs and both dummy songs.
2. Change your GearSwap script: equip **Loughnashade 119 III for every song except Honor
   March** (which uses Marsyas) — including the dummy songs (still with no
   song-duration gear on the dummies).
3. Zone or re-log for a clean start, then press **Start**.
4. **You should see:** the same build-up as Test 1 — 4 real songs on everyone, no
   dummies left over. Aria of Passion still works (it needs Loughnashade 119 II/III),
   and Honor March still works (Marsyas).
5. Turn Clarion Call on and repeat Test 2. **You should see:** the 5th song works
   here too.
6. **You should also see:** the instrument swaps in game — Loughnashade 119 III for
   everything except Honor March.

> Caveat for the tester: generic `Loughnashade` is intentionally ambiguous and blocks
> affected multi-slot plans. Loughnashade 119 II grants only +1 slot and cannot run
> this four/five-song test; use the exact 119 III entry.

**Pass:** identical results to Tests 1–2 with Loughnashade 119 III as the workhorse
instrument.

---

## Test 3 — Nightingale + Troubadour (longer songs)

*Checks: NiTro is spent on a full refresh pass, not on an isolated song repair.*

1. Turn **Nightingale + Troubadour on** in settings.
2. Have the full song set running with Nightingale and Troubadour ready. Pause before any
   individual song repair begins. Temporarily raise **Refresh margin** enough that every
   current song is inside the margin, but keep it below the expected duration of a freshly
   re-sung song. Resume so the whole set qualifies for a full maintenance pass together.
3. Watch the log and the game. **You should see:** Nightingale used first, then
   Troubadour, and only *then* the refreshed song sequence. The first song must never come
   before the abilities. Restore your normal refresh margin after this check.
4. While the other songs are comfortably outside their refresh margins, dispel one song.
   **You should see:** only that song is repaired, without spending Nightingale or
   Troubadour and without rebuilding the rotation.
5. Put both abilities on cooldown, then repeat the full-pass setup from step 2.
   **You should see:** the songs are still refreshed without NiTro. The bard does not
   freeze or spam either ability.

**Pass:** both abilities precede a full refresh when both are ready; isolated repairs
and unavailable NiTro do not stall or waste the abilities.

---

## Test 4 — Marcato with Honor March

*Checks: the Marcato ability is spent only on the song you choose.*

1. Turn **Marcato on** and set its song to `Honor March`.
2. Remove just Honor March (Finale works if you sing only it on yourself, or dispel).
3. **You should see:** Marcato is used, then Honor March is sung right after — and
   no other song "steals" the Marcato.
4. If two songs need re-singing at the same time, only Honor March gets Marcato.

**Pass:** Marcato always lands on Honor March.

---

## Test 5 — Soul Voice (optional, off by default)

*Checks: Soul Voice is only used when you ask for it.*

1. Leave Soul Voice **off**. Run the bard for a while.
   **You should see:** Soul Voice is never used.
2. Turn Soul Voice **on** while it is ready in game. Wait for a refresh.
   **You should see:** Soul Voice is used, and any song that was already running
   without it is sung again once, so every song gets the stronger version.

**Pass:** Soul Voice never fires on its own; when enabled, all songs get upgraded.

---

## Test 6 — Keeping songs up

*Checks: the bard maintains songs without wasting casts.*

1. With all songs running, watch the bard for a few minutes.
   **You should see:** no songs are sung while everything is already up.
2. Songs should be re-sung *before* they wear off — your buff icons should never
   reach zero. Watch for any song blinking out before being re-sung.
3. Have **one** song dispelled by a monster. **You should see:** only that one song
   is re-sung — the bard does not rebuild everything.
4. Die and get raised (or zone). **You should see:** the full rebuild from Test 1
   happens again, including the dummy songs.

**Pass:** no idle casts, no gaps in buffs, single-song fixes stay small, full wipe
rebuilds fully.

---

## Test 7 — Pianissimo (song for one player)

*Checks: single-target songs land on the right person.*

1. In settings, add a Pianissimo entry: pick a party member's name and a song
   (for example, a mage gets `Mage's Ballad II`).
2. **You should see:** the Pianissimo ability is used first, then the song lands on
   that one player only. Your party songs are not disturbed.
3. Have that player run far away or leave the party. **You should see:** the log
   says the target is not reachable; the bard skips it and tries again later —
   no error spam.

**Pass:** the right person gets the song; missing targets are handled quietly.

---

## Test 8 — Enemy songs (Elegy etc.)

*Checks: debuff songs are kept on the monster you are fighting.*

1. In settings, add `Carnage Elegy` to the enemy song list.
2. Attack a monster. **You should see:** Elegy is sung on the monster, and re-sung
   before it wears off.
3. Switch to a different monster. **You should see:** the bard promptly puts Elegy
   on the new target.

**Pass:** the current target always has the debuff songs.

---

## Test 9 — Honor March and Aria of Passion

*Checks: instrument-only songs bypass the idle known-spell mask only when their required
instrument is declared or equipped.*

1. With Marsyas in your instrument list, press Start.
   **You should see:** Honor March is sung normally. (The game tells CurePlease3
   the song is "not learned" — the program is supposed to ignore that. This is
   correct behavior, not a bug.)
2. Remove `Marsyas` from the instrument list and remove Honor March from your buffs.
   **You should see:** the fresh plan is rejected with a message that Honor March requires
   Marsyas. No Honor March command is sent and no failed-cast retry loop occurs.
3. Repeat the equivalent check for Aria of Passion by removing both Loughnashade 119 II
   and 119 III. **You should see:** the plan reports that Aria requires one of those exact
   stages instead of attempting the song.
4. To test runtime failure handling separately, leave the required instrument declared but
   temporarily prevent GearSwap from equipping it. **You should see:** repeated genuine
   cast failures disable that song for the session rather than spamming forever. Restore
   the correct GearSwap configuration after this check.

**Pass:** declared instruments allow the instrument-gated casts; missing declarations reject
the plan before casting, while genuine runtime failures receive bounded retry handling.

---

## Test 10 — Awkward situations

1. **Party member too far away:** have one member stand more than ~10 yalms away,
   then trigger a refresh. **You should see:** the song still goes out for everyone
   in range; the log notes the far member instead of stalling.
2. **Bard as sub-job (/BRD):** only 2 songs fit. **You should see:** the rotation
   cleanly keeps the first 2 songs; dummies and Clarion Call are never attempted.
3. **Silenced bard:** get silenced by a monster. **You should see:** singing stops
   quietly (no error spam) and resumes once silence is removed.
4. **Pause button:** press Pause in the middle of singing. **You should see:** no new
   commands are sent and the active plan is cancelled. Press **Resume**: the bard reconciles
   the songs currently visible and creates a new plan as needed; it does not blindly continue
   the cancelled step sequence.

**Pass:** each situation is handled calmly — nothing crashes, nothing spams, and resume
uses current song evidence rather than assuming the interrupted plan completed.

---

## When you are done

The bard passes overall if:

- After any rebuild, everyone in the party has exactly the active base songs plus the
  Clarion song when its slot is available — no dummies left, no missing songs.
- Abilities (Nightingale, Troubadour, Marcato, Clarion Call, Pianissimo) are used
  *before* the song or pass they belong to, never after.
- Nothing ever floods the game chat with error messages.
- Every time the bard skips something, the log says why.

Report any test number that did not match, along with what the log showed at the time
(logs are saved in the `logs` folder next to the program).
