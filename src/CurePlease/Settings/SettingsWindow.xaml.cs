using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CurePlease.Settings.Pages;

namespace CurePlease.Settings
{
    /// <summary>
    /// Nav-list + page settings dialog. Edits a deep copy of the live settings;
    /// Save commits the page models into the copy, publishes it through
    /// SettingsService (the engine picks it up on the next tick) and writes the
    /// active profile file. Cancel discards everything.
    ///
    /// The nav is code-built from <see cref="SettingsNavigation"/>: feature pages
    /// always show, job pages can be trimmed to the profile's main/sub combo via
    /// the ComboFilterBox (GlobalSettings.FilterJobPagesByCombo — off by default,
    /// nothing is ever hidden unless the user asks). A deep-linked page beats the
    /// filter.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly SettingsService _settings;
        private readonly ProfileService _profiles;
        private readonly GlobalSettingsService _globals;
        private readonly Func<BuffFilterPreset> _buffFilterProvider;
        private readonly Func<bool> _buffAttachmentProvider;
        private readonly Func<int> _activeAddonPort;
        private CurePleaseSettings _clone;
        private GeneralEditModel _generalModel;
        private BardEditModel _bardModel;
        private HealingEditModel _healingModel;
        private DebuffsEditModel _debuffsModel;
        private BuffsEditModel _buffsModel;
        private BuffPriorityEditModel _buffPriorityModel;
        private SchEditModel _schModel;
        private WhmEditModel _whmModel;
        private PrioritiesEditModel _prioritiesModel;

        private byte _comboMain;
        private byte _comboSub;
        private string _forcedPageKey;
        private readonly string _suggestedProfileName;

        /// <summary>Baseline JSON captured at open (and refreshed by Save As); Cancel/X prompts when the edited clone differs.</summary>
        private string _originalJson;
        private bool _closeConfirmed;
        private bool _profileComboGuard;

        /// <summary>A section is being opened to show a problem, which is not the user's choice to remember.</summary>
        private bool _revealing;

        /// <summary>Key of the page in PageHost.</summary>
        private string _pageKey;

        /// <summary>Pages the user left with a mistake on them, so it is still there on return and stops Save.</summary>
        private readonly Dictionary<string, DependencyObject> _pagesWithErrors = new Dictionary<string, DependencyObject>();

        public SettingsWindow(SettingsService settings, ProfileService profiles, GlobalSettingsService globals,
            string initialPage = null, string suggestedProfileName = null, Func<BuffFilterPreset> buffFilterProvider = null,
            Func<bool> buffAttachmentProvider = null, Func<int> activeAddonPort = null)
        {
            InitializeComponent();

            _settings = settings;
            _profiles = profiles;
            _globals = globals;
            _buffFilterProvider = buffFilterProvider;
            _buffAttachmentProvider = buffAttachmentProvider;
            _activeAddonPort = activeAddonPort;
            BuffFilterPreset buffFilter = _buffFilterProvider?.Invoke();
            _suggestedProfileName = suggestedProfileName;
            _clone = settings.Current.DeepClone();
            _generalModel = CreateGeneralModel();
            _bardModel = new BardEditModel(_clone.Bard);
            _healingModel = new HealingEditModel(_clone);
            _debuffsModel = new DebuffsEditModel(_clone);
            _buffsModel = new BuffsEditModel(_clone);
            _buffsModel.ApplyJobFilter(buffFilter);
            _schModel = new SchEditModel(_clone.Sch);
            _whmModel = new WhmEditModel(_clone.Whm);
            _prioritiesModel = new PrioritiesEditModel(_clone.Priorities);

            bool comboKnown = ProfileService.TryComboFromProfileName(_profiles.ActiveName, out _comboMain, out _comboSub);
            _buffPriorityModel = new BuffPriorityEditModel(_clone,
                buffFilter?.MainJob ?? _comboMain, buffFilter?.SubJob ?? _comboSub);

            // Bake model normalization into the baseline so an untouched window is never "dirty".
            CommitEdits();
            _originalJson = SettingsService.SerializeForComparison(_clone);

            UpdateProfileLabel();

            // The combo filter only exists when a combo can be read from the profile name.
            ComboFilterBox.Visibility = comboKnown ? Visibility.Visible : Visibility.Collapsed;
            if (comboKnown)
            {
                ComboFilterBox.Content = "Only job pages for " + ComboLabel();
                ComboFilterBox.IsChecked = _globals.Current.FilterJobPagesByCombo;
            }

            // Deep-links beat the filter: force-include the target page this session.
            if (initialPage != null && comboKnown && _globals.Current.FilterJobPagesByCombo
                && !SettingsNavigation.FeaturePages.Contains(initialPage))
            {
                _forcedPageKey = initialPage;
            }

            BuildNav();

            if (initialPage != null)
            {
                SelectPage(initialPage);
            }

            if (NavList.SelectedItem == null)
            {
                SelectPage("General");
            }
        }

