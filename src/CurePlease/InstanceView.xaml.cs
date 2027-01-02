using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shapes;
using CurePlease.Core;
using CurePlease.Core.Modules;
using CurePlease.Settings;
using Path = System.IO.Path;

namespace CurePlease
{
    /// <summary>
    /// One attached game instance: the attach bar, profile selector, current action,
    /// party list and engine log for a single PL character. MainWindow hosts one of
    /// these per tab; the AddonListener, GlobalSettingsService and PidRegistry are
    /// shared with the other tabs and injected by the shell.
    /// </summary>
    public partial class InstanceView : UserControl
    {
        private readonly GameStateService _state = new GameStateService();
        private readonly CastingService _casting;
        private readonly SettingsService _settings = new SettingsService();
        private readonly GlobalSettingsService _globals;
        private readonly ProfileService _profiles;
        private readonly Engine _engine;
        private readonly AddonListener _addon;
        private readonly PidRegistry _pids;
        private readonly BardModule _bard;

        /// <summary>Session-only per-member buff assignments (never saved to profiles).</summary>
        private readonly PlayerBuffAssignments _playerBuffs = new PlayerBuffAssignments();

        /// <summary>Session-only per-member enable selections (checked by default).</summary>
        private readonly PartyMemberSelections _partySelections = new PartyMemberSelections();

        /// <summary>Open Buffs popups by member name — one per member.</summary>
        private readonly Dictionary<string, PlayerBuffsPopup> _buffPopups = new Dictionary<string, PlayerBuffsPopup>(StringComparer.OrdinalIgnoreCase);
        private readonly ActivityLog _activity = new ActivityLog();
        private ScrollViewer _activityScroll;
        private bool _activityAtEnd = true;
        private string _lastPlayerName = "";
        private readonly System.Windows.Threading.DispatcherTimer _previewTimer;
        private PlayerJobsWindow _jobsWindow;
        private bool _profileComboGuard;
        private bool _addonLoadPending;
        private bool _attachmentStopHandled;
        private int _claimedPlPid;
        private byte _lastMainJob;
        private byte _lastSubJob;
        private byte _lastMainJobLevel;
        private byte _lastSubJobLevel;
        private int _actionsWithoutCommandAck;
        private bool _commandAckWarningLogged;
        private string _addonVersion;
        private bool _addonAnswered;

        /// <summary>The party list on screen, updated in place from each snapshot.</summary>
        private readonly ObservableCollection<PartyRow> _partyRows = new ObservableCollection<PartyRow>();

        // The current or last action for the status bar; null when there is nothing to show.
        private static readonly TimeSpan FinishedActionVisible = TimeSpan.FromSeconds(4);
        private string _actionText;
        private string _actionReason;
        private bool _actionInProgress;
        private DateTime _actionFinishedUtc;

        /// <summary>The tab's name until a character is connected.</summary>
        private readonly string _label;

        /// <summary>File logger tagged with this instance's character, or its label before one is known.</summary>
        private Serilog.ILogger _log;

        /// <summary>Window-title text for this instance; the shell shows it when this tab is active.</summary>
        public string CurrentTitle { get; private set; } = "CurePlease3";

        /// <summary>Attached character name; null until the first good snapshot (or after detach).</summary>
        public string CharacterName => _lastPlayerName.Length > 0 ? _lastPlayerName : null;

        /// <summary>Active profile name (for the shell's cross-tab collision check).</summary>
        public string ActiveProfileName => _profiles?.ActiveName;

        /// <summary>The port stored in this profile; only used to set the app-wide port on the first start.</summary>
        public int DesiredAddonPort => _settings.Current.Addon.Port;

        /// <summary>
        /// The port shared by all tabs (set by the shell). The in-game addon must push to the
        /// shared listener.
        /// </summary>
        public int SharedAddonPort { get; private set; }

        /// <summary>Uses a new shared port and, when attached, tells the in-game addon about it.</summary>
        public void UseAddonPort(int port)
        {
            bool changed = SharedAddonPort != 0 && _state.IsAttached;
            SharedAddonPort = port;
            if (changed)
            {
                _addonVersion = null;
                _addonAnswered = false;
                if (_state.State == ConnectionState.Connected)
                {
                    SendAddonSettings();
                    _state.SendCommand("//cp3 verify");
                }
                else
                {
                    _addonLoadPending = true; // sent once the character is back in game
                }
            }

            UpdateStatus();
        }

        private void SendAddonSettings()
        {
            _state.SendCommand("//cp3 settings 127.0.0.1 " + SharedAddonPort + " " + _addon.SessionToken);
        }

        /// <summary>What this healer is doing, in plain words.</summary>
        public HealerStatus Status { get; private set; } = HealerStatus.Describe(
            ConnectionState.Detached, false, false, false, false, false, false);

        /// <summary>"WHM/SCH" for the tab; empty before the first good snapshot or after detach.</summary>
        public string JobText { get; private set; } = string.Empty;

        /// <summary>True while the engine runs and is not paused.</summary>
        public bool IsActing => _engine.IsRunning && !IsPaused;

        private bool IsPaused => _settings.Current.General.PauseActions || _engine.PausedByZone || _engine.PausedByDeath;

        /// <summary>The character, job, or status shown on the tab changed.</summary>
        public event Action StatusChanged;

        /// <summary>Title text changed (attach/detach/snapshot). Args: the new title.</summary>
        public event Action<string> TitleChanged;

        /// <summary>Attached character changed. Args: name, or null on detach.</summary>
        public event Action<string> CharacterChanged;

        /// <summary>The active profile switched (shell checks for cross-tab collisions).</summary>
        public event Action ProfileChanged;

