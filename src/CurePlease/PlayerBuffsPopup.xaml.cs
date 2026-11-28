using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CurePlease.Core;

namespace CurePlease
{
    /// <summary>
    /// Session buff checklist for one party/alliance member, opened from the main
    /// window's per-row Buffs button. Edits the live <see cref="PlayerBuffAssignments"/>
    /// store directly — there is no Save; assignments are runtime state.
    /// Only party-targetable catalog buffs are listed (BuffCatalog.PartyTargetable),
    /// grouped by display group. For another party, party-only entries are hidden and
    /// only BuffCatalog.AllianceTargetable entries remain.
    /// </summary>
    public partial class PlayerBuffsPopup : Window
    {
        private readonly string _memberName;
        private readonly PlayerBuffAssignments _assignments;
        private readonly bool _partyOnlyTargetable;
        private readonly byte _mainJob;
        private readonly byte _mainLevel;
        private readonly byte _subJob;
        private readonly byte _subLevel;

        public string MemberName => _memberName;

        public PlayerBuffsPopup(string memberName, PlayerBuffAssignments assignments, bool partyOnlyTargetable = true,
            byte mainJob = 0, byte mainLevel = 0, byte subJob = 0, byte subLevel = 0)
        {
            _memberName = memberName;
            _assignments = assignments;
            _partyOnlyTargetable = partyOnlyTargetable;
            _mainJob = mainJob;
            _mainLevel = mainLevel;
            _subJob = subJob;
            _subLevel = subLevel;

            InitializeComponent();
            CurrentJobFilter.IsEnabled = mainJob != 0;
            Title = "Buffs — " + memberName;
            HeaderText.Text = memberName;

            _assignments.Changed += OnAssignmentsChanged;
            Closed += (s, e) => _assignments.Changed -= OnAssignmentsChanged;
            BuildList();
        }

        private void OnAssignmentsChanged()
        {
            if (!IsLoaded)
            {
                return;
            }

            RebuildList();
        }

        private void CurrentJobFilter_Changed(object sender, RoutedEventArgs e)
        {
            RebuildList();
        }

        private void RebuildList()
        {
            BuffList.Items.Clear();
            BuildList();
        }

        private void BuildList()
        {
            foreach (System.Collections.Generic.KeyValuePair<string, System.Collections.Generic.List<BuffCatalogEntry>> group in BuffCatalog.Groups())
            {
                StackPanel groupPanel = null;
                foreach (BuffCatalogEntry entry in group.Value)
                {
                    if (!entry.PartyTargetable || !_partyOnlyTargetable && !entry.AllianceTargetable)
                    {
                        continue;
                    }

                    bool currentJobOnly = CurrentJobFilter.IsChecked == true && _mainJob != 0;
                    bool castable = BuffCatalog.CastableBy(entry.Spell, _mainJob, _mainLevel, isMainJob: true)
                        || _subJob != 0 && BuffCatalog.CastableBy(entry.Spell, _subJob, _subLevel, isMainJob: false);
                    if (currentJobOnly && !castable)
                    {
                        continue;
                    }

                    if (groupPanel == null)
                    {
                        groupPanel = new StackPanel();
                        groupPanel.Children.Add(new TextBlock
                        {
                            Text = group.Key,
                            FontWeight = FontWeights.Bold,
                            Margin = new Thickness(0, 6, 0, 2),
                        });
                        BuffList.Items.Add(groupPanel);
                    }

                    var box = new CheckBox
                    {
                        Content = entry.Spell + (entry.Notes != null ? "  (" + entry.Notes + ")" : string.Empty),
                        IsChecked = _assignments.GetSpells(_memberName).Contains(entry.Spell),
                        Margin = new Thickness(12, 1, 0, 1),
                        ToolTip = "Stock duration: " + entry.DefaultMinutes.ToString("0.##") + " minutes. "
                            + "Selecting this spell replaces other selections in the " + entry.Group + " group.",
                    };
                    string spell = entry.Spell;
                    box.Checked += (s, e) => _assignments.SetSpell(_memberName, spell, true);
                    box.Unchecked += (s, e) => _assignments.SetSpell(_memberName, spell, false);
                    groupPanel.Children.Add(box);
                }
            }
        }
    }
}
