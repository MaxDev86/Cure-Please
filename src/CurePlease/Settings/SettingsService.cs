using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CurePlease.Settings
{
    /// <summary>
    /// JSON persistence for <see cref="CurePleaseSettings"/> with versioning and
    /// atomic publication. The engine calls <see cref="Current"/> once per tick and
    /// gets a consistent snapshot; the UI edits a copy and calls <see cref="Save"/>,
    /// which swaps the live object in one reference assignment. This replaces the
    /// legacy static mutable Form2.config read from ~1900 sites.
    /// </summary>
    public sealed class SettingsService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        private readonly object _gate = new object();
        private volatile CurePleaseSettings _current = new CurePleaseSettings();

        /// <summary>Raised after a new settings object becomes live.</summary>
        public event Action<CurePleaseSettings> SettingsChanged;

        /// <summary>The live settings. Safe to read from any thread; never mutated in place.</summary>
        public CurePleaseSettings Current => _current;

        public static string DefaultDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CurePlease");

        public static string DefaultPath => Path.Combine(DefaultDirectory, "settings.json");

        /// <summary>Serializes a deep copy — used so the UI can edit without touching live settings.</summary>
        public static CurePleaseSettings Clone(CurePleaseSettings source)
        {
            return JsonSerializer.Deserialize<CurePleaseSettings>(
                JsonSerializer.Serialize(source, JsonOptions), JsonOptions);
        }

        /// <summary>Canonical JSON with the same options as file writes — used by the settings window's dirty check.</summary>
        public static string SerializeForComparison(CurePleaseSettings settings)
        {
            return JsonSerializer.Serialize(settings, JsonOptions);
        }

        /// <summary>
        /// Loads settings from disk and publishes them. Never throws: a missing file
        /// keeps the current settings, and an unreadable/corrupt file is logged and
        /// also keeps the current settings (publishing half-valid state is worse than
        /// keeping known-good).
        /// </summary>
        public CurePleaseSettings Load(string path)
        {
            if (!File.Exists(path))
            {
                return Current;
            }

            try
            {
                string json = File.ReadAllText(path);
                CurePleaseSettings loaded = JsonSerializer.Deserialize<CurePleaseSettings>(json, JsonOptions)
                                            ?? new CurePleaseSettings();

                Migrate(loaded);
                Publish(loaded);
                return loaded;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Settings load failed for {Path}; keeping current settings", path);

                // Preserve the unreadable file before any future save overwrites it.
                try
                {
                    File.Copy(path, path + ".bad", true);
                }
                catch (Exception copyEx)
                {
                    Serilog.Log.Warning(copyEx, "Could not back up corrupt settings file {Path}", path);
                }

                return Current;
            }
        }

        /// <summary>
        /// Persists settings atomically (write-then-rename) and publishes them. False
        /// when the write failed — logged; the in-memory publish is skipped too, so a
        /// failed save never makes unsaved-on-disk settings look live.
        /// </summary>
        public bool Save(CurePleaseSettings settings, string path)
        {
            string temp = path + ".tmp";

            try
            {
                CurePleaseSettings copy = settings.DeepClone();
                Migrate(copy);
                copy.Version = CurePleaseSettings.CurrentVersion;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string json = JsonSerializer.Serialize(copy, JsonOptions);

                // Write-then-rename so a crash mid-write cannot corrupt the live file.
                File.WriteAllText(temp, json);
                File.Move(temp, path, true);
                Publish(copy);
                return true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Settings save failed for {Path}", path);

                // A failed save must not leave the temp file behind.
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                    // Best effort — a leftover .tmp is harmless.
                }

                return false;
            }
        }

        private void Publish(CurePleaseSettings settings)
        {
            lock (_gate)
            {
                _current = settings;
            }

            SettingsChanged?.Invoke(settings);
        }

        /// <summary>Makes an externally-built settings object (e.g. a legacy import) live.</summary>
        public void Adopt(CurePleaseSettings settings)
        {
            Migrate(settings);
            Publish(settings);
        }

        /// <summary>Imports a legacy CurePlease 2.x XML file and makes it live. Returns the import report.</summary>
        public LegacySettingsImporter.ImportResult ImportLegacy(string path)
        {
            LegacySettingsImporter.ImportResult result = LegacySettingsImporter.Import(path);
            Adopt(result.Settings);
            return result;
        }

        /// <summary>
        /// Migration and validation pipeline. Unknown fields are ignored by the
        /// deserializer and new fields keep their defaults; invalid numeric limits are
        /// clamped before the settings become live.
        /// </summary>
        private static void Migrate(CurePleaseSettings settings)
        {
            if (settings.Version < 1)
            {
                settings.Version = 1;
            }

            BardSettingsMigration.Migrate(settings.Bard);

            if (settings.Debuffs.EnabledRemovals.RemoveAll(
                    name => string.Equals(name, "Curse2", StringComparison.OrdinalIgnoreCase)) > 0
                && !settings.Debuffs.EnabledRemovals.Contains("Zombie"))
            {
                settings.Debuffs.EnabledRemovals.Add("Zombie");
            }

            // JSON load replaces Entries wholesale; re-add catalog spells introduced
            // after the profile was written.
            settings.Buffs.EnsureSeeded();

            settings.General.TickIntervalMs = Math.Clamp(settings.General.TickIntervalMs, 50, 10000);
            settings.General.FollowDistance = Math.Clamp(settings.General.FollowDistance, 1, 50);
            double legacyGrace = settings.Bard.LegacySongGracePeriodSeconds;
            if (!double.IsNaN(legacyGrace))
            {
                settings.General.CastGracePeriodSeconds = legacyGrace;
                settings.Bard.LegacySongGracePeriodSeconds = double.NaN;
            }

            if (settings.Version < 2)
            {
                // 0.4 was the default in version 1 and is too short for the game to accept
                // the next action. Any other value was chosen by the user and is kept.
                if (settings.General.CastGracePeriodSeconds == 0.4)
                {
                    settings.General.CastGracePeriodSeconds = GeneralSettings.DefaultCastGracePeriodSeconds;
                }

                settings.Version = 2;
            }

            double grace = settings.General.CastGracePeriodSeconds;
            settings.General.CastGracePeriodSeconds = Math.Round(
                Finite(grace < 0 ? double.NaN : grace, GeneralSettings.DefaultCastGracePeriodSeconds, 0, 60), 2);

            settings.Cures.CurePercentage = Percent(settings.Cures.CurePercentage);
            settings.Cures.PriorityCurePercentage = Percent(settings.Cures.PriorityCurePercentage);
            settings.Cures.MonitoredCurePercentage = Percent(settings.Cures.MonitoredCurePercentage);
            settings.Cures.DivineSealHpBelowPercent = Percent(settings.Cures.DivineSealHpBelowPercent);
            settings.Cures.IntentEmergencyHpPercent = Percent(settings.Cures.IntentEmergencyHpPercent);
            settings.Cures.PlSafetyHpPercent = Percent(settings.Cures.PlSafetyHpPercent);
            settings.Cures.SeriousHpPercent = Percent(settings.Cures.SeriousHpPercent);
            settings.Buffs.MpReservePercent = Percent(settings.Buffs.MpReservePercent);
            settings.Rdm.ConvertMinimumHp = Math.Min(settings.Rdm.ConvertMinimumHp, 9999u);
            settings.Curaga.CurePercentage = Percent(settings.Curaga.CurePercentage);
            settings.Curaga.RequiredMembers = Math.Clamp(settings.Curaga.RequiredMembers, 1, 6);
            settings.Rdm.ConvertMpBelowPercent = Percent(settings.Rdm.ConvertMpBelowPercent);
            settings.Sch.RaptureCureHpBelowPercent = Percent(settings.Sch.RaptureCureHpBelowPercent);
            settings.Sch.RaptureReserveCharges = Math.Min(settings.Sch.RaptureReserveCharges, (byte)5);

            ValidateTiers(settings.Cures.Tiers);
            ValidateTiers(settings.Curaga.Tiers);
            settings.Geo.RadialArcanaMpBelow = Math.Min(settings.Geo.RadialArcanaMpBelow, 99999u);
            settings.Sch.SublimationMpDeficit = Math.Min(settings.Sch.SublimationMpDeficit, 99999u);
            settings.Sch.RaptureMinimumHpLoss = Math.Min(settings.Sch.RaptureMinimumHpLoss, 999999u);
            settings.Whm.DevotionMpBelow = Math.Min(settings.Whm.DevotionMpBelow, 99999u);

            // Clean names here, so the modules, the party list, and its menu all compare the same text.
            settings.General.FollowTargetName = (settings.General.FollowTargetName ?? string.Empty).Trim();
            settings.Geo.LuopanTarget = (settings.Geo.LuopanTarget ?? string.Empty).Trim();
            settings.Geo.EntrustTarget = (settings.Geo.EntrustTarget ?? string.Empty).Trim();
            settings.Geo.EnmityPlayerName = (settings.Geo.EnmityPlayerName ?? string.Empty).Trim();
            settings.Whm.DevotionTarget = (settings.Whm.DevotionTarget ?? string.Empty).Trim();
            settings.Priorities.HighPriorityMembers = (settings.Priorities.HighPriorityMembers ?? new List<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            settings.Priorities.MonitoredWeight = Finite(settings.Priorities.MonitoredWeight, 2.0, 0, 10000);
            settings.Priorities.HighPriorityWeight = Finite(settings.Priorities.HighPriorityWeight, 1.5, 0, 10000);
            settings.Priorities.CureWeight = Finite(settings.Priorities.CureWeight, 100.0, 0, 10000);
            settings.Priorities.CuragaWeight = Finite(settings.Priorities.CuragaWeight, 80.0, 0, 10000);
            settings.Priorities.DebuffWeight = Finite(settings.Priorities.DebuffWeight, 120.0, 0, 10000);
            settings.Priorities.BuffWeight = Finite(settings.Priorities.BuffWeight, 20.0, 0, 10000);
            settings.Priorities.SongWeight = Finite(settings.Priorities.SongWeight, 25.0, 0, 10000);
            settings.Priorities.GeoWeight = Finite(settings.Priorities.GeoWeight, 24.0, 0, 10000);
            settings.Priorities.SchWeight = Finite(settings.Priorities.SchWeight, 22.0, 0, 10000);
            settings.Priorities.WhmWeight = Finite(settings.Priorities.WhmWeight, 22.0, 0, 10000);
            settings.Priorities.RdmWeight = Finite(settings.Priorities.RdmWeight, 22.0, 0, 10000);

            foreach (BuffEntry entry in settings.Buffs.Entries)
            {
                if (entry == null)
                {
                    continue;
                }

                var catalog = CurePlease.Core.BuffCatalog.Find(entry.Spell);
                double fallback = catalog != null ? catalog.DefaultMinutes : 30;
                entry.DurationMinutes = Finite(entry.DurationMinutes, fallback, 0.1, 1440);
            }

            settings.Bard.BaseDurationSeconds = Finite(settings.Bard.BaseDurationSeconds, 180, 1, 3600);
            settings.Bard.RefreshMarginSeconds = Finite(
                settings.Bard.RefreshMarginSeconds, 30, 0, settings.Bard.BaseDurationSeconds);
            settings.Bard.SongRangeYalms = Finite(settings.Bard.SongRangeYalms, 9.9, 0, 21);
            settings.Geo.EnmitySubJobId = Math.Clamp(settings.Geo.EnmitySubJobId, 0, 22);
            settings.Geo.EnmityRefreshSeconds = Math.Clamp(settings.Geo.EnmityRefreshSeconds, 0, 3600);
            settings.Sch.PerpetuanceMultiplier = Finite(settings.Sch.PerpetuanceMultiplier, 2.0, 1, 3);
            settings.Addon.Port = Math.Clamp(settings.Addon.Port, 1024, 65535);
            settings.Addon.StaleSeconds = Math.Clamp(settings.Addon.StaleSeconds, 1, 300);
            settings.Debuffs.GroupRemovalMinCount = Math.Clamp(settings.Debuffs.GroupRemovalMinCount, 0, 6);

            // Future: if (settings.Version < 3) { ... settings.Version = 3; }
        }

        private static byte Percent(byte value)
        {
            return Math.Min(value, (byte)100);
        }

        private static double Finite(double value, double fallback, double minimum, double maximum)
        {
            return Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? fallback : value,
                minimum, maximum);
        }

        private static void ValidateTiers(System.Collections.Generic.List<CureTierSettings> tiers)
        {
            if (tiers == null)
            {
                return;
            }

            foreach (CureTierSettings tier in tiers)
            {
                if (tier != null)
                {
                    tier.MinimumHpLoss = Math.Min(tier.MinimumHpLoss, 999999u);
                }
            }
        }
    }
}
