using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CurePlease.Core;
using CurePlease.Settings;

namespace CurePlease
{
    /// <summary>
    /// Tab shell: one <see cref="InstanceView"/> per attached game process.
    /// Owns the resources shared across instances — the single UDP addon listener
    /// (messages are character-name-keyed), the global UI preferences, and the
    /// PID registry that stops two tabs from driving the same character.
    ///
    /// Tab strip behaves like a browser's: a trailing "+" pseudo-tab opens a new
    /// instance; the first instance can never be closed (no ✕ on its header);
    /// every later tab closes from its own header button.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly AddonListener _addon = new AddonListener();
        private readonly GlobalSettingsService _globals = new GlobalSettingsService();
        private readonly PidRegistry _pids = new PidRegistry();
        private readonly List<InstanceView> _views = new List<InstanceView>();

        /// <summary>Profile names currently flagged as open in more than one tab (warn once per episode).</summary>
        private readonly HashSet<string> _collisionWarned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private TabItem _addTab;
        private bool _switching;
        private bool _shutdownStarted;
        private bool _shutdownComplete;
        private int _nextTabNumber = 1;
        private int _addonPort;

        public MainWindow()
        {
            InitializeComponent();

            _globals.Load();

            // One listener feeds every tab; routing by character name happens here.
            _addon.CastEvent += OnAddonCastEvent;
            _addon.SpellLanded += OnAddonSpellLanded;
            _addon.ActionObserved += OnAddonActionObserved;
            _addon.ActionCompleted += OnAddonActionCompleted;
            _addon.CommandAcknowledged += OnAddonCommandAcknowledged;
            _addon.CommandRejected += OnAddonCommandRejected;
            _addon.VersionReceived += OnAddonVersion;
            _addon.Command += OnAddonCommand;
            _addon.Handshake += OnAddonHandshake;
            _addon.Error += OnAddonError;
            _globals.AddonPortSaved += OnAddonPortSaved;

            AddTab();
            _addTab = new TabItem { Header = "＋", FontSize = 15, ToolTip = "Add another healer" };
            InstanceTabs.Items.Add(_addTab);

            Closing += OnClosing;
        }

        // ----- tabs -----

        private void AddTab()
        {
            string label = "Healer " + _nextTabNumber++;
            var view = new InstanceView(_addon, _globals, _pids, label);

            // Only the first instance is permanent; later tabs close themselves.
            var header = new InstanceTabHeader(canClose: _views.Count > 0);
            var tab = new TabItem { Header = header, Content = view };
            header.CloseRequested += async () =>
            {
                try
                {
                    await CloseTabAsync(tab);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Close tab request failed");
                }
            };

            view.TitleChanged += title =>
            {
                if (ReferenceEquals(InstanceTabs.SelectedContent, view))
                {
                    Title = title;
                }
            };
            void UpdateHeader()
            {
                header.Update(view.CharacterName ?? label, view.JobText, view.Status);
                UpdatePauseAllButton();
            }

            view.CharacterChanged += name => UpdateHeader();
            view.StatusChanged += UpdateHeader;
            view.ProfileChanged += CheckProfileCollisions;

            lock (_views)
            {
                _views.Add(view);
            }

            UpdateHeader();

            int insertAt = _addTab != null ? InstanceTabs.Items.IndexOf(_addTab) : InstanceTabs.Items.Count;
            InstanceTabs.Items.Insert(insertAt, tab);
            InstanceTabs.SelectedItem = tab;

            if (_addonPort == 0)
            {
                // One port for the whole app. Older versions kept it in the default profile.
                _addonPort = _globals.Current.AddonPort ?? view.DesiredAddonPort;
                if (_globals.Current.AddonPort == null)
                {
                    _globals.Current.AddonPort = _addonPort;
                    _globals.Save();
                }

                _addon.Start(_addonPort);
            }

            view.UseAddonPort(_addonPort);
            CheckProfileCollisions();
        }

        /// <summary>Moves the shared listener to the saved port, or retries it when it was taken, and tells every tab.</summary>
        private void OnAddonPortSaved()
        {
            int port = _globals.Current.AddonPort ?? _addonPort;
            if (port == _addon.BoundPort)
            {
                return;
            }

            _addonPort = port;
            _addon.Start(port);
            foreach (InstanceView view in SnapshotViews())
            {
                view.UseAddonPort(port);
                if (_addon.BoundPort != 0)
                {
                    view.PostLog("Addon port is now " + port);
                }
            }
        }

        /// <summary>"Pause all" appears once there are two healers and is enabled while any is acting.</summary>
        private void UpdatePauseAllButton()
        {
            InstanceView[] views = SnapshotViews();
            PauseAllButton.Visibility = views.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            PauseAllButton.IsEnabled = views.Any(v => v.IsActing);
        }