        private void BuildNav()
        {
            string selectedKey = (NavList.SelectedItem as ListBoxItem)?.Tag as string;

            NavList.Items.Clear();
            foreach (SettingsNavItem entry in SettingsNavigation.Build(
                         ComboFilterBox.IsChecked == true, _comboMain, _comboSub, _forcedPageKey))
            {
                NavList.Items.Add(new ListBoxItem
                {
                    Content = entry.Label,
                    Tag = entry.PageKey,
                    IsEnabled = !entry.IsHeader,
                    FontWeight = entry.IsHeader ? FontWeights.Bold : FontWeights.Normal,
                });
            }

            if (selectedKey != null)
            {
                SelectPage(selectedKey);
            }
        }

        private void SelectPage(string pageKey)
        {
            foreach (object entry in NavList.Items)
            {
                if (entry is ListBoxItem navItem && navItem.Tag as string == pageKey)
                {
                    NavList.SelectedItem = navItem;
                    return;
                }
            }
        }

        /// <summary>Selects a page to show a problem on it, even when the job filter hides it.</summary>
        private void ShowPage(string pageKey)
        {
            SelectPage(pageKey);
            if ((NavList.SelectedItem as ListBoxItem)?.Tag as string != pageKey)
            {
                _forcedPageKey = pageKey;
                BuildNav();
                SelectPage(pageKey);
            }
        }

        private void ComboFilterBox_Toggled(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized)
            {
                return;
            }

            _globals.Current.FilterJobPagesByCombo = ComboFilterBox.IsChecked == true;
            _globals.Save();
            BuildNav();
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Fires during InitializeComponent (initial selection) before the fields
            // and PageHost exist — the constructor selects the first page when ready.
            if (!IsInitialized || PageHost == null || _clone == null)
            {
                return;
            }

            if (!(NavList.SelectedItem is ListBoxItem item) || !(item.Tag is string pageKey))
            {
                return;
            }

            // Only a page with a mistake is kept: its text never reached the settings.
            if (_pageKey != null && HasValidationErrors(CurrentPage))
            {
                _pagesWithErrors[_pageKey] = CurrentPage;
            }

            PageHost.Content = _pagesWithErrors.Remove(pageKey, out DependencyObject kept) ? kept : CreatePage(pageKey);
            _pageKey = pageKey;

            PrepareAdvancedSections();
            if (pageKey == "General" && _generalModel.PortError != null)
            {
                OpenSectionsAround(FindSetting(nameof(GeneralEditModel.AddonPort)));
            }

