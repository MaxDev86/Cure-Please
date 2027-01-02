using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CurePlease.Core;
using CurePlease.Settings;

namespace CurePlease
{
    /// <summary>
    /// One character in the party list. Rows are rebuilt from every snapshot but shown in
    /// place: <see cref="Merge"/> copies the new values into the rows already on screen, so
    /// scrolling, tooltips, and a half-finished click survive the twice-a-second refresh.
    /// </summary>
    public sealed class PartyRow : INotifyPropertyChanged
    {
        private readonly PartyMemberSelections _selections;
        private bool _partyOnlyTargetable;
        private bool _isSelf;
        private bool _isWatched;
        private bool _isFollowTarget;
        private int _hpp;
        private int _mpp;
        private string _hpText;
        private string _mpText;
        private bool _hasMp;
        private string _jobDisplay;
        private string _buffSummary;
        private string _buffButtonTooltip;
        private string _roles = string.Empty;

        public PartyRow(
            PartyMemberState m,
            string plName,
            PlayerBuffAssignments assignments,
            PartyMemberSelections selections,
            string followTargetName,
            string watchedName,
            bool partyFromMonitored,
            bool outsideParty = false)
        {
            _selections = selections;
            ServerId = m.ServerId;
            Name = m.Name;
            GroupName = outsideParty ? "YOUR HEALER"
                : m.PartyIndex > 0 ? "ALLIANCE PARTY " + (m.PartyIndex + 1)
                : partyFromMonitored ? "WATCHED PARTY" : "YOUR PARTY";
            PartyOnlyTargetable = !outsideParty && !partyFromMonitored && m.PartyIndex == 0;
            IsSelf = m.Name.Equals(plName, StringComparison.OrdinalIgnoreCase);
            IsWatched = m.Name.Equals(watchedName, StringComparison.OrdinalIgnoreCase);
            IsFollowTarget = !IsSelf && followTargetName.Length > 0
                && m.Name.Equals(followTargetName, StringComparison.OrdinalIgnoreCase);
            HPP = m.CurrentHPP;
            MPP = m.CurrentMPP;
            HpText = m.CurrentHP.ToString("N0");
            MpText = m.CurrentMP.ToString("N0");
            HasMp = m.CurrentMP > 0 || UsesMp(m.MainJob) || UsesMp(m.SubJob) || m.MainJob == 0;
            string mainJob = ProfileService.JobAbbreviation(m.MainJob) ?? m.MainJob.ToString();
            string subJob = ProfileService.JobAbbreviation(m.SubJob);
            JobDisplay = mainJob + m.MainJobLevel
                + (subJob != null ? "/" + subJob + m.SubJobLevel : string.Empty);
            BuffSummary = IsSelf ? "Set in Settings" : string.Join(", ", assignments.GetSpells(m.Name));
            BuffButtonTooltip = IsSelf
                ? "Your healer's own buffs are saved in the profile. Opens Settings → PL Buff Upkeep."
                : "Choose the buffs to keep on " + m.Name + " for this session (not saved)"
                    + (PartyOnlyTargetable ? string.Empty : "; party-only spells are hidden");
        }

        /// <summary>A row for a healer who is not in the party being watched.</summary>
        public PartyRow(PlayerState pl, PlayerBuffAssignments assignments,
            PartyMemberSelections selections, string followTargetName, string watchedName)
            : this(new PartyMemberState
            {
                Active = true,
                Name = pl.Name,
                ServerId = pl.ServerId,
                CurrentHP = pl.HP,
                CurrentMP = pl.MP,
                CurrentTP = pl.TP,
                CurrentHPP = (byte)Math.Min(pl.HPP, 100u),
                CurrentMPP = (byte)Math.Min(pl.MPP, 100u),
                MainJob = pl.MainJob,
                MainJobLevel = pl.MainJobLevel,
                SubJob = pl.SubJob,
                SubJobLevel = pl.SubJobLevel,
            }, pl.Name, assignments, selections, followTargetName, watchedName,
                partyFromMonitored: false, outsideParty: true)
        {
        }

        public event PropertyChangedEventHandler PropertyChanged;

        // These three identify a row; when one changes, Merge replaces the row.
        public uint ServerId { get; }
        public string Name { get; }
        public string GroupName { get; }

        public bool IsSelected
        {
            get => _selections.IsEnabled(Name);
            set
            {
                _selections.SetEnabled(Name, value);
                Raise(nameof(IsSelected)); // dims the row now, not at the next snapshot
            }
        }

