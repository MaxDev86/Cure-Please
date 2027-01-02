using System;
using System.IO;
using System.Text.Json;
using CurePlease.Core;

namespace CurePlease.Settings
{
    /// <summary>
    /// App-level preferences that are NOT job behavior — they live in one global
    /// file next to the exe (<c>global_settings.json</c>), not inside the
    /// per-combo profile files. Everything here must default to the
    /// least-surprising value (nothing hidden, nothing filtered).
    /// </summary>
    public sealed class GlobalSettings
    {
        public int Version { get; set; } = 1;

        /// <summary>
        /// Settings window: trim the job-page nav to the active profile's
        /// main/sub combo. OFF by default — every page stays visible unless the
        /// user explicitly asks for the filter (a view preference only; the
        /// settings model keeps every section regardless).
        /// </summary>
        public bool FilterJobPagesByCombo { get; set; }

        /// <summary>
        /// Settings window: open the Advanced section of every page. OFF by default; the section
        /// header names what is inside. Follows the section the user opened or closed last.
        /// </summary>
        public bool ShowAdvancedSettings { get; set; }

        /// <summary>
        /// Auto-switch profiles when the character/job context changes (legacy
        /// behavior, default ON). When OFF, a manually picked profile is fully
        /// sticky — important for users with several variants of the same combo
        /// profile (e.g. different bar- spells or cure priorities per WHM_SCH
        /// variant); a would-have-switched notice is logged instead.
        /// </summary>
        public bool AutoSwitchProfiles { get; set; } = true;

        /// <summary>
        /// UDP port the addon reports to, shared by every tab. Null until the first start,
        /// which takes it from the default profile, where older versions kept it.
        /// </summary>
        public int? AddonPort { get; set; }

        /// <summary>The activity log view picked last. Actions hides detail, but the count of new problems stays visible.</summary>
        public ActivityFilter ActivityFilter { get; set; } = ActivityFilter.Actions;
    }

    /// <summary>
    /// Load/save for the single global settings file. UI-thread only; unlike
    /// <see cref="SettingsService"/> there is no engine consumer, so a plain
    /// mutable <see cref="Current"/> is fine.
    /// </summary>
    public sealed class GlobalSettingsService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
        };

        private readonly string _path;

        /// <summary>The port in use was never written to the file, so the next save must try again.</summary>
        private bool _portUnsaved;

        public GlobalSettingsService(string path = null)
        {
            _path = path ?? DefaultPath;
        }

        public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "global_settings.json");

        public GlobalSettings Current { get; private set; } = new GlobalSettings();

        /// <summary>The settings window saved; the app should be listening on <see cref="GlobalSettings.AddonPort"/>.</summary>
        public event Action AddonPortSaved;

        /// <summary>False for a port outside the allowed range and for the addon's fixed chat port.</summary>
        public static bool IsValidAddonPort(int port)
        {
            return port >= 1024 && port <= 65535 && port != AddonListener.ChatPort;
        }

        /// <summary>
        /// The port to start with. When none is stored, takes the one older versions kept in the
        /// profile, or the default if that one is not valid, and stores it.
        /// </summary>
        public int EnsureAddonPort(int profilePort)
        {
            if (Current.AddonPort == null)
            {
                Current.AddonPort = IsValidAddonPort(profilePort) ? profilePort : new AddonSettings().Port;
                _portUnsaved = !Save();
            }

            return Current.AddonPort.Value;
        }

        /// <summary>
        /// Stores the port and asks the app to use it. The app is also asked for an unchanged
        /// port, to retry one that was taken. Returns false when the file could not be written; a
        /// changed port is then not used.
        /// </summary>
        public bool SaveAddonPort(int port)
        {
            int? previous = Current.AddonPort;
            bool stored = true;
            if (previous != port || _portUnsaved)
            {
                Current.AddonPort = port;
                stored = Save();
                if (!stored && previous != port)
                {
                    Current.AddonPort = previous;
                    return false;
                }
            }

            AddonPortSaved?.Invoke();
            return stored;
        }

        /// <summary>Loads the file; missing or unreadable files fall back to defaults.</summary>
        public void Load()
        {
            try
            {
                if (File.Exists(_path))
                {
                    Current = JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(_path), JsonOptions)
                              ?? new GlobalSettings();
                    if (!Enum.IsDefined(typeof(ActivityFilter), Current.ActivityFilter))
                    {
                        Current.ActivityFilter = ActivityFilter.Actions;
                    }

                    if (Current.AddonPort is int port && !IsValidAddonPort(port))
                    {
                        Serilog.Log.Warning("Ignoring invalid addon port {Port} in {Path}", port, _path);
                        Current.AddonPort = null;
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Global settings load failed for {Path}; using defaults", _path);
                Current = new GlobalSettings();
            }
        }

        /// <summary>Write-then-rename so a crash mid-write cannot corrupt the file. False when it could not be written.</summary>
        public bool Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                string temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Current, JsonOptions));
                File.Move(temp, _path, true);
                _portUnsaved = false;
                return true;
            }
            catch (Exception ex)
            {
                // A UI preference failing to persist must never break the app.
                Serilog.Log.Warning(ex, "Global settings save failed for {Path}", _path);
                return false;
            }
        }
    }
}