            bool needsPageScroll = pageKey == "General" || pageKey == "Debuff Removal"
                || pageKey == "Red Mage" || pageKey == "Scholar" || pageKey == "White Mage";
            PageScroll.VerticalScrollBarVisibility = needsPageScroll
                ? ScrollBarVisibility.Auto
                : ScrollBarVisibility.Disabled;
            PageHost.Dispatcher.BeginInvoke(new Action(() => NumericInput.Apply(PageHost)),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private UserControl CreatePage(string pageKey)
        {
            switch (pageKey)
            {
                case "Bard":
                    return new BardPage { DataContext = _bardModel };
                case "Healing":
                    return new HealingPage { DataContext = _healingModel };
                case "Priorities":
                    return new PrioritiesPage { DataContext = _prioritiesModel };
                case "Debuff Removal":
                    return new DebuffsPage { DataContext = _debuffsModel };
                case "PL Buff Upkeep":
                    return new BuffsPage
                    {
                        CurrentJobProvider = _buffFilterProvider,
                        AttachmentProvider = _buffAttachmentProvider,
                        DataContext = _buffsModel,
                    };
                case "PL Buff Priority":
                    return new BuffPriorityPage { DataContext = _buffPriorityModel };
                case "Scholar":
                    return new ScholarPage { DataContext = _schModel };
                case "White Mage":
                    return new WhiteMagePage { DataContext = _whmModel };
                case "Red Mage":
                    return new RedMagePage { DataContext = _clone.Rdm };
                case "Geomancy":
                    return new GeomancyPage { DataContext = _clone.Geo };
                default:
                    return new GeneralPage { DataContext = _generalModel };
            }
        }

        /// <summary>The selected page. PageHost itself still shows the previous one until the next layout.</summary>
        private DependencyObject CurrentPage => PageHost.Content as DependencyObject;

        /// <summary>Opens or closes the page's Advanced section as the user last left one, and remembers a change.</summary>
        private void PrepareAdvancedSections()
        {
            NumericInput.Find(CurrentPage, element =>
            {
                if (element is Expander section)
                {
                    // A kept page comes through here again.
                    section.Expanded -= AdvancedSection_Toggled;
                    section.Collapsed -= AdvancedSection_Toggled;
                    section.IsExpanded = _globals.Current.ShowAdvancedSettings;
                    section.Expanded += AdvancedSection_Toggled;
                    section.Collapsed += AdvancedSection_Toggled;
                }

                return false;
            });
        }

        private void AdvancedSection_Toggled(object sender, RoutedEventArgs e)
        {
            if (_revealing)
            {
                return;
            }

            _globals.Current.ShowAdvancedSettings = ((Expander)sender).IsExpanded;
            _globals.Save();
        }

        /// <summary>The text box on the current page that edits this setting.</summary>
        private DependencyObject FindSetting(string bindingPath)
        {
            return NumericInput.Find(CurrentPage, element => element is TextBox
                && BindingOperations.GetBinding(element, TextBox.TextProperty)?.Path?.Path == bindingPath);
        }

        private void OpenSectionsAround(DependencyObject element)
        {
            _revealing = true;
            try
            {
                while (element != null)
                {
                    if (element is Expander section)
                    {
                        section.IsExpanded = true;
                    }

                    element = VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element);
                }
            }
            finally
            {
                _revealing = false;
            }
        }

        /// <summary>Brings a control with a problem into view, opening the Advanced section it is in.</summary>
        private void Reveal(DependencyObject element)
        {
            OpenSectionsAround(element);
            if (element is FrameworkElement target)
            {
                // After layout: a section that was closed has no size yet.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    target.BringIntoView();
                    target.Focus();
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        /// <summary>The addon port belongs to the app, so every profile shows and edits the same one.</summary>
        private GeneralEditModel CreateGeneralModel()
        {
            _clone.Addon.Port = _globals.Current.AddonPort ?? _clone.Addon.Port;
            return new GeneralEditModel(_clone, _activeAddonPort);
        }

        private bool ValidateEditor()
        {
            if (!_generalModel.ValidateGracePeriod())
            {
                SelectPage("General");
                Reveal(FindSetting(nameof(GeneralEditModel.GracePeriodText)));
                StatusText.Text = _generalModel.GracePeriodError;
                return false;
            }

            if (!_generalModel.ValidatePort())
            {
                SelectPage("General");
                Reveal(FindSetting(nameof(GeneralEditModel.AddonPort)));
                StatusText.Text = "Choose a different addon port before saving.";
                return false;
            }

            if (HasPageErrors())
            {
                if (!HasValidationErrors(CurrentPage))
                {
                    ShowPage(_pagesWithErrors.Keys.First());
                }

                Reveal(NumericInput.Find(CurrentPage, Validation.GetHasError));
                StatusText.Text = "Correct the highlighted numeric values before saving.";
                return false;
            }

            if (_clone.Bard.RefreshMarginSeconds > _clone.Bard.BaseDurationSeconds)
            {
                ShowPage("Bard");
                Reveal(FindSetting("Settings.RefreshMarginSeconds"));
                StatusText.Text = "Bard refresh margin cannot exceed the song duration.";
                return false;
            }

            return true;
        }

        /// <summary>True when this page, or one the user left, has a mistake on it.</summary>
        private bool HasPageErrors()
        {
            return _pagesWithErrors.Count > 0 || HasValidationErrors(CurrentPage);
        }

        /// <summary>True when a field shows an error, including one inside a closed Advanced section.</summary>
        public static bool HasValidationErrors(DependencyObject root)
        {
            return NumericInput.Find(root, Validation.GetHasError) != null;
        }

        private const string PortSaveFailed =
            "The profile was saved, but the addon port was not (global_settings.json is locked or not writable).";

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateEditor())
            {
                return;
            }

            CommitEdits();

            // Publish a copy for the profile write; restore the prior state if it fails.
            CurePleaseSettings previous = _settings.Current;
            _settings.Adopt(_clone.DeepClone());

            // No profile file yet (e.g. fresh install before attach): save as default.
            if (!_profiles.SaveActive() && !_profiles.SaveAs(ProfileService.DefaultProfileName))
            {
                _settings.Adopt(previous);
                StatusText.Text = "Save failed — see logs (file locked or not writable?)";
                return;
            }

            if (!_globals.SaveAddonPort(_clone.Addon.Port))
            {
                StatusText.Text = PortSaveFailed;
                return;
            }

            DialogResult = true;
            Close();
        }