        public bool PartyOnlyTargetable { get => _partyOnlyTargetable; private set => Set(ref _partyOnlyTargetable, value); }
        public bool IsWatched { get => _isWatched; private set => Set(ref _isWatched, value); }
        public int HPP { get => _hpp; private set => Set(ref _hpp, value); }
        public int MPP { get => _mpp; private set => Set(ref _mpp, value); }
        public string HpText { get => _hpText; private set => Set(ref _hpText, value); }
        public string MpText { get => _mpText; private set => Set(ref _mpText, value); }

        /// <summary>False for a job without MP, so its empty bar is not mistaken for a drained one.</summary>
        public bool HasMp { get => _hasMp; private set => Set(ref _hasMp, value); }

        public string JobDisplay { get => _jobDisplay; private set => Set(ref _jobDisplay, value); }
        public string BuffSummary { get => _buffSummary; private set => Set(ref _buffSummary, value); }
        public string BuffButtonTooltip { get => _buffButtonTooltip; private set => Set(ref _buffButtonTooltip, value); }

        /// <summary>What this character is chosen for (see <see cref="MemberMenu"/>); empty when nothing.</summary>
        public string Roles
        {
            get => _roles;
            set
            {
                if (Set(ref _roles, value))
                {
                    Raise(nameof(RolesSuffix));
                }
            }
        }

        /// <summary>The roles as shown after the job.</summary>
        public string RolesSuffix => Roles.Length > 0 ? "  ·  " + Roles : string.Empty;

        public bool IsSelf
        {
            get => _isSelf;
            private set
            {
                if (Set(ref _isSelf, value))
                {
                    Raise(nameof(CanFollow));
                    Raise(nameof(FollowTooltip));
                }
            }
        }

        public bool IsFollowTarget
        {
            get => _isFollowTarget;
            private set
            {
                if (Set(ref _isFollowTarget, value))
                {
                    Raise(nameof(FollowLabel));
                    Raise(nameof(FollowTooltip));
                }
            }
        }

        public bool CanFollow => !IsSelf;
        public string FollowLabel => IsFollowTarget ? "Stop" : "Follow";
        public string FollowTooltip => IsSelf
            ? "Your healer cannot follow itself"
            : IsFollowTarget ? "Stop following " + Name : "Follow " + Name;

        /// <summary>Makes <paramref name="shown"/> match <paramref name="latest"/>, keeping rows for characters still listed.</summary>
        public static void Merge(ObservableCollection<PartyRow> shown, IReadOnlyList<PartyRow> latest)
        {
            for (int i = 0; i < latest.Count; i++)
            {
                int current = i;
                while (current < shown.Count && !shown[current].IsSameRow(latest[i]))
                {
                    current++;
                }

                if (current == shown.Count)
                {
                    shown.Insert(i, latest[i]);
                    continue;
                }

                PartyRow row = shown[current];
                if (current != i)
                {
                    shown.RemoveAt(current);
                    shown.Insert(i, row);
                }

                row.CopyFrom(latest[i]);
            }

            while (shown.Count > latest.Count)
            {
                shown.RemoveAt(shown.Count - 1);
            }
        }

        private bool IsSameRow(PartyRow other)
        {
            return ServerId == other.ServerId && Name == other.Name && GroupName == other.GroupName;
        }

        private void CopyFrom(PartyRow other)
        {
            PartyOnlyTargetable = other.PartyOnlyTargetable;
            IsSelf = other.IsSelf;
            IsWatched = other.IsWatched;
            IsFollowTarget = other.IsFollowTarget;
            HPP = other.HPP;
            MPP = other.MPP;
            HpText = other.HpText;
            MpText = other.MpText;
            HasMp = other.HasMp;
            JobDisplay = other.JobDisplay;
            BuffSummary = other.BuffSummary;
            BuffButtonTooltip = other.BuffButtonTooltip;
            Roles = other.Roles;

            // Selections live outside the row and can be reset by a new attachment.
            Raise(nameof(IsSelected));
        }

        private static bool UsesMp(byte job)
        {
            switch (ProfileService.JobAbbreviation(job))
            {
                case "WHM":
                case "BLM":
                case "RDM":
                case "PLD":
                case "DRK":
                case "SMN":
                case "BLU":
                case "SCH":
                case "GEO":
                case "RUN":
                    return true;
                default:
                    return false;
            }
        }

        private bool Set<T>(ref T field, T value, [CallerMemberName] string property = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            Raise(property);
            return true;
        }

        private void Raise(string property)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
