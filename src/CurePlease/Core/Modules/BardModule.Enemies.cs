using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    public sealed partial class BardModule
    {
        private sealed class EnemyCastHistory
        {
            public string SongName;
            public string MobName;
            public StatusEffect Family;
            public int ResistCount;
            public bool ImmuneConfirmed;
            public DateTime NextRetryUtc;
            public int LastResultCode;
            public ActionTargetOutcome LastOutcome;
        }

        private readonly Dictionary<(uint MobId, int SongId), EnemyCastHistory> _enemyCastHistory =
            new Dictionary<(uint MobId, int SongId), EnemyCastHistory>();
        private readonly Dictionary<int, string> _configuredEnemySongs = new Dictionary<int, string>();
        private ActionLanding[] _tickActionEvents = Array.Empty<ActionLanding>();
        private static readonly TimeSpan EnemyOutcomeWindow = TimeSpan.FromSeconds(15);

        private void RefreshEnemySongCatalog(BardSettings bard)
        {
            _configuredEnemySongs.Clear();
            foreach (string configured in bard.EnemyDebuffSongs ?? new List<string>())
            {
                string songName = configured?.Trim();
                if (!string.IsNullOrWhiteSpace(songName))
                {
                    int spellId = SpellIdFor(songName);
                    if (spellId != 0)
                    {
                        _configuredEnemySongs[spellId] = songName;
                    }
                }
            }
        }

        private void ProcessObservedActions(GameSnapshot snapshot, CurePleaseSettings settings)
        {
            foreach (ActionLanding action in _tickActionEvents)
            {
                string songName = SongNameForSpell(action.SpellId, settings.Bard);
                foreach (ActionTargetResult target in action.Targets)
                {
                    if (!string.IsNullOrEmpty(songName) && _configuredEnemySongs.ContainsKey(action.SpellId))
                    {
                        ApplyEnemyTargetResult(action.SpellId, songName, target,
                            target.TargetId == snapshot.TargetId ? snapshot.TargetName : null);
                    }

                    if (target.Outcome != ActionTargetOutcome.Landed)
                    {
                        continue;
                    }

                    StatusEffect family = FamilyOf(songName);
                    if (family == 0 && Enum.IsDefined(typeof(StatusEffect), target.ResultCode))
                    {
                        family = (StatusEffect)target.ResultCode;
                    }

                    RecipientSongState recipient = _recipients.Values.FirstOrDefault(state =>
                        state.Key.ServerId != 0 && state.Key.ServerId == target.TargetId);
                    if (recipient == null || family == 0)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(songName))
                    {
                        TrackRecipientLanding(snapshot, settings, recipient, songName);
                    }

                    if (!_landings.TryGetValue(family, out KeyValuePair<DateTime, HashSet<string>> landing)
                        || DateTime.UtcNow - landing.Key > TimeSpan.FromSeconds(15))
                    {
                        landing = new KeyValuePair<DateTime, HashSet<string>>(DateTime.UtcNow,
                            new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    }

                    landing.Value.Add(recipient.Key.DisplayName);
                    _landings[family] = new KeyValuePair<DateTime, HashSet<string>>(DateTime.UtcNow, landing.Value);
                }

                if (songName != null && songName.Equals("Magic Finale", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (ActionTargetResult target in action.Targets.Where(target =>
                        target.Outcome == ActionTargetOutcome.Landed))
                    {
                        foreach ((uint MobId, StatusEffect Family) key in _enemySongs.Keys
                            .Where(key => key.MobId == target.TargetId).ToList())
                        {
                            _enemySongs.Remove(key);
                        }
                    }
                }
            }
        }

        private string SongNameForSpell(int spellId, BardSettings bard)
        {
            if (_configuredEnemySongs.TryGetValue(spellId, out string enemy))
            {
                return enemy;
            }

            IEnumerable<string> configured = (bard.PartySongs ?? new List<string>())
                .Concat(bard.DummySongs ?? new List<string>())
                .Concat((bard.PianissimoTargets ?? new List<PianissimoTarget>()).Select(target => target.Song))
                .Concat(bard.EnemyDebuffSongs ?? new List<string>())
                .Concat(new[] { bard.ClarionSong, "Magic Finale" });
            foreach (string song in configured.Where(song => !string.IsNullOrWhiteSpace(song)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (SpellIdFor(song) == spellId)
                {
                    return song.Trim();
                }
            }

            return null;
        }

        private void ApplyEnemyTargetResult(int spellId, string songName, ActionTargetResult target, string currentMobName)
        {
            if (target.TargetId == 0)
            {
                return;
            }

            StatusEffect family = FamilyOf(songName);
            if (family == 0)
            {
                return;
            }

            (uint MobId, int SongId) key = (target.TargetId, spellId);
            if (!_enemyCastHistory.TryGetValue(key, out EnemyCastHistory history))
            {
                history = new EnemyCastHistory
                {
                    SongName = songName,
                    Family = family,
                    MobName = string.Empty,
                };
                _enemyCastHistory[key] = history;
            }

            if (!string.IsNullOrEmpty(currentMobName))
            {
                history.MobName = currentMobName;
            }

            history.LastResultCode = target.ResultCode;
            history.LastOutcome = target.Outcome;
            DateTime now = DateTime.UtcNow;
            switch (target.Outcome)
            {
                case ActionTargetOutcome.Landed:
                    history.ResistCount = 0;
                    history.ImmuneConfirmed = false;
                    history.NextRetryUtc = now.AddSeconds(EnemySongDurationSeconds(songName, family) - 10);
                    _enemySongs[(target.TargetId, family)] = new EnemySongState
                    {
                        ActiveTierSongId = spellId,
                        SongName = songName,
                        MobName = history.MobName,
                        ExpiresUtc = now.AddSeconds(EnemySongDurationSeconds(songName, family)),
                        LastConfirmedUtc = now,
                        PotencyEvidence = target.MessageId,
                    };
                    break;
                case ActionTargetOutcome.Resisted:
                    history.ResistCount = Math.Min(8, history.ResistCount + 1);
                    history.NextRetryUtc = now.AddSeconds(Math.Min(60, 15 * Math.Pow(2, history.ResistCount - 1)));
                    break;
                case ActionTargetOutcome.Immune:
                    history.ImmuneConfirmed = true;
                    history.NextRetryUtc = DateTime.MaxValue;
                    break;
                case ActionTargetOutcome.NoEffect:
                    history.NextRetryUtc = now.Add(EnemyOutcomeWindow);
                    break;
                default:
                    if (history.NextRetryUtc < now)
                    {
                        history.NextRetryUtc = now.Add(EnemyOutcomeWindow);
                    }
                    break;
            }
        }

        private void RecordEnemyCastResult(ActionCandidate candidate, SongContext context, CastResult result)
        {
            int spellId = context.SongId != 0 ? context.SongId : SpellIdFor(candidate.ActionName);
            if (spellId == 0)
            {
                return;
            }

            (uint MobId, int SongId) key = (context.TargetId, spellId);
            if (!_enemyCastHistory.TryGetValue(key, out EnemyCastHistory history))
            {
                history = new EnemyCastHistory();
                _enemyCastHistory[key] = history;
            }

            history.SongName = candidate.ActionName;
            history.MobName = context.TargetName;
            history.Family = context.Family;
            if (result.Succeeded)
            {
                history.LastOutcome = ActionTargetOutcome.Unknown;
                history.NextRetryUtc = DateTime.UtcNow.Add(EnemyOutcomeWindow);
                return;
            }

            history.NextRetryUtc = DateTime.UtcNow.AddSeconds(
                result.Outcome == CastOutcome.NotStarted || result.Outcome == CastOutcome.Interrupted
                || result.Outcome == CastOutcome.Unknown || result.Outcome == CastOutcome.Timeout ? 3 : 15);
        }

        private void PruneEnemySongs(GameSnapshot snapshot)
        {
            DateTime now = DateTime.UtcNow;
            foreach ((uint MobId, StatusEffect Family) key in _enemySongs
                .Where(pair => pair.Value.ExpiresUtc <= now
                    || pair.Key.MobId == snapshot.TargetId && snapshot.TargetHpp == 0
                    || pair.Key.MobId == snapshot.TargetId && !string.IsNullOrEmpty(pair.Value.MobName)
                        && !string.IsNullOrEmpty(snapshot.TargetName)
                        && !pair.Value.MobName.Equals(snapshot.TargetName, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key).ToList())
            {
                _enemySongs.Remove(key);
            }

            foreach ((uint MobId, int SongId) key in _enemyCastHistory
                .Where(pair => pair.Key.MobId == snapshot.TargetId && snapshot.TargetHpp == 0
                    || pair.Key.MobId == snapshot.TargetId && !string.IsNullOrEmpty(pair.Value.MobName)
                        && !string.IsNullOrEmpty(snapshot.TargetName)
                        && !pair.Value.MobName.Equals(snapshot.TargetName, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key).ToList())
            {
                _enemyCastHistory.Remove(key);
            }
        }
    }
}
