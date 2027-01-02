using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;

namespace CurePlease
{
    /// <summary>What a party member can be chosen for from their menu.</summary>
    public enum MemberRole
    {
        HighPriority,
        Follow,
        GeoTarget,
        EntrustTarget,
        DevotionTarget,
    }

    /// <summary>One choice in a party member's menu.</summary>
    public sealed class MemberMenuItem
    {
        public MemberRole Role { get; set; }
        public string Header { get; set; }
        public string ToolTip { get; set; }
        public bool IsChecked { get; set; }
    }

    /// <summary>
    /// The per-member choices on the main window. They edit the same profile settings as the
    /// settings pages; every rule about when they are used stays in the modules.
    /// </summary>
    public static class MemberMenu
    {
        private const string SelfTarget = "<me>";

        /// <summary>The choices that can apply to this character with the healer's current job.</summary>
        /// <param name="geoSpellTargetsEnemies">The chosen Geo spell is offensive, so it ignores the Geo target.</param>
        public static IReadOnlyList<MemberMenuItem> Items(PartyRow row, CurePleaseSettings settings,
            byte healerMainJob, bool geoSpellTargetsEnemies)
        {
            var items = new List<MemberMenuItem>();
            void Add(MemberRole role, string header, string toolTip)
            {
                items.Add(new MemberMenuItem
                {
                    Role = role,
                    Header = header,
                    ToolTip = toolTip + " Saved in the active profile.",
                    IsChecked = Has(settings, role, row),
                });
            }

            foreach (MemberRole role in Enum.GetValues(typeof(MemberRole)))
            {
                if (!Applies(role, row, healerMainJob))
                {
                    continue;
                }

                switch (role)
                {
                    case MemberRole.HighPriority:
                        Add(role, "High priority for healing",
                            "Heal this character before others who need it as much. The amount is under Settings → Priorities.");
                        break;
                    case MemberRole.Follow:
                        Add(role, "Follow", "Your healer follows this character.");
                        break;
                    case MemberRole.GeoTarget:
                        Add(role, "Geo spell target" + GeoNote(settings.Geo, geoSpellTargetsEnemies),
                            "Place a beneficial luopan on this character. When nobody is chosen, the watched character is used.");
                        break;
                    case MemberRole.EntrustTarget:
                        Add(role, "Entrust target"
                            + (settings.Geo.Enabled && settings.Geo.UseEntrust
                                && !string.IsNullOrWhiteSpace(settings.Geo.EntrustSpell) ? string.Empty : " (Entrust is off)"),
                            "Cast the Entrust spell on this character. When nobody is chosen, the watched character is used.");
                        break;
                    case MemberRole.DevotionTarget:
                        Add(role, "Devotion target"
                            + (settings.Whm.Enabled && settings.Whm.UseDevotion ? string.Empty : " (Devotion is off)"),
                            "Use Devotion only on this character. When nobody is chosen, anyone in your party who is low on MP can get it.");
                        break;
                }
            }

            return items;
        }

        /// <summary>The member's roles for the party list, such as "High priority · Entrust"; empty when none.</summary>
        public static string Describe(PartyRow row, CurePleaseSettings settings, byte healerMainJob)
        {
            var roles = new List<string>();
            void Add(MemberRole role, string text)
            {
                if (Applies(role, row, healerMainJob) && Has(settings, role, row))
                {
                    roles.Add(text);
                }
            }

            // Following has its own tag.
            Add(MemberRole.HighPriority, "High priority");
            Add(MemberRole.GeoTarget, "Geo");
            Add(MemberRole.EntrustTarget, "Entrust");
            Add(MemberRole.DevotionTarget, "Devotion");
            return string.Join(" · ", roles);
        }

        public static bool Has(CurePleaseSettings settings, MemberRole role, PartyRow row)
        {
            switch (role)
            {
                case MemberRole.HighPriority:
                    return settings.Priorities.HighPriorityMembers.Any(name => IsMember(name, row));
                case MemberRole.Follow:
                    return IsMember(settings.General.FollowTargetName, row);
                case MemberRole.GeoTarget:
                    return IsMember(settings.Geo.LuopanTarget, row);
                case MemberRole.EntrustTarget:
                    return IsMember(settings.Geo.EntrustTarget, row);
                case MemberRole.DevotionTarget:
                    return IsMember(settings.Whm.DevotionTarget, row);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Gives or removes a role. Only one character can hold each role except high priority,
        /// and removing one never clears another character's.
        /// </summary>
        public static void Set(CurePleaseSettings settings, MemberRole role, PartyRow row, bool on)
        {
            if (on == Has(settings, role, row))
            {
                return;
            }

            string target = !on ? string.Empty : row.IsSelf ? SelfTarget : row.Name;
            switch (role)
            {
                case MemberRole.HighPriority:
                    if (on)
                    {
                        settings.Priorities.HighPriorityMembers.Add(row.Name);
                    }
                    else
                    {
                        settings.Priorities.HighPriorityMembers.RemoveAll(name => IsMember(name, row));
                    }

                    break;
                case MemberRole.Follow:
                    settings.General.FollowTargetName = target;
                    break;
                case MemberRole.GeoTarget:
                    settings.Geo.LuopanTarget = target;
                    break;
                case MemberRole.EntrustTarget:
                    settings.Geo.EntrustTarget = target;
                    break;
                case MemberRole.DevotionTarget:
                    settings.Whm.DevotionTarget = target;
                    break;
            }
        }

        /// <summary>The activity log line for a change.</summary>
        public static string LogText(MemberRole role, PartyRow row, bool on)
        {
            switch (role)
            {
                case MemberRole.HighPriority:
                    return "High priority " + (on ? "on" : "off") + " for " + row.Name;
                case MemberRole.Follow:
                    return on ? "Follow target: " + row.Name : "Follow target cleared";
                case MemberRole.GeoTarget:
                    return "Geo spell target: " + (on ? row.Name : "nobody chosen; using the watched character");
                case MemberRole.EntrustTarget:
                    return "Entrust target: " + (on ? row.Name : "nobody chosen; using the watched character");
                default:
                    return "Devotion target: " + (on ? row.Name : "nobody chosen; anyone in the party");
            }
        }

        private static bool Applies(MemberRole role, PartyRow row, byte healerMainJob)
        {
            string job = ProfileService.JobAbbreviation(healerMainJob);
            switch (role)
            {
                case MemberRole.HighPriority:
                    return true;
                case MemberRole.Follow:
                    return row.CanFollow;
                case MemberRole.GeoTarget:
                    return job == "GEO";
                case MemberRole.EntrustTarget:
                    return job == "GEO" && !row.IsSelf && row.PartyOnlyTargetable;
                case MemberRole.DevotionTarget:
                    return job == "WHM" && !row.IsSelf && row.PartyOnlyTargetable;
                default:
                    return false;
            }
        }

        private static string GeoNote(GeoSettings geo, bool targetsEnemies)
        {
            if (!geo.Enabled || !geo.LuopanEnabled || string.IsNullOrWhiteSpace(geo.GeoSpell))
            {
                return " (Geo spell is off)";
            }

            return targetsEnemies ? " (not used: your Geo spell targets enemies)" : string.Empty;
        }

        private static bool IsMember(string name, PartyRow row)
        {
            name = name?.Trim();
            return !string.IsNullOrEmpty(name)
                && (name.Equals(row.Name, StringComparison.OrdinalIgnoreCase) || row.IsSelf && name == SelfTarget);
        }
    }
}