        public InstanceView(AddonListener addon, GlobalSettingsService globals, PidRegistry pids, string label = "Healer")
        {
            _label = label;
            TagLog();
            InitializeComponent();

            var rows = new ListCollectionView(_partyRows);
            rows.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PartyRow.GroupName)));
            PartyList.ItemsSource = rows;

            _addon = addon;
            _globals = globals;
            _activity.NewProblemsChanged += UpdateProblemCount;
            ShowActivity(_globals.Current.ActivityFilter);
            _pids = pids;

            _casting = new CastingService(_state);
            _engine = new Engine(_state, _casting, _settings)
            {
                Addon = _addon,
                PartyMemberSelections = _partySelections,
            };

            CureModule cures = new CureModule(_state);
            cures.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(cures);
            CuragaModule curaga = new CuragaModule(_state);
            curaga.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(curaga);
            DebuffModule debuffs = new DebuffModule(_state);
            debuffs.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(debuffs);
            BuffUpkeepModule buffUpkeep = new BuffUpkeepModule(_state);
            buffUpkeep.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(buffUpkeep);
            _engine.RegisterModule(new PlayerBuffModule(_state, _playerBuffs));
            _bard = new BardModule(_state);
            _bard.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(_bard);
            GeoModule geo = new GeoModule(_state);
            geo.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(geo);
            _engine.RegisterModule(new SchModule(_state));
            _engine.RegisterModule(new WhmModule(_state));
            RdmModule rdm = new RdmModule(_state);
            rdm.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _engine.RegisterModule(rdm);

            // Profiles live next to the exe (<exe>\profiles), app-level UI prefs in
            // <exe>\global_settings.json. Startup: load the default profile; on first
            // run migrate the old %appdata% settings file into it so existing setups
            // keep working. Job-combo profiles (WHM_SCH.json, Charname_BRD_NIN.json,
            // ...) auto-switch on context changes unless the global sticky-profile
            // preference is off.
            _profiles = new ProfileService(_settings);
            _profiles.AutoSwitchEnabled = _globals.Current.AutoSwitchProfiles;
            AutoSwitchBox.IsChecked = _profiles.AutoSwitchEnabled;
            _profiles.ProfileSwitched += name => Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateActiveProfileLabel();
                AppendLog("Profile active: " + name);
                ProfileChanged?.Invoke();
            }));
            _profiles.SwitchSuppressed += candidate => Dispatcher.BeginInvoke(new Action(() =>
                AppendLog("PROFILE AUTO-SWITCH OFF: staying on '" + (_profiles.ActiveName ?? "(none)")
                    + "'; job/character change matched '" + candidate + "'")));

            try
            {
                string defaultProfile = Path.Combine(_profiles.DirectoryPath, ProfileService.DefaultProfileName + ".json");
                if (File.Exists(defaultProfile))
                {
                    _profiles.SwitchTo(ProfileService.DefaultProfileName);
                }
                else if (File.Exists(SettingsService.DefaultPath))
                {
                    // One-time migration: the pre-profiles settings file becomes default.json.
                    _settings.Load(SettingsService.DefaultPath);
                    _profiles.SaveAs(ProfileService.DefaultProfileName);
                    AppendLog("Migrated " + SettingsService.DefaultPath + " to profile 'default'");
                }
                else
                {
                    // TEMPORARY: seed a default profile so there is something to edit.
                    // Later: nothing is preloaded or auto-generated — the user picks and
                    // loads a profile explicitly.
                    _profiles.SaveAs(ProfileService.DefaultProfileName);
                    AppendLog("Created default profile at " + defaultProfile);
                }
            }
            catch (Exception ex)
            {
                AppendLog("Profile load failed (using defaults): " + ex.Message);
            }

            UpdateActiveProfileLabel();
            _settings.SettingsChanged += _ => Dispatcher.BeginInvoke(new Action(UpdateActionButton));
            UpdateActionButton();

            _engine.Log += message => Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
            _state.PlayerDataDiagnostic += message => Dispatcher.BeginInvoke(new Action(() => AppendUiLog(message)));
            _engine.ZonePauseChanged += paused => Dispatcher.BeginInvoke(new Action(UpdateActionButton));
            _engine.DeathPauseChanged += paused => Dispatcher.BeginInvoke(new Action(UpdateActionButton));
            _engine.SnapshotReady += snapshot => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (snapshot != null)
                {
                    _profiles.ConsiderSnapshot(snapshot);
                }

                UpdateSnapshot(snapshot);
            }));

            string startedReason = null; // why the action in progress was chosen; engine thread only
            _engine.ActionStarted += action =>
            {
                string text = ActionText.Started(action);
                string reason = ActionText.Reason(action);
                startedReason = reason;
                Dispatcher.BeginInvoke(new Action(() => ShowAction(text, reason, inProgress: true)));
            };

            // File log gets the outcome detail the UI line omits (elapsed time).
            _engine.ActionExecuted += result =>
            {
                string reason = startedReason;
                startedReason = null;
                _log.Information(
                    "Cast {Spell} -> {Target}: {Outcome} in {ElapsedMs:0} ms{Detail}",
                    result.SpellName, result.TargetName, result.Outcome, result.Elapsed.TotalMilliseconds,
                    result.Detail.Length > 0 ? " [" + result.Detail + "]" : string.Empty);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // First, so the status refresh below already shows the addon's answer.
                    TrackCommandAcknowledgment(result);
                    _activity.AddAction(result, reason);
                    ShowAction(ActionText.Finished(result), ActionText.Outcome(result), inProgress: false);
                }));
            };

            _engine.ActionCancelled += result =>
            {
                string reason = startedReason;
                startedReason = null;
                Dispatcher.BeginInvoke(new Action(() => _activity.AddAction(result, reason)));
            };

            _state.StateChanged += state => Dispatcher.BeginInvoke(new Action(() =>
            {
                _log.Information("Connection state: {State}{Error}", state,
                    state == ConnectionState.Lost && _state.LastError != null ? " (" + _state.LastError + ")" : string.Empty);
                JobInfoItem.IsEnabled = state == ConnectionState.Connected;
                UpdateAttachmentControls();
                UpdateActionButton();
                if (state == ConnectionState.Detached)
                {
                    // Detach clears the tab identity; zoning/logout keep it.
                    _lastPlayerName = "";
                    _partyRows.Clear();
                    _actionsWithoutCommandAck = 0;
                    _commandAckWarningLogged = false;
                    _addonVersion = null;
                    _addonAnswered = false;
                    JobText = string.Empty;
                    TagLog();
                    CharacterChanged?.Invoke(null);
                    SetTitle("CurePlease3");
                }
                else if (state != ConnectionState.Connected)
                {
                    SetTitle("CurePlease3");
                }

                if (state == ConnectionState.Connected)
                {
                    // Once per attach: load the addon and push the SHARED listener's
                    // port (same order legacy used). An already-loaded addon just
                    // prints a harmless "already loaded" notice in the client console.
                    if (_addonLoadPending)
                    {
                        _addonLoadPending = false;
                        _state.SendCommand("//lua load CurePlease3");
                        SendAddonSettings();
                        AppendLog("Sent addon load (CurePlease3, port " + SharedAddonPort + ", authenticated session)");
                    }

                    // Ask the addon to confirm itself (harmless when not loaded).
                    _state.SendCommand("//cp3 verify");
                }
            }));

            // Display polling when the engine is not running: keeps status/party view
            // live after Attach without requiring Start. The engine owns snapshots
            // once started, so this timer skips those periods to avoid double reads.
            _previewTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500),
            };
            _previewTimer.Tick += (s, e) =>
            {
                if (!_engine.IsRunning && _state.IsAttached)
                {
                    GameSnapshot snapshot = _state.TakeSnapshot();
                    if (snapshot != null)
                    {
                        _profiles.ConsiderSnapshot(snapshot);
                    }

                    UpdateSnapshot(snapshot);
                }
            };
            _previewTimer.Start();

            RefreshProcessLists();
        }

        private void TagLog()
        {
            _log = Serilog.Log.ForContext("Instance", CharacterName ?? _label);
            _state.Logger = _log;
        }

        // ----- shell-facing API -----

        /// <summary>Cast event routed from the shared addon listener (thread-safe queue inside).</summary>
        public void NotifyCastEvent(CastEventKind kind, int spellId, int category, int actionParam)
        {
            _casting.NotifyCastEvent(kind, spellId, category, actionParam);
        }

        /// <summary>Outgoing-command evidence routed from the shared addon listener.</summary>
        public void NotifyCommandAcknowledged(string kind, string actionName)
        {
            _casting.NotifyCommandAcknowledged(kind, actionName);
        }

        public void NotifyCommandRejected(string reason)
        {
            _casting.NotifyCommandRejected(reason);
        }

        /// <summary>Item/JA completion evidence routed from the shared addon listener.</summary>
        public void NotifyActionCompleted(int category, int actionId)
        {
            _casting.NotifyActionCompleted(category, actionId);
        }

        /// <summary>Spell-landed report routed from the shared addon listener (bard song tracking).</summary>
        public void HandleSpellLanded(int spellId, string[] recipients)
        {
            _casting.NotifySpellLanded(spellId, recipients);
            _bard.OnSpellLanded(spellId, recipients);
        }

        /// <summary>Action3 reports carry ids and per-target outcomes for Bard reconciliation.</summary>
        public void HandleActionObserved(ActionLanding action)
        {
            _bard.OnActionObserved(action);
        }

        public void NotifyAddonVersion(string version)
        {
            _addonVersion = version;
            NotifyAddonAnswered("Addon version " + version + " confirmed");
        }

        /// <summary>The addon confirmed itself: logs it and shows it in the status bar right away.</summary>
        public void NotifyAddonAnswered(string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _addonAnswered = true;
                AppendLog(message);
                UpdateStatus();
            }));
        }

        private void TrackCommandAcknowledgment(CastResult result)
        {
            if (result.CommandAcknowledged)
            {
                _actionsWithoutCommandAck = 0;
                _addonAnswered = true;
                if (_commandAckWarningLogged)
                {
                    _commandAckWarningLogged = false;
                    AppendLog("Addon command acknowledgments recovered");
                }

                return;
            }

            _actionsWithoutCommandAck++;
            if (_actionsWithoutCommandAck < 10 || _commandAckWarningLogged)
            {
                return;
            }

            _commandAckWarningLogged = true;
            AppendLog("Addon command acknowledgments are not arriving (10 actions); delivery diagnostics are degraded. "
                + "Check CurePlease3 outgoing-text handling and GearSwap interaction"
                + (_addonVersion != null ? " (addon " + _addonVersion + ")" : string.Empty) + ".");
        }

        /// <summary>Thread-safe log line from the shell (addon events arrive on the UDP thread).</summary>
        public void PostLog(string message)
        {
            Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
        }

        /// <summary>
        /// Closes auxiliary windows, stops the engine, unloads the addon from the client,
        /// detaches and releases the claimed process id. Called on tab close and app shutdown.
        /// </summary>
        public async Task ShutdownAsync()
        {
            try
            {
                CloseAuxiliaryWindows();
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "Auxiliary-window cleanup during shutdown failed");
            }

            try
            {
                _previewTimer.Stop();
                await _engine.StopAsync();

                // Closing detaches, and detaching unloads the addon from the client.
                if (_state.IsAttached)
                {
                    _state.SendCommand("//lua unload CurePlease3");
                }

                _addonLoadPending = false;
                _state.Detach();
                if (_claimedPlPid != 0)
                {
                    _pids.Release(_claimedPlPid);
                    _claimedPlPid = 0;
                }
            }
            catch (Exception ex)
            {
                // Shutdown must not crash on a dead client — the process is exiting anyway.
                _log.Warning(ex, "Detach/cleanup during shutdown failed");
            }
        }

        private void CloseAuxiliaryWindows()
        {
            PlayerJobsWindow jobs = _jobsWindow;
            _jobsWindow = null;
            jobs?.Close();

            foreach (PlayerBuffsPopup popup in _buffPopups.Values.ToList())
            {
                popup.Close();
            }

            _buffPopups.Clear();
        }

        // ----- attach / detach -----

        /// <summary>
        /// Repopulates the process combos with running FFXI instances, preserving the
        /// current selections by PID. Each combo gets its own list copy so their
        /// selections stay independent.
        /// </summary>
        private void RefreshProcessLists()
        {
            var processes = GameProcessLocator.FindGameProcesses();
            int? plPid = (PlPidBox.SelectedItem as GameProcessInfo)?.Pid;
            int? monitoredPid = (MonitoredPidBox.SelectedItem as GameProcessInfo)?.Pid;

            PlPidBox.ItemsSource = processes.ToList();
            MonitoredPidBox.ItemsSource = processes.ToList();

            PlPidBox.SelectedItem = processes.FirstOrDefault(p => p.Pid == plPid) ?? processes.FirstOrDefault();
            MonitoredPidBox.SelectedItem = processes.FirstOrDefault(p => p.Pid == monitoredPid) ?? processes.FirstOrDefault();
        }

        private void PidCombo_DropDownOpened(object sender, EventArgs e)
        {
            RefreshProcessLists();
        }

        private void MonitoredPidBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateAttachmentControls();
        }

        private void AttachButton_Click(object sender, RoutedEventArgs e)
        {
            if (_state.IsAttached)
            {
                DetachFromGame();
                return;
            }

            if (!(PlPidBox.SelectedItem is GameProcessInfo pl))
            {
                AppendLog("Select the PL character first");
                return;
            }

            // Two tabs must never drive the same character.
            if (!_pids.TryClaim(pl.Pid))
            {
                AppendLog("That process is already attached as PL in another tab");
                return;
            }

            try
            {
                _state.Attach(pl.Pid);
                _claimedPlPid = pl.Pid;
                _addonLoadPending = true; // fires on the first Connected state
                _playerBuffs.Clear();
                _partySelections.Clear(); // session assignments belong to the previous party
                AppendLog("Attached to " + pl.DisplayName);

                // Perpetuance multiplier pre-set from owned gear; a manual Scholar-page
                // choice wins (covers bracers on a storage slip, invisible to the scan).
                PerpetuanceGear.Tier detected = PerpetuanceGear.Detect(_state);
                if (detected != null && !_settings.Current.Sch.PerpetuanceMultiplierManual
                    && detected.Multiplier != _settings.Current.Sch.PerpetuanceMultiplier)
                {
                    CurePleaseSettings updated = _settings.Current.DeepClone();
                    updated.Sch.PerpetuanceMultiplier = detected.Multiplier;
                    _settings.Adopt(updated);
                    AppendLog("Perpetuance multiplier pre-set to " + detected.Multiplier.ToString("0.00")
                        + "x (found " + detected.Label + ")");
                }
            }
            catch (Exception ex)
            {
                _addonLoadPending = false;
                _state.Detach();
                _pids.Release(pl.Pid);
                _claimedPlPid = 0;
                AppendLog("Attach failed: " + ex.Message);
            }

            UpdateAttachmentControls();
            UpdateActionButton();
        }

        private void MonitoredAttachButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_state.IsAttached)
            {
                AppendLog("Attach the PL character first");
                return;
            }

            int? selectedPid = (MonitoredPidBox.SelectedItem as GameProcessInfo)?.Pid;
            try
            {
                if (_state.IsMonitoredAttached
                    && (!selectedPid.HasValue || selectedPid.Value == _state.MonitoredProcessId))
                {
                    StopForAttachmentChange("monitored character detached");
                    _state.DetachMonitored();
                    AppendLog("Monitored character detached");
                }
                else if (selectedPid.HasValue)
                {
                    bool switching = _state.IsMonitoredAttached;
                    if (switching)
                    {
                        StopForAttachmentChange("monitored character switched");
                    }

                    _state.AttachMonitored(selectedPid.Value);
                    AppendLog((switching ? "Switched monitored character to " : "Monitored ")
                        + ((GameProcessInfo)MonitoredPidBox.SelectedItem).DisplayName);
                }
                else
                {
                    AppendLog("Select a monitored character first");
                }
            }
            catch (Exception ex)
            {
                AppendLog("Monitored attach failed: " + ex.Message);
            }

            UpdateAttachmentControls();
        }

        private void StopForAttachmentChange(string reason)
        {
            if (_attachmentStopHandled)
            {
                return;
            }

            _attachmentStopHandled = true;
            if (_engine.IsRunning)
            {
                _engine.Stop();
                AppendLog("Stop requested: " + reason);
            }
        }

        private void UpdateAttachmentControls()
        {
            bool plAttached = _state.IsAttached;
            bool monitoredAttached = _state.IsMonitoredAttached;
            if (plAttached && monitoredAttached)
            {
                _attachmentStopHandled = false;
            }
            else
            {
                StopForAttachmentChange("both PL and monitored characters must be attached");
            }

            AttachButton.Content = plAttached ? "Detach" : "Attach";
            PlPidBox.IsEnabled = !plAttached;

            int monitoredPid = _state.MonitoredProcessId;
            int? selectedPid = (MonitoredPidBox.SelectedItem as GameProcessInfo)?.Pid;
            MonitoredAttachButton.Content = monitoredAttached
                ? !selectedPid.HasValue || selectedPid.Value == monitoredPid ? "Detach" : "Switch"
                : "Attach";
            MonitoredAttachButton.IsEnabled = plAttached && (monitoredAttached || selectedPid.HasValue);
            UpdateActionButton();
        }

        /// <summary>
        /// Unloads the addon (chat command needs a live connection; silently skipped
        /// when the client is gone — the addon dies with it anyway), stops the
        /// engine, detaches, and releases the process claim. Called by the Attach
        /// toggle and on tab/window close.
        /// </summary>
        private void DetachFromGame()
        {
            StopForAttachmentChange("PL character detached");

            if (_state.SendCommand("//lua unload CurePlease3"))
            {
                AppendLog("Sent addon unload (CurePlease3)");
            }

            _addonLoadPending = false;
            _state.Detach();
            if (_claimedPlPid != 0)
            {
                _pids.Release(_claimedPlPid);
                _claimedPlPid = 0;
            }

            _playerBuffs.Clear();
            _partySelections.Clear();
            UpdateAttachmentControls();
            UpdateActionButton();
            AppendLog("Detached");
        }

        // ----- buttons -----

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            bool? saved;
            try
            {
                var window = new SettingsWindow(_settings, _profiles, _globals,
                    suggestedProfileName: SuggestProfileName(), buffFilterProvider: SuggestBuffFilter,
                    buffAttachmentProvider: () => _state.IsAttached, activeAddonPort: () => _addon.BoundPort)
                { Owner = Window.GetWindow(this) };

                // Profile ops inside the dialog (Save As/Duplicate/Delete) change the active
                // profile even when the dialog is cancelled — always refresh.
                saved = window.ShowDialog();
            }
            catch (Exception ex)
            {
                AppendLog("Settings window failed: " + ex.Message);
                _log.Error(ex, "Settings window failed");
                saved = false;
            }

            UpdateActiveProfileLabel();
            if (saved == true)
            {
                AppendLog("Settings saved to profile " + (_profiles.ActiveName ?? "(none)"));
            }
        }

        private void ImportButton_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Legacy CurePlease settings (*.xml)|*.xml",
                Title = "Import legacy settings",
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            try
            {
                LegacySettingsImporter.ImportResult result = _settings.ImportLegacy(dialog.FileName);
                AppendLog(string.Format("Imported {0}: {1} settings mapped, {2} legacy fields ignored.",
                    System.IO.Path.GetFileName(dialog.FileName), result.MappedCount, result.IgnoredCount));
                foreach (string warning in result.Warnings)
                {
                    AppendLog("  note: " + warning);
                }

                // Persist immediately — an import that only lives in memory is lost on exit.
                bool saved = _profiles.SaveActive() || _profiles.SaveAs(ProfileService.DefaultProfileName);

                UpdateActiveProfileLabel();
                AppendLog(saved
                    ? "Saved to " + _profiles.ActivePath
                    : "WARNING: import is active in memory but could not be written to a profile");
            }
            catch (Exception ex)
            {
                AppendLog("Import failed: " + ex.Message);
            }
        }

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_state.IsAttached || !_state.IsMonitoredAttached || _state.State != ConnectionState.Connected)
            {
                AppendLog("Attach both PL and monitored characters, and wait for the PL to connect, before starting");
                UpdateActionButton();
                return;
            }

            bool resuming = IsPaused;
            if (!_engine.IsRunning)
            {
                SetActionsPaused(false);
                _engine.ResumeFromZone();
                _engine.ResumeFromDeath();
                _engine.Start();
            }
            else if (resuming)
            {
                SetActionsPaused(false);
                _engine.ResumeFromZone();
                _engine.ResumeFromDeath();
                AppendLog("All actions resumed");
            }
            else
            {
                PauseActions();
            }

            UpdateActionButton();
        }

        /// <summary>
        /// Pauses this healer if it is acting. Unlike the button, this also works while the client
        /// is between zones. A healer already paused by zoning or death needs nothing more: only
        /// Resume ends those pauses, never the game.
        /// </summary>
        public void PauseActions()
        {
            if (!IsActing)
            {
                return;
            }

            SetActionsPaused(true);
            AppendLog("All actions paused");
            UpdateActionButton();
        }

        /// <summary>Runs a PL-only addon command on the UI thread using the existing Start/Pause lifecycle.</summary>
        public void HandleAddonCommand(AddonCommand command)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (command == AddonCommand.Start && !IsActing)
                {
                    StartButton_Click(null, null);
                }
                else if (command != AddonCommand.Start)
                {
                    PauseActions();
                }
            }));
        }

        private void SetActionsPaused(bool paused)
        {
            if (_settings.Current.General.PauseActions == paused)
            {
                return;
            }

            CurePleaseSettings updated = _settings.Current.DeepClone();
            updated.General.PauseActions = paused;
            _settings.Adopt(updated);

            if (!_profiles.SaveActive() && !_profiles.SaveAs(ProfileService.DefaultProfileName))
            {
                AppendLog("WARNING: pause state could not be written to the profile file");
            }

            UpdateActiveProfileLabel();
        }

        // ----- snapshot display -----

        private void UpdateSnapshot(GameSnapshot snapshot)
        {
            ExpireAction();
            UpdateAttachmentControls();
            if (!_state.IsAttached)
            {
                // A snapshot queued before a detach must not bring the old party back.
                _partyRows.Clear();
                return;
            }

            if (snapshot == null)
            {
                if (_state.PlayerDataUnavailable && _state.State == ConnectionState.Connected)
                {
                    return;
                }

                _partyRows.Clear();
                return;
            }

            PlayerState pl = snapshot.Player;
            bool characterChanged = !string.Equals(_lastPlayerName, pl.Name, StringComparison.Ordinal);
            if (characterChanged)
            {
                _lastPlayerName = pl.Name ?? "";
                TagLog();
                CharacterChanged?.Invoke(CharacterName);
            }

            _lastMainJob = pl.MainJob;
            _lastSubJob = pl.SubJob;
            _lastMainJobLevel = pl.MainJobLevel;
            _lastSubJobLevel = pl.SubJobLevel;

            string titleJob = ProfileService.JobAbbreviation(pl.MainJob) ?? pl.MainJob.ToString();
            string titleSub = ProfileService.JobAbbreviation(pl.SubJob);
            SetTitle("CurePlease3 - " + pl.Name + " " + titleJob + pl.MainJobLevel
                + (titleSub != null ? "/" + titleSub + pl.SubJobLevel : string.Empty));

            string jobText = titleJob + (titleSub != null ? "/" + titleSub : string.Empty);
            if (jobText != JobText || characterChanged)
            {
                JobText = jobText;
                StatusChanged?.Invoke();
            }

            string followTarget = _settings.Current.General.FollowTargetName ?? string.Empty;
            List<PartyRow> rows = BuildPartyRows(snapshot, _playerBuffs, _partySelections, followTarget);
            ShowRoles(rows);
            PartyRow.Merge(_partyRows, rows);
        }

        private static List<PartyRow> BuildPartyRows(GameSnapshot snapshot, PlayerBuffAssignments assignments,
            PartyMemberSelections selections, string followTarget)
        {
            PlayerState pl = snapshot.Player;
            List<PartyRow> rows = snapshot.PartyMembers
                .Where(m => m.Active && m.Name.Length > 0)
                .GroupBy(m => m.ServerId) // stale duplicate slots can carry the same character twice
                .Select(g => g.First())
                .OrderBy(m => m.MemberNumber)
                .Select(m => new PartyRow(m, pl.Name, assignments, selections, followTarget,
                    snapshot.MonitoredName, snapshot.PartyFromMonitored))
                .ToList();

            if (snapshot.PartyFromMonitored && rows.All(row => !row.IsSelf))
            {
                rows.Insert(0, new PartyRow(pl, assignments, selections, followTarget, snapshot.MonitoredName));
            }

            return rows;
        }

        private void SetTitle(string title)
        {
            CurrentTitle = title;
            TitleChanged?.Invoke(title);
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            MoreButton.ContextMenu.PlacementTarget = MoreButton;
            MoreButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            MoreButton.ContextMenu.IsOpen = true;
        }

        private void JobInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_jobsWindow != null && _jobsWindow.IsLoaded)
            {
                _jobsWindow.RefreshRows();
                _jobsWindow.Activate();
                return;
            }

            _jobsWindow = new PlayerJobsWindow(_state) { Owner = Window.GetWindow(this) };
            _jobsWindow.Closed += (s, args) => _jobsWindow = null;
            _jobsWindow.Show();
        }

        /// <summary>
        /// Per-row Buffs button: the PL row deep-links to Settings → PL Buff Upkeep
        /// (self-buffs are profile settings; one owner per target), everyone else
        /// gets the session-assignment popup.
        /// </summary>
        private void PlayerBuffsButton_Click(object sender, RoutedEventArgs e)
        {
            if (ButtonRow(sender) is PartyRow row)
            {
                OpenBuffs(row);
            }
        }

        private void OpenBuffs(PartyRow row)
        {
            if (row.IsSelf)
            {
                try
                {
                    var window = new SettingsWindow(_settings, _profiles, _globals, "PL Buff Upkeep",
                        SuggestProfileName(), SuggestBuffFilter, () => _state.IsAttached,
                        () => _addon.BoundPort) { Owner = Window.GetWindow(this) };
                    window.ShowDialog();
                }
                catch (Exception ex)
                {
                    AppendLog("Settings window failed: " + ex.Message);
                    _log.Error(ex, "Settings window failed");
                }

                UpdateActiveProfileLabel();
                return;
            }

            if (_buffPopups.TryGetValue(row.Name, out PlayerBuffsPopup open) && open.IsLoaded)
            {
                open.Activate();
                return;
            }

            _state.TryGetCurrentJobDetails(out byte mainJob, out byte mainLevel, out byte subJob, out byte subLevel);
            var popup = new PlayerBuffsPopup(row.Name, _playerBuffs, row.PartyOnlyTargetable,
                mainJob, mainLevel, subJob, subLevel) { Owner = Window.GetWindow(this) };
            popup.Closed += (s, args) => _buffPopups.Remove(row.Name);
            _buffPopups[row.Name] = popup;
            popup.Show();
        }

        /// <summary>The PartyRow behind a party-list button.</summary>
        private static PartyRow ButtonRow(object sender)
        {
            return (sender as FrameworkElement)?.DataContext as PartyRow;
        }

        // ----- follow (party row button) -----

        /// <summary>Party row Follow/Stop button: sets or clears the follow target (persisted in the active profile). The PL cannot follow itself.</summary>
        private void FollowButton_Click(object sender, RoutedEventArgs e)
        {
            PartyRow row = ButtonRow(sender);
            if (row == null || row.IsSelf)
            {
                return;
            }

            SetRole(row, MemberRole.Follow, !MemberMenu.Has(_settings.Current, MemberRole.Follow, row));
        }

        // ----- member menu (right-click or "⋯" on a party row) -----

        private void MemberRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var element = (FrameworkElement)sender;
            if (!(element.DataContext is PartyRow row))
            {
                e.Handled = true;
                return;
            }

            FillMemberMenu(element.ContextMenu, row);
            element.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        }

        private void MemberMenuButton_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            DependencyObject parent = button;
            while (parent != null && (parent as FrameworkElement)?.ContextMenu == null)
            {
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            }

            if (!(parent is FrameworkElement element) || !(button.DataContext is PartyRow row))
            {
                return;
            }

            // The row's own menu, so right-clicking this button opens the same one.
            FillMemberMenu(element.ContextMenu, row);
            element.ContextMenu.PlacementTarget = button;
            element.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            element.ContextMenu.IsOpen = true;
        }

        private void FillMemberMenu(ContextMenu menu, PartyRow row)
        {
            menu.Items.Clear();
            menu.Items.Add(new MenuItem { Header = row.Name, IsEnabled = false, FontWeight = FontWeights.SemiBold });

            string geoSpell = _settings.Current.Geo.GeoSpell;
            bool geoTargetsEnemies = ((_state.FindSpell(geoSpell)?.ValidTargets ?? 0) & 32) != 0;
            foreach (MemberMenuItem choice in MemberMenu.Items(row, _settings.Current, _lastMainJob, geoTargetsEnemies))
            {
                var item = new MenuItem
                {
                    Header = choice.Header,
                    ToolTip = choice.ToolTip,
                    IsCheckable = true,
                    IsChecked = choice.IsChecked,
                };
                MemberRole role = choice.Role;
                item.Click += (s, e) => SetRole(row, role, item.IsChecked);
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            var buffs = new MenuItem { Header = "Choose buffs…", ToolTip = row.BuffButtonTooltip };
            buffs.Click += (s, e) => OpenBuffs(row);
            menu.Items.Add(buffs);
        }

        /// <summary>Gives or removes a member's role and saves it in the active profile.</summary>
        private void SetRole(PartyRow row, MemberRole role, bool on)
        {
            CurePleaseSettings updated = _settings.Current.DeepClone();
            MemberMenu.Set(updated, role, row, on);
            _settings.Adopt(updated);
            PersistQuietly();
            ShowRoles(_partyRows);
            AppendLog(MemberMenu.LogText(role, row, on));
        }

        private void ShowRoles(IEnumerable<PartyRow> rows)
        {
            foreach (PartyRow row in rows)
            {
                row.Roles = MemberMenu.Describe(row, _settings.Current, _lastMainJob);
            }
        }

        /// <summary>Saves the active profile after a quick settings change; warns in the log on failure.</summary>
        private void PersistQuietly()
        {
            if (!_profiles.SaveActive() && !_profiles.SaveAs(ProfileService.DefaultProfileName))
            {
                AppendLog("WARNING: settings change could not be written to the profile file");
            }
        }

        // ----- profile row -----

        private void AutoSwitchBox_Toggled(object sender, RoutedEventArgs e)
        {
            _profiles.AutoSwitchEnabled = AutoSwitchBox.IsChecked;
            _globals.Current.AutoSwitchProfiles = _profiles.AutoSwitchEnabled;
            _globals.Save();
        }

        private void UpdateActiveProfileLabel()
        {
            _profileComboGuard = true;
            try
            {
                var names = _profiles.ListProfiles();
                string active = _profiles.ActiveName;
                ActiveProfileBox.ItemsSource = names;
                ActiveProfileBox.SelectedItem = active == null
                    ? null
                    : names.FirstOrDefault(n => n.Equals(active, StringComparison.OrdinalIgnoreCase));
                ActiveProfileBox.Text = active ?? "(none)";
            }
            finally
            {
                _profileComboGuard = false;
            }
        }

        private void ActiveProfileBox_DropDownOpened(object sender, EventArgs e)
        {
            // Pick up profiles created/duplicated/deleted while the window was open.
            UpdateActiveProfileLabel();
        }

        private void ActiveProfileBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_profileComboGuard || !(ActiveProfileBox.SelectedItem is string name))
            {
                return;
            }

            if (_profiles.ActiveName != null && name.Equals(_profiles.ActiveName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // SwitchTo fires ProfileSwitched, which refreshes the combo and logs.
            if (!_profiles.SwitchTo(name))
            {
                AppendLog("Profile load failed: " + name + " — keeping the current settings");
                UpdateActiveProfileLabel();
            }
        }

        /// <summary>"Charname_MAIN_SUB" from the last snapshot, for the settings window's Save As prompt.</summary>
        private string SuggestProfileName()
        {
            return _lastPlayerName.Length > 0 && _lastMainJob != 0
                ? ProfileService.ProfileNameFor(_lastPlayerName, _lastMainJob, _lastSubJob)
                : null;
        }

        /// <summary>PL Buff Upkeep filter preset from a fresh attached-player read; null when detached or unreadable.</summary>
        private BuffFilterPreset SuggestBuffFilter()
        {
            if (!_state.IsAttached
                || !_state.TryGetCurrentJobDetails(out byte mainJob, out byte mainLevel, out byte subJob, out byte subLevel))
            {
                return null;
            }

            return new BuffFilterPreset
            {
                MainJob = mainJob,
                MainLevel = mainLevel,
                SubJob = subJob,
                SubLevel = subLevel,
            };
        }

        private void UpdateActionButton()
        {
            bool plAttached = _state.IsAttached;
            bool monitoredAttached = _state.IsMonitoredAttached;
            bool running = plAttached && monitoredAttached && _engine.IsRunning;
            bool paused = running && IsPaused;
            StartButton.Content = !running ? "▶  Start" : paused ? "▶  Resume" : "❚❚  Pause";
            StartButton.SetResourceReference(BackgroundProperty, paused ? "ResumeButtonBrush" : "PrimaryButtonBrush");
            StartButton.SetResourceReference(BorderBrushProperty, paused ? "StatusWarningBrush" : "StatusSuccessBrush");
            StartButton.IsEnabled = plAttached && monitoredAttached && _state.State == ConnectionState.Connected;
            StartButton.ToolTip = !plAttached
                ? "Attach your healer first."
                : !monitoredAttached
                    ? "Attach the character to watch first."
                    : _state.State != ConnectionState.Connected
                        ? "Wait for your healer to connect."
                        : !running
                            ? "Start healing. Detaching either character stops it."
                            : _engine.PausedByZone
                                ? "Resume actions after zoning."
                                : _engine.PausedByDeath
                                    ? "Resume actions after being raised."
                                    : paused
                                        ? "Resume all actions."
                                        : "Pause new actions. The party list keeps updating.";
            UpdateStatus();
        }

        // ----- status bar -----

        private void ShowAction(string text, string reason, bool inProgress)
        {
            _actionText = text;
            _actionReason = reason;
            _actionInProgress = inProgress;
            _actionFinishedUtc = DateTime.UtcNow;
            UpdateStatus();
        }

        /// <summary>
        /// Drops an old result from the status bar. The engine takes no snapshot while it waits
        /// for an action, so one still marked as in progress here was cancelled.
        /// </summary>
        private void ExpireAction()
        {
            if (_actionInProgress || DateTime.UtcNow - _actionFinishedUtc > FinishedActionVisible)
            {
                _actionText = null;
                _actionReason = null;
                _actionInProgress = false;
            }
        }

        private void UpdateStatus()
        {
            bool plAttached = _state.IsAttached;
            bool monitoredAttached = _state.IsMonitoredAttached;
            HealerStatus status = HealerStatus.Describe(_state.State, plAttached, monitoredAttached, _engine.IsRunning,
                _settings.Current.General.PauseActions, _engine.PausedByZone, _engine.PausedByDeath);

            StateText.Text = status.Label.ToUpperInvariant();
            StateText.SetResourceReference(TextBlock.ForegroundProperty, status.BrushKey);

            // A cast already under way still finishes after Pause, so keep showing it; a detach stops
            // the engine and ends it.
            bool showAction = _actionText != null && _engine.IsRunning
                && (status.Level == StatusLevel.Good || _actionInProgress);
            ActionRun.Text = showAction ? _actionText
                : status.Level == StatusLevel.Good ? "Watching the party" : status.Message;
            ReasonRun.Text = showAction && !string.IsNullOrEmpty(_actionReason) ? "   " + _actionReason : string.Empty;

            SetConnection(StatusDot, StatusText, _state.State == ConnectionState.Lost ? StatusLevel.Problem
                    : !plAttached ? StatusLevel.Idle
                    : _state.State == ConnectionState.Connected ? StatusLevel.Good : StatusLevel.Waiting,
                _state.State == ConnectionState.Lost ? "Lost" : !plAttached ? "Not connected"
                    : _state.State == ConnectionState.Connected ? "Connected" : "Waiting for login");
            SetConnection(MonitoredStatusDot, MonitoredStatusText,
                monitoredAttached ? StatusLevel.Good : StatusLevel.Idle,
                monitoredAttached ? "Connected" : "Not connected");

            bool addonKnown = _addonVersion != null || _addonAnswered;
            bool portFailed = SharedAddonPort != 0 && _addon.BoundPort == 0;
            AddonStatusPanel.Visibility = plAttached || portFailed ? Visibility.Visible : Visibility.Collapsed;
            if (portFailed)
            {
                SetConnection(AddonStatusDot, AddonStatusText, StatusLevel.Problem,
                    "Addon port " + SharedAddonPort + " is not available");
                AddonStatusPanel.ToolTip = "Another program, or another copy of Cure Please, is probably using this port, "
                    + "so the addon cannot report to the app. Close it and press Save in Settings, "
                    + "or choose another port under Settings → General.";
            }
            else
            {
                SetConnection(AddonStatusDot, AddonStatusText,
                    addonKnown && !_commandAckWarningLogged ? StatusLevel.Good : StatusLevel.Waiting,
                    _commandAckWarningLogged ? "Addon not answering" : addonKnown ? "Addon connected" : "Waiting for the addon");
                AddonStatusPanel.ToolTip = _addonVersion != null ? "CurePlease3 addon " + _addonVersion : "The CurePlease3 Windower addon";
            }

            if (!status.Equals(Status))
            {
                Status = status;
                StatusChanged?.Invoke();
            }
        }

        private static void SetConnection(Shape dot, TextBlock label, StatusLevel level, string text)
        {
            dot.SetResourceReference(Shape.FillProperty, HealerStatus.LevelBrushKey(level));
            label.Text = text;
        }

        private void AppendLog(string message)
        {
            AppendUiLog(message);

            // Mirror every new entry to the rolling file (quoted — log lines are
            // plain text, not message templates). Trimming the UI never trims the file.
            _log.Information("{LogLine}", message);
        }

        private void AppendUiLog(string message)
        {
            _activity.Add(message);
        }

        // ----- activity log views -----

        private void ActivityFilter_Checked(object sender, RoutedEventArgs e)
        {
            // Also raised while the window is built, before the services are set.
            if (_globals == null)
            {
                return;
            }

            ActivityFilter filter = sender == ProblemsFilter ? ActivityFilter.Problems
                : sender == EverythingFilter ? ActivityFilter.Everything
                : ActivityFilter.Actions;
            if (filter != _activity.Filter)
            {
                ShowActivity(filter);
                _globals.Current.ActivityFilter = filter;
                _globals.Save();
            }
        }

        private void ShowActivity(ActivityFilter filter)
        {
            _activity.Filter = filter;
            ActivityList.ItemsSource = _activity.Lines(filter);
            NoActivityText.Text = filter == ActivityFilter.Problems ? "No problems so far." : "Nothing has happened yet.";
            (filter == ActivityFilter.Problems ? ProblemsFilter
                : filter == ActivityFilter.Everything ? EverythingFilter : ActionsFilter).IsChecked = true;
            UpdateProblemCount();
            _activityAtEnd = true;
            _activityScroll?.ScrollToEnd();
        }

        private void UpdateProblemCount()
        {
            int count = _activity.NewProblems;
            ProblemsFilter.Content = count == 0 ? "Problems" : "Problems (" + count + " new)";
            ProblemsFilter.SetResourceReference(ForegroundProperty, count == 0 ? "TextSecondaryBrush" : "StatusWarningBrush");
        }

        /// <summary>Keeps the newest line in view, unless the user has scrolled up to read.</summary>
        private void ActivityList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            _activityScroll = e.OriginalSource as ScrollViewer ?? _activityScroll;
            if (_activityScroll == null)
            {
                return;
            }

            // A change in height means new lines or a resize; anything else is the user scrolling.
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            {
                _activityAtEnd = _activityScroll.VerticalOffset >= _activityScroll.ScrollableHeight - 1;
            }
            else if (_activityAtEnd)
            {
                _activityScroll.ScrollToEnd();
            }
        }

        private void CopyActivity_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
        {
            // In list order, not in the order they were selected.
            IEnumerable<ActivityLine> lines = ActivityList.Items.Cast<ActivityLine>().Where(ActivityList.SelectedItems.Contains);
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // Another program is holding the clipboard; the user can copy again.
            }
        }

        private void CopyActivity_CanExecute(object sender, System.Windows.Input.CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = ActivityList.SelectedItems.Count > 0;
        }
    }
}
