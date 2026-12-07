# Bard rotation review and known issues

## Resolution status

The findings in this review have been implemented. The "current" behavior below
records the pre-fix code and is retained as the diagnosis/history. Current behavior
is documented in `bard-design-notes.md` and covered by the external Bard harness:
capped four/five-song rotations, the post-Clarion dummy, delayed NiTro for First,
Clarion-unavailable fallback, Soul Voice/Marcato exclusion, named Marcato intents,
and cure suppression during party rotations.

## Conclusion

Assuming a declared **+2-song instrument**, four base slots, five songs in **Party Songs**, and the separate **Clarion Song** field left blank:

- **Four-song NiTro rotation:** currently correct.
- **Five-song immediate-NiTro rotation:** incorrect; the post-Clarion dummy is missing.
- **Five-song delayed-NiTro rotation:** possible only by manually enabling NiTro mid-rebuild; there is no automatic delayed phase.
- **Soul Voice/Marcato:** the game allows both abilities, but their song-effect bonuses do not stack. Cure-Please currently wastes Marcato while the superior Soul Voice effect is active.
- **Song-list limits:** not enforced safely. Extra songs and dummies can overwrite earlier ones.

This document records a code review only; no code changes were made as part of the review.

## Scenario comparison

`G` = configured good song, `D` = dummy song. Marcato is omitted from these sequences because it is inserted before its configured song.

| Scenario | Required sequence | Current sequence | Verdict |
|---|---|---|---|
| Four songs, immediate NiTro | G1, G2, D1, D2, G3, G4 | G1, G2, D1, D2, G3, G4 | **Matches** |
| Five songs, immediate NiTro | G1, G2, D1, D2, G3, G4, Clarion, D1, G5 | G1, G2, D1, D2, G3, G4, Clarion, G5 | **Missing post-Clarion dummy** |
| Five songs, delayed NiTro, dummies first | D1–D4, Clarion, D5, NiTro, G1–G5 | Same only if NiTro is disabled initially and manually enabled after D5 | **Not automated** |

The four-song behavior comes from the cold-start rotation builder at `src/CurePlease/Core/Modules/BardModule.cs:898`. The five-song problem occurs because, once the initial dummies are observed, they are removed from the rotation and only real songs remain (`BardModule.cs:921-952`). Clarion is then treated merely as permission to cast the next overflow song.

Without the post-Clarion dummy, good song 5 can overwrite an existing real song instead of a sacrificial dummy. Therefore, the current code cannot guarantee five good songs at the end.

## Detailed findings

### 1. Party songs are not capped at four without Clarion Call

`BuildRotation` adds every valid party song regardless of available slots (`BardModule.cs:900-908`).

The only protection is at `BardModule.cs:301-305`, and it applies only when `UseClarionCall` is enabled:

- **Five songs, Clarion enabled:** song 5 waits for Clarion. This part is correct.
- **Five songs, Clarion disabled:** song 5 is still cast and overwrites something.
- **Six or more songs:** even with Clarion active, songs beyond the fifth can still be cast.

The warning at `BardModule.cs:256-264` explicitly describes the overwrite but does not prevent it.

**Required fix:** create a hard eligibility boundary:

- Normally offer only `PartySongs.Take(BaseSlots)`.
- Permit one additional song only when Clarion is active or is about to be used by the plan.
- Never offer songs beyond `BaseSlots + 1`.
- Log ignored entries once rather than allowing them to overwrite active songs.

### 2. Dummy songs are not capped or divided into phases

Every configured dummy is inserted into the cold-start rotation (`BardModule.cs:910-951`). There is no four/five-slot cap.

Consequences include:

- Five dummies with Clarion disabled can cause the fifth dummy to overwrite an earlier song.
- The dummy-completion latch may never occur if it expects more simultaneous dummy buffs than the current slots permit.
- In a dummies-first rebuild with Clarion enabled but unavailable, the positional walk reaches dummy 5 and stops there. It never advances to the real songs.
- The single `_coldStartDummiesDone` flag cannot represent both the initial dummy phase and the separate post-Clarion dummy.

**Required fix:** distinguish these phases explicitly:

- **Middle/four-song:** two initial dummies.
- **Middle/five-song:** two initial dummies, then one post-Clarion dummy.
- **First/five-song delayed NiTro:** four initial dummies, then one post-Clarion dummy.
- Limit dummy eligibility to the current slot structure; do not blindly add the entire list.

If Clarion is unavailable during a dummies-first rebuild, fall back to the four-real-song rotation rather than waiting indefinitely with only dummies active.

### 3. Delayed NiTro is not a planner mode

Nightingale and Troubadour are offered whenever any needed song is being considered (`BardModule.cs:364-390`), and `holdForJa` prevents singing while they are ready or pending (`BardModule.cs:275-286`).

Therefore, enabling NiTro from the beginning always produces:

```text
NiTro → dummies → remaining songs
```

It cannot produce:

```text
D1–D4 → Clarion → D5 → NiTro → G1–G5
```

unless the user changes the setting at precisely the right moment.

**Required fix:** make NiTro permission phase-dependent. For the five-song `First` strategy, suppress NiTro during all dummy steps and enable it immediately before good song 1. Both `OfferPrepAbilities` and `holdForJa` must use the same phase decision; changing only one would either cast NiTro early or stall the songs.

### 4. Cure-Please uses Marcato despite active Soul Voice

Soul Voice does not prevent Marcato from being used, but their song-effect bonuses do not stack: Soul Voice provides **+100% song effect**, while Marcato provides **+50%**. Soul Voice is therefore superior, and Marcato should not be spent when Soul Voice has been used and is still active.

