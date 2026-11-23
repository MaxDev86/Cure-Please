using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using CurePlease.Core;

namespace CurePlease.Settings.Pages
{
    /// <summary>Ordered, enabled PL buffs and selected job abilities. Drag moves write to the settings clone.</summary>
    public sealed class BuffPriorityEditModel
    {
        private readonly CurePleaseSettings _settings;
        private readonly byte _mainJob;
        private readonly byte _subJob;

        public BuffPriorityEditModel(CurePleaseSettings settings, byte mainJob = 0, byte subJob = 0)
        {
            _settings = settings;
            _mainJob = mainJob;
            _subJob = subJob;
            Rows = new ObservableCollection<BuffPriorityRow>();
            Refresh();
        }

        public ObservableCollection<BuffPriorityRow> Rows { get; }

        /// <summary>Reconciles the list after buff or ability selections change on other settings pages.</summary>
        public void Refresh()
        {
            SynchronizeStoredOrder();
            Rows.Clear();

            var entries = _settings.Buffs.Entries.ToDictionary(e => e.Spell, StringComparer.OrdinalIgnoreCase);
            HashSet<string> abilities = PlActionPriority.SelectedAbilities(_settings, _mainJob, _subJob);
            foreach (string action in _settings.Buffs.PriorityOrder)
            {
                if (entries.TryGetValue(action, out BuffEntry entry) && entry.Enabled)
                {
                    Rows.Add(new BuffPriorityRow(entry, Rows.Count + 1));
                }
                else if (abilities.Contains(action) && PlActionPriority.IncludeInPriority(action))
                {
                    Rows.Add(new BuffPriorityRow(action, Rows.Count + 1));
                }
            }
        }

        public void Move(BuffPriorityRow source, BuffPriorityRow target)
        {
            if (source == null || target == null || source == target)
            {
                return;
            }

            int oldIndex = Rows.IndexOf(source);
            int newIndex = Rows.IndexOf(target);
            if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
            {
                return;
            }

            Rows.Move(oldIndex, newIndex);
            for (int i = 0; i < Rows.Count; i++)
            {
                Rows[i].Priority = i + 1;
            }

            // Reorder visible actions within their existing slots, leaving hidden,
            // disabled or unavailable entries in place for when they apply again.
            string[] visibleOrder = Rows.Select(r => r.ActionName).ToArray();
            var visibleNames = new HashSet<string>(visibleOrder, StringComparer.OrdinalIgnoreCase);
            int next = 0;
            for (int i = 0; i < _settings.Buffs.PriorityOrder.Count; i++)
            {
                if (visibleNames.Contains(_settings.Buffs.PriorityOrder[i]))
                {
                    _settings.Buffs.PriorityOrder[i] = visibleOrder[next++];
                }
            }
        }

        private void SynchronizeStoredOrder()
        {
            _settings.Buffs.EnsureSeeded();
            var knownActions = new HashSet<string>(_settings.Buffs.Entries.Select(e => e.Spell), StringComparer.OrdinalIgnoreCase);
            knownActions.UnionWith(PlActionPriority.ManagedAbilities);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normalized = new List<string>();

            foreach (string action in _settings.Buffs.PriorityOrder ?? Enumerable.Empty<string>())
            {
                if (knownActions.Contains(action) && seen.Add(action))
                {
                    normalized.Add(action);
                }
            }

            foreach (BuffEntry entry in _settings.Buffs.Entries)
            {
                if (entry.Enabled && seen.Add(entry.Spell))
                {
                    normalized.Add(entry.Spell);
                }
            }

            HashSet<string> selectedAbilities = PlActionPriority.SelectedAbilities(_settings, _mainJob, _subJob);
            foreach (string ability in PlActionPriority.ManagedAbilities)
            {
                if (selectedAbilities.Contains(ability) && PlActionPriority.IncludeInPriority(ability)
                    && seen.Add(ability))
                {
                    normalized.Add(ability);
                }
            }

            _settings.Buffs.PriorityOrder = normalized;
        }
    }

    public sealed class BuffPriorityRow : INotifyPropertyChanged
    {
        private int _priority;

        internal BuffPriorityRow(BuffEntry entry, int priority)
        {
            ActionName = entry.Spell;
            ActionType = "Buff";
            Accession = entry.UseAccession ? "Yes" : string.Empty;
            Perpetuance = entry.UsePerpetuance ? "Yes" : string.Empty;
            _priority = priority;
        }

        internal BuffPriorityRow(string ability, int priority)
        {
            ActionName = ability;
            ActionType = "Job Ability";
            Accession = string.Empty;
            Perpetuance = string.Empty;
            _priority = priority;
        }

        public int Priority
        {
            get => _priority;
            internal set
            {
                if (_priority != value)
                {
                    _priority = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Priority)));
                }
            }
        }

        public string ActionName { get; }
        public string ActionType { get; }
        public string Accession { get; }
        public string Perpetuance { get; }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
