# CurePlease3 — White Mage (WHM) Testing Guide

This guide checks that CurePlease3 heals and supports correctly as a White Mage.
Anyone can run these tests — no programming knowledge needed. Each test tells you
what to do and what you should see. If something different happens, write down the
test number and what you saw.

**Words used in this guide:**

- **Log** — the text box at the bottom of the CurePlease3 window. It explains every
  action the program takes or skips.
- **Threshold** — the HP percentage you choose. Example: "cure at 75%" means the
  healer casts when someone drops to 75% HP or lower.
- **-na spells** — the removal spells: Poisona, Paralyna, Silena, Cursna, etc.
- **Afflatus** — WHM's stance ability: Solace (stronger cures) or Misery
  (stronger Cura/Banish). Only one can be active at a time.

---

## Before you start

1. Attach both the PL (your white mage) and monitored characters, then open **Settings**.
2. On the **Healing** page, turn cures **on** and set simple starting values:
   party members cure at 75%, only 1 injured member needed, Curaga off for now.
3. On the **White Mage** page, turn WHM job abilities **on**.
4. On the **Debuff Removal** page, turn it **on** and tick Poisona and Paralyna.
5. Save the profile. Be in a party with at least one other player.
6. Press **Start**.

---

## Test 1 — Basic curing

1. Have a party member take damage so they drop below 75% HP.
2. **You should see:** the WHM casts a Cure on them within a second or two, and the
   log names the player and the cure tier.
3. Let them get healed to full. **You should see:** no more cures are cast.
4. Hurt them again, but only slightly (still above your threshold).
   **You should see:** no cure — small damage is ignored.
5. Repeat with the WHM as the injured target while in the party. **You should see:**
   self-cures use the WHM's actual HP and max HP, including through cure/idle gear swaps.
   After recovery, no low-tier self-cure spam should continue from stale party-slot HP.

**Pass:** cures happen only below the threshold, stop at full HP, and include the PL.

---

## Test 2 — Cure tiers

*Checks: the WHM picks a sensible cure strength — not always the biggest.*

1. Set the cure threshold to 50%. Have a member lose a little HP past the line.
   **You should see:** a small cure (Cure II/III), not Cure VI.
2. Have them lose a LOT of HP. **You should see:** a bigger cure tier.
3. Turn on "undercure" and "overcure" options and put your best cure on cooldown
   (cast it manually first). **You should see:** the WHM falls back to another tier
   instead of doing nothing.
4. Self-cure with a cure set whose max HP is lower than the idle set. If the actual HP
   gain is less than half the deficit that triggered the cast (for example 88 HP gained
   against a 500 HP deficit), the log reports the low gain and another self-cure waits
   for further damage. At the same or higher HP, no repeat is offered. The required new
   damage is at least 100 HP or 5% of the learned in-cast/healing-set max HP, whichever
   is greater; smaller damage does not clear the guard, and reaching that amount does.
   A normal partial cure gaining at least half the deficit does not arm this guard.
   At or below the emergency HP threshold, self-cures remain eligible even while the
   guard is active.

**Pass:** low-yield gear-capped cures do not repeat without new damage, while genuine
injury, emergencies, and normal partial cures continue to heal; a missing tier never stalls healing.

---

## Test 3 — Curaga (area healing)

1. Turn **Curaga on**: require 2 injured members at 75% HP.
2. Have 2 members stand within 10 yalms of one another, both below 75%.
   **You should see:** Curaga outscores the competing single cure and heals both.
3. Have only 1 reachable member below 75%, or separate the 2 injured members so no center
   covers both. **You should see:** a single cure instead. The rate-limited Curaga log
   explains the reachable count or best AoE coverage.
4. Repeat step 2 with both members at or below the emergency-HP threshold.
   **You should see:** Curaga competes as an emergency action rather than being suppressed
   merely because a single emergency cure exists. Its evaluation log shows the score and
   emergency state; if another emergency action wins, a deferral log shows both scores.
5. Repeat with one monitored or high-priority member in the cluster. **You should see:**
   that member counts at their configured priority and the other recipient at their own.
6. Drop only one clustered member below the emergency-HP threshold, leaving the other
   lightly hurt. **You should see:** a full single cure on the member in danger first.

**Pass:** valid two-member clusters are not starved by single cures, range/count failures
remain single-target, and normal or emergency arbitration is visible in the log.

---

## Test 4 — Cure priority

1. On the **Priorities** page, add one party member's name as high priority.
2. Hurt that member AND another member at the same time.
   **You should see:** the high-priority member is cured first.

**Pass:** listed names get healed before everyone else.

---

## Test 5 — Afflatus stances

1. On the White Mage page, tick **Afflatus Solace**. Wait a moment.
   **You should see:** Afflatus Solace is used and its icon appears in game.
2. Now tick **Afflatus Misery** instead. **You should see:** Solace is unticked
   automatically (only one stance can be chosen), and Misery is used in game.
3. Try this on a job that is NOT main-job WHM (e.g. RDM/SCH): the page should make
   clear these are main-job-only.

**Pass:** only one stance selectable at a time; the chosen one is kept up.

---

## Test 6 — Divine Seal (stronger cure)

1. On the **Healing** page, set "Divine Seal before critical cures" to 35% HP and
   leave the emergency-HP threshold at its default 25%.
2. Have a member drop to 26–35%. **You should see:** Divine Seal is used first,
   then the cure — the cure lands roughly twice as big.