Cure-Please offers Soul Voice first (`BardModule.cs:356-362`), but the Marcato logic at `BardModule.cs:395-400` does not check for Soul Voice. `OfferSong` also continues holding the configured song for Marcato at `BardModule.cs:307-315`.

Thus the current sequence can be:

```text
Soul Voice → NiTro → Marcato → configured song
```

**Required fix:** when Soul Voice is active:

- Do not offer Marcato.
- Do not hold the configured song waiting for Marcato.
- Cast the song normally.

The Soul Voice condition must be applied in both places. Changing only the ability offer would leave the song stalled while Marcato is ready.

This also matches Singer's behavior, which explicitly requires Soul Voice to be absent before using Marcato.

### 5. Another Bard song can steal Marcato

Pianissimo and enemy-song candidates are added before the party rotation (`BardModule.cs:245-248`). After Marcato fires, those candidates remain eligible.

Their scores can exceed the configured party song:

- Enemy song: `SongWeight + 3` at `BardModule.cs:701`.
- Pianissimo song: `SongWeight + 2` at `BardModule.cs:624`.
- Party song: only a small positional bonus at `BardModule.cs:332`.

The engine selects the highest score (`src/CurePlease/Core/Engine.cs:452`), so an enemy or Pianissimo song can consume Marcato before the intended party song.

**Required fix:** reserve Marcato for its configured song. Either:

- Suppress every other song while that Marcato pairing is pending, or
- Extend the existing prep-intent mechanism to recognize Marcato and song consumption.

### 6. The separate Clarion Song can create a sixth real song

`BuildRotation` appends `ClarionSong` after all party songs (`BardModule.cs:902-906`).

If Party Songs already contains five entries and Clarion Song is also configured, the planner targets six real songs. That conflicts with the requested “top four, or five with Clarion” rule.

**Recommended fix:** make Party Songs the sole ordered source:

- Entries 1–4: normal rotation with a +2 instrument.
- Entry 5: Clarion-only song.
- Entries beyond 5: ignored with a diagnostic.

For compatibility, an existing separate Clarion Song could be migrated into the fifth party-song position when that position is empty.

### 7. The BRD must not cure while a song rotation is in progress

While the BRD is executing a song rotation, the BRD must not cast cures. This rule applies regardless of sub-job, including the viable **BRD/WHM** combination. BRD/NIN and BRD/DNC may be more common because of dual wield, but they do not change the requirement.

The current engine can select higher-priority cures between song actions. Besides delaying the rotation and consuming the NiTro window, this violates the required singing behavior.

**Required fix:** expose a rotation-in-progress state and suppress this BRD's Cure/Curaga candidates until the rotation completes. Cures may resume afterward. This restriction applies only to the singing BRD, not to other characters or Cure-Please instances.

## Can immediate NiTro finish before expiring?

**Normally, yes—but it is not guaranteed.**

Both [Nightingale](https://www.bg-wiki.com/ffxi/Nightingale) and [Troubadour](https://www.bg-wiki.com/ffxi/Troubadour) have a base duration of **60 seconds**, with equipment able to extend that.

At default settings, the required eight-song sequence has approximately:

- 2.5 seconds per job ability.
- 0.4 seconds configured grace after each completed song.
- A 0.5-second default engine interval.
- Actual casting and packet-processing time.

With Nightingale working, the full sequence should comfortably fit within 60 seconds. However, the current code has no deadline or expiry recovery. These can consume the window:

- Song recasts blocking the positional rotation.
- Interrupted casts, their 2.2-second recovery window, or a four-second
  no-start retry; only a started cast with no completion retains the 20-second ceiling.
- Higher-priority cures (which the new rule prohibits during a song rotation).
- Interleaved Pianissimo or enemy songs.
- Nightingale being unavailable, leaving longer Troubadour-only casts.

If Troubadour expires, later songs are simply recorded and cast without it; the planner does not abort or repair the partially boosted rotation. The delayed-NiTro strategy is therefore more robust because no NiTro time is spent on the initial four dummies.

Regarding exact reuse time: current readiness checks use `GetAbilityRecast` (`BardModule.cs:1151-1169`), so they use the client's live recast rather than a hardcoded ten minutes. If future logic predicts reuse before the timer begins, it must use **Bard Group II merit ranks** because Nightingale and Troubadour recast reduction depends on those merits. `FFXI.Memory.PlayerTools.GetMeritRank(jobId, meritGroup, meritIndex)` now exposes these directly: BRD is job 10, Group II is group 2, and Nightingale/Troubadour are zero-based indices 0/1.

## Recommended implementation shape

Replace the flattened cold-start list with a small phase-based rebuild plan:

1. Determine the four- or five-song target.
2. Select immediate-NiTro/Middle or delayed-NiTro/First.
3. Generate explicit song, Clarion, and NiTro phases.
4. Advance only after the expected buff structure is observed.
5. Cap all party and dummy entries before generating steps.
6. Skip Marcato under Soul Voice and reserve it otherwise.
7. Fall back to four songs if Clarion cannot be used.
8. Suppress this BRD's cures until the song rotation completes, including on BRD/WHM.

## Missing regression coverage

The existing headless tests cover the basic four-song rebuild, isolated Marcato, and a simple Clarion overflow. They do **not** cover:

- Five-song dummy sequencing.
- Party-song and dummy-list caps.
- Delayed NiTro.
- Clarion-unavailable fallback.
- Soul Voice combined with Marcato.
- Marcato being stolen by Pianissimo or enemy songs.
- BRD/WHM receiving a cure candidate during a rotation: the cure must be suppressed, then allowed after the rotation.

Those should become explicit regression scenarios when implementation begins.