        private void PauseAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                view.PauseActions();
            }

            UpdatePauseAllButton();
        }

        private async Task CloseTabAsync(TabItem tab)
        {
            if (!(tab.Content is InstanceView view))
            {
                return;
            }

            bool wasSelected = ReferenceEquals(InstanceTabs.SelectedItem, tab);
            _switching = true;
            try
            {
                lock (_views)
                {
                    _views.Remove(view);
                }

                // The first tab has no close button, so a closed tab is always at
                // index >= 1 and the previous slot is a real tab, never the "+".
                int index = InstanceTabs.Items.IndexOf(tab);
                InstanceTabs.Items.Remove(tab);
                if (wasSelected)
                {
                    InstanceTabs.SelectedItem = InstanceTabs.Items[Math.Max(0, index - 1)];
                }
            }
            finally
            {
                _switching = false;
            }

            UpdatePauseAllButton();

            if (InstanceTabs.SelectedItem is TabItem selected && selected.Content is InstanceView selectedView)
            {
                Title = selectedView.CurrentTitle;
            }
            else
            {
                Title = "CurePlease3";
            }

            try
            {
                await view.ShutdownAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Tab shutdown failed");
            }

            CheckProfileCollisions();
        }

        private void InstanceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_switching)
            {
                return;
            }

            if (ReferenceEquals(InstanceTabs.SelectedItem, _addTab))
            {
                AddTab(); // selects the new tab on return
                return;
            }

            if (InstanceTabs.SelectedItem is TabItem tab && tab.Content is InstanceView view)
            {
                Title = view.CurrentTitle;
            }
            else
            {
                Title = "CurePlease3";
            }
        }

        // ----- shared addon listener routing -----

        private void OnAddonCastEvent(string caster, int spellId, CastEventKind kind, int category, int actionParam)
        {
            // Name-keyed events are delivered only to the tab driving that character.
            // Bare legacy events (caster null) go to every tab.
            foreach (InstanceView view in SnapshotViews())
            {
                if (caster == null || caster.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.NotifyCastEvent(kind, spellId, category, actionParam);
                }
            }
        }

        private void OnAddonSpellLanded(string caster, int spellId, string[] recipients)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (caster == null || caster.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.HandleSpellLanded(spellId, recipients);
                }
            }
        }

        private void OnAddonActionObserved(ActionLanding action)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (action.CasterName.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.HandleActionObserved(action);
                }
            }
        }

        private void OnAddonActionCompleted(string caster, int category, int actionId)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (caster.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.NotifyActionCompleted(category, actionId);
                }
            }
        }

        private void OnAddonCommandAcknowledged(string name, string kind, string actionName)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (name.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.NotifyCommandAcknowledged(kind, actionName);
                }
            }
        }

        private void OnAddonCommandRejected(string name, string reason)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (name.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.NotifyCommandRejected(reason);
                }
            }
        }

        private void OnAddonVersion(string name, string version)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (name.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.NotifyAddonVersion(version);
                }
            }
        }

        private void OnAddonCommand(string name, AddonCommand command)
        {
            foreach (InstanceView view in SnapshotViews())
            {
                if (name.Equals(view.CharacterName, StringComparison.OrdinalIgnoreCase))
                {
                    view.HandleAddonCommand(command);
                }
            }
        }

        private void OnAddonHandshake(string name)
        {
            InstanceView[] views = SnapshotViews();
            InstanceView match = name != null
                ? views.FirstOrDefault(v => name.Equals(v.CharacterName, StringComparison.OrdinalIgnoreCase))
                : null;

            string message = "Addon handshake confirmed" + (name != null ? " (" + name + ")" : "");
            if (match != null)
            {
                match.NotifyAddonAnswered(message);
            }
            else
            {
                // Log only. CurePlease3 sends this unnamed reply right after its named one, so
                // it does not say which character answered; marking every tab as connected
                // would hide a missing addon. The old addon's replies lack the session token
                // and never get here.
                foreach (InstanceView view in views)
                {
                    view.PostLog(message);
                }
            }
        }

        private void OnAddonError(string message)
        {
            Serilog.Log.Warning("Addon listener: {Error}", message);
            foreach (InstanceView view in SnapshotViews())
            {
                view.PostLog("Addon listener: " + message);
            }
        }

        /// <summary>Addon events arrive on the UDP thread while tabs come and go on the UI thread — iterate a copy.</summary>
        private InstanceView[] SnapshotViews()
        {
            lock (_views)
            {
                return _views.ToArray();
            }
        }

        // ----- profile collision warning -----

        private void CheckProfileCollisions()
        {
            InstanceView[] views = SnapshotViews();

            var duplicates = views
                .Where(v => v.ActiveProfileName != null)
                .GroupBy(v => v.ActiveProfileName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .ToList();

            foreach (var group in duplicates)
            {
                if (!_collisionWarned.Add(group.Key))
                {
                    continue;
                }

                foreach (InstanceView view in group)
                {
                    view.PostLog("WARNING: profile '" + group.Key + "' is open in another tab too —"
                        + " last save wins. Consider character-prefixed profiles (Charname_JOB_SUB).");
                }
            }

            // Names no longer duplicated may be re-warned if they collide again later.
            _collisionWarned.RemoveWhere(n => !duplicates.Any(g => g.Key.Equals(n, StringComparison.OrdinalIgnoreCase)));
        }

        private async void OnClosing(object sender, CancelEventArgs e)
        {
            if (_shutdownComplete)
            {
                return;
            }

            // Cancel-then-close: shutdown awaits (engine stop, addon unload, detach)
            // must finish before the window is allowed to die — without e.Cancel the
            // process exits at the first await and mid-detach state is left behind.
            e.Cancel = true;
            if (_shutdownStarted)
            {
                return;
            }

            _shutdownStarted = true;
            try
            {
                foreach (InstanceView view in SnapshotViews())
                {
                    try
                    {
                        await view.ShutdownAsync();
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "Tab shutdown failed");
                    }
                }

                _addon.Dispose();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Window shutdown failed");
            }
            finally
            {
                _shutdownComplete = true;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
        }
    }
}