        /// <summary>Commits page models that buffer their edits (Bard list, Buff grid) into the clone.</summary>
        private void CommitEdits()
        {
            _bardModel.Commit();
            _buffsModel.Commit();
        }

        private string ComboLabel()
        {
            string main = ProfileService.JobAbbreviation(_comboMain);
            if (main == null)
            {
                return null;
            }

            string sub = ProfileService.JobAbbreviation(_comboSub);
            return sub == null ? main : main + "/" + sub;
        }

        private void UpdateProfileLabel()
        {
            _profileComboGuard = true;
            try
            {
                string active = _profiles.ActiveName;
                var names = _profiles.ListProfiles();
                ProfileComboBox.ItemsSource = names;
                ProfileComboBox.SelectedItem = active == null
                    ? null
                    : names.FirstOrDefault(n => n.Equals(active, StringComparison.OrdinalIgnoreCase));
                ProfileComboBox.Text = active ?? "(unsaved settings)";
                string combo = ComboLabel();
                ProfileHintText.Text = combo == null ? string.Empty : "— " + combo;
            }
            finally
            {
                _profileComboGuard = false;
            }
        }

        private void ProfileComboBox_DropDownOpened(object sender, EventArgs e)
        {
            UpdateProfileLabel();
        }

        private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_profileComboGuard || !IsInitialized || !(ProfileComboBox.SelectedItem is string name)
                || name.Equals(_profiles.ActiveName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (HasUnsavedProfileEdits()
                && MessageBox.Show(this, "Load '" + name + "' and discard unsaved changes?",
                    "Cure Please — Settings", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                UpdateProfileLabel();
                return;
            }

            if (!_profiles.SwitchTo(name))
            {
                StatusText.Text = "Profile load failed: " + name;
                UpdateProfileLabel();
                return;
            }

            ReloadEditorFromProfile(name);
        }

        private bool HasUnsavedProfileEdits()
        {
            CommitEdits();
            return _generalModel.GracePeriodError != null
                || HasPageErrors()
                || SettingsService.SerializeForComparison(_clone) != _originalJson;
        }

        private void ReloadEditorFromProfile(string profileName)
        {
            // Mistakes belong to the edits being replaced.
            _pagesWithErrors.Clear();
            _pageKey = null;
            _clone = _settings.Current.DeepClone();
            _generalModel = CreateGeneralModel();
            _bardModel = new BardEditModel(_clone.Bard);
            _healingModel = new HealingEditModel(_clone);
            _debuffsModel = new DebuffsEditModel(_clone);
            _buffsModel = new BuffsEditModel(_clone);
            BuffFilterPreset buffFilter = _buffFilterProvider?.Invoke();
            _buffsModel.ApplyJobFilter(buffFilter);
            _schModel = new SchEditModel(_clone.Sch);
            _whmModel = new WhmEditModel(_clone.Whm);
            _prioritiesModel = new PrioritiesEditModel(_clone.Priorities);

            bool comboKnown = ProfileService.TryComboFromProfileName(profileName, out _comboMain, out _comboSub);
            _buffPriorityModel = new BuffPriorityEditModel(_clone,
                buffFilter?.MainJob ?? _comboMain, buffFilter?.SubJob ?? _comboSub);
            ComboFilterBox.Visibility = comboKnown ? Visibility.Visible : Visibility.Collapsed;
            if (comboKnown)
            {
                ComboFilterBox.Content = "Only job pages for " + ComboLabel();
                ComboFilterBox.IsChecked = _globals.Current.FilterJobPagesByCombo;
            }

            CommitEdits();
            _originalJson = SettingsService.SerializeForComparison(_clone);
            UpdateProfileLabel();
            BuildNav();
            NavList_SelectionChanged(NavList, null);
            StatusText.Text = "Loaded " + profileName;
        }

        private void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ProfileNameDialog("Save profile as",
                "Save the current settings (including unsaved edits) as a new profile and switch to it:",
                SuggestName()) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            string name = dialog.ProfileName;
            if (ProfileExists(name) && MessageBox.Show(this,
                    "A profile named '" + name + "' already exists. Overwrite it?",
                    "Save As", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!ValidateEditor())
            {
                return;
            }

            CommitEdits();

            // Publish a COPY: the window keeps editing _clone, so the live settings
            // must not be the same object (bindings would mutate it mid-edit).
            CurePleaseSettings previous = _settings.Current;
            _settings.Adopt(_clone.DeepClone());
            if (!_profiles.SaveAs(name))
            {
                _settings.Adopt(previous);
                StatusText.Text = "Save As failed — see logs (file locked or not writable?)";
                return;
            }

            UpdateProfileLabel();
            if (!_globals.SaveAddonPort(_clone.Addon.Port))
            {
                StatusText.Text = PortSaveFailed;
                return;
            }

            _originalJson = SettingsService.SerializeForComparison(_clone);
            StatusText.Text = "Saved as " + name + " (now active)";
        }

        private void Duplicate_Click(object sender, RoutedEventArgs e)
        {
            string source = _profiles.ActiveName;
            if (source == null)
            {
                StatusText.Text = "Nothing to duplicate — save first.";
                return;
            }

            var dialog = new ProfileNameDialog("Duplicate profile",
                "Copy the saved profile '" + source + "' (last saved state, not unsaved edits) as:",
                SuggestName()) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            string name = dialog.ProfileName;
            if (ProfileExists(name))
            {
                StatusText.Text = "'" + name + "' already exists — pick another name.";
                return;
            }

            try
            {
                _profiles.Duplicate(source, name);
                StatusText.Text = "Duplicated to " + name + " (switch on the main window)";
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Profile duplicate failed: {Source} -> {Name}", source, name);
                StatusText.Text = "Duplicate failed: " + ex.Message;
            }
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            string active = _profiles.ActiveName;
            if (active == null)
            {
                StatusText.Text = "No profile file to delete.";
                return;
            }

            if (MessageBox.Show(this,
                    "Delete profile '" + active + "' from disk? The loaded settings stay in memory; "
                    + "saving afterwards writes a new file.",
                    "Delete profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!_profiles.Delete(active))
            {
                StatusText.Text = "Delete failed — see logs (file locked or not writable?)";
                return;
            }

            UpdateProfileLabel();
            StatusText.Text = "Deleted " + active;
        }

        /// <summary>Charname_MAIN_SUB from the attached character when available; else the combo from the profile name.</summary>
        private string SuggestName()
        {
            if (!string.IsNullOrEmpty(_suggestedProfileName))
            {
                return _suggestedProfileName;
            }

            string combo = ProfileService.ComboNameFor(_comboMain, _comboSub);
            return combo ?? string.Empty;
        }

        private bool ProfileExists(string name)
        {
            foreach (string existing in _profiles.ListProfiles())
            {
                if (existing.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmDiscard())
            {
                return;
            }

            _closeConfirmed = true;
            DialogResult = false;
            Close();
        }

        /// <summary>True when it is safe to close: no edits, or the user confirmed discarding them.</summary>
        private bool ConfirmDiscard()
        {
            CommitEdits();
            if (!HasPageErrors()
                && SettingsService.SerializeForComparison(_clone) == _originalJson)
            {
                return true;
            }

            return MessageBox.Show(this, "Discard unsaved changes?", "Cure Please — Settings",
                       MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Save sets DialogResult=true; Cancel sets _closeConfirmed after its own prompt.
            if (DialogResult != true && !_closeConfirmed && !ConfirmDiscard())
            {
                e.Cancel = true;
                return;
            }

            base.OnClosing(e);
        }
    }
}