3. Drop them to 26–35% again while Divine Seal is on cooldown.
   **You should see:** a normal cure — no waiting, no error spam.
4. With Divine Seal and Rapture ready, give a member a removable debuff and drop
   them to 25% or below. **You should see:** the emergency cure goes immediately,
   before either prep JA or routine debuff removal. If the PL is silenced, the
   configured recovery item must instead remain eligible because no spell can cast.

**Pass:** Divine Seal is spent only on non-emergency critical cures and only when
ready; emergency cures take precedence over prep and routine removals.

---

## Test 7 — Devotion (give your MP away)

1. On the White Mage page, enable **Devotion**, set "target MP at or below" to 20%,
   and leave the target blank (any member).
2. Have a mage party member burn their MP below 20%.
   **You should see:** the WHM uses Devotion on them and they gain MP.
3. Note: Devotion is a merit ability — it only works on main-job WHM.

**Pass:** Devotion fires at the MP threshold on the right target.

---

## Test 8 — Removing ailments (-na spells)

1. Have a party member get poisoned. **You should see:** Poisona is cast on them.
2. Have two members paralyzed. **You should see:** Paralyna on each.
3. Get a party member put to **sleep**. **You should see:** they are woken with a
   cure (per the Debuff Removal page setting).
4. Get the **WHM silenced**. **You should see:** the WHM uses Echo Drops (or Remedy,
   whichever you configured) on themselves — as long as the item is in inventory.

**Pass:** ailments are removed with the right spell; a silenced WHM self-recovers
with an item.

### Zombie / Curse (Recovery), status 20

1. On WHM main 65+, learn Sacrifice and enable **Zombie (ST20)** on the Debuff
   Removal page. Leave WHM stance upkeep disabled to verify the removal's own prep.
2. Apply Zombie to another member of the PL's own party, with no Afflatus stance up.
   **You should see:** Afflatus Solace first, then one Sacrifice on that member; no
   Cursna, Accession, or Divine Seal is used for this removal.
3. Repeat with Afflatus Misery active. **You should see:** Solace replaces Misery
   before Sacrifice; Misery upkeep must not overwrite the pending Solace prep.
4. Apply Zombie to the PL. **You should see:** no Sacrifice self-cast. Also verify
   that a monitored character in another party is not targeted.

**Pass:** Zombie is removed only through Solace-backed Sacrifice on a valid own-party
target, with no repeated stance or removal commands while results are pending.

---

## Test 9 — Yagrush (mythic weapon, if you own it)

*Skip this test if you do not have Yagrush.*

1. On WHM main, leave **Auto-detect Yagrush for group -na/Erase** enabled.
2. Equip Yagrush (any version, even level 75), or keep it in a portable container and
   configure GearSwap to equip it for -na/Erase casts.
3. Have two members poisoned. **You should see:** one Poisona removes poison from
   everyone in range — the WHM does not need Accession for group -na spells.
4. Repeat with the auto-detect option off. **You should see:** individual removals unless
   another configured grouping mechanism is used.

**Pass:** -na spells (including Erase) become AoE when Yagrush is equipped for the cast;
ownership alone must not be treated as proof that GearSwap equipped it.

---

## Test 10 — Alliance healing

1. Join an alliance (2–3 parties). **You should see:** alliance members appear in
   the CurePlease3 party grid.
2. Have an alliance member from ANOTHER party drop below the cure threshold.
   **You should see:** they are cured like any party member. (Their buffs will not
   show — that is a game limitation, not a bug.)

**Pass:** alliance members are healed; missing buff icons for them are expected.

---

## Test 11 — PL safety and reapplied debuffs

1. Enable **Bio** and **Poison** removal. On the Healing page, set the PL safety
   threshold to 60% and keep the normal cure threshold above 60%.
2. Give the PL Bio and Poison, then let the PL fall to exactly 60% with a cure available.
   **You should see:** the PL cure before routine Erase. Poisona and recovery items remain
   eligible; the safety gate is not a global debuff-removal pause.
3. Put every usable cure on recast or disable their tiers. **You should see:** Erase can
   continue because no direct PL cure is available. The rate-limited log explains the PL's
   HP, threshold, active locks, and each cure tier's disabled/recast/MP state.
4. Against Zerde or another source that rapidly reapplies one debuff, allow three confirmed
   persistent/clear-reapplied removals within 15 seconds across any party members.
   **You should see:** a party-wide 30-second suppression message for that spell/debuff,
   no further Erase loop for the reapplied effect, and continued healing. Unrelated
   removals remain eligible, and a controlled removal probe resumes after the cooldown.
5. During Sleep, Stun, Terror, or another full lock, **you should see:** a rate-limited
   incapacitation log with its cause and current PL HP rather than an unexplained action gap.

**Pass:** PL healing wins before the emergency threshold, party-wide auras cannot monopolize
the healer, and periods with no cure have actionable diagnostics.

---

## When you are done

The white mage passes overall if:

- Nobody who needs a cure is ignored, and nobody at full HP is cured.
- Cure size matches the damage; Divine Seal and priority rules are respected.
- Only one Afflatus stance runs, and it stays up.
- Ailments are removed with the correct spell or item every time.
- The game chat is never flooded with error messages; every skip in the log has a
  reason.

Report any test number that did not match, along with what the log showed
(logs are saved in the `logs` folder next to the program).
