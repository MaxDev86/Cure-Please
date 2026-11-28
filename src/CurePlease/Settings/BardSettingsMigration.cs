using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Core.Modules;

namespace CurePlease.Settings
{
    public static class BardSettingsMigration
    {
        public static void Migrate(BardSettings bard)
        {
            if (bard == null)
            {
                return;
            }

            var instruments = new List<string>();
            foreach (string value in bard.OwnedInstruments ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                string trimmed = value.Trim();
                BardInstrumentDefinition definition = BardInstrumentCatalog.ResolveDeclared(trimmed);
                string canonical = definition != null ? definition.Name : trimmed;
                if (!instruments.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                {
                    instruments.Add(canonical);
                }
            }

            bard.OwnedInstruments = instruments;
            bard.PartySongs = bard.PartySongs ?? new List<string>();
            if (bard.PartySongs.Count < 5)
            {
                return;
            }

            string fifth = bard.PartySongs[4]?.Trim();
            if (string.IsNullOrWhiteSpace(fifth))
            {
                return;
            }

            string clarion = bard.ClarionSong?.Trim();
            if (string.IsNullOrWhiteSpace(clarion))
            {
                bard.ClarionSong = fifth;
                bard.PartySongs.RemoveAt(4);
            }
            else if (clarion.Equals(fifth, StringComparison.OrdinalIgnoreCase))
            {
                bard.PartySongs.RemoveAt(4);
            }
        }

        public static IReadOnlyList<string> GetIssues(BardSettings bard)
        {
            var issues = new List<string>();
            if (bard == null)
            {
                return issues;
            }

            foreach (string instrument in bard.OwnedInstruments ?? new List<string>())
            {
                if (BardInstrumentCatalog.IsAmbiguousLegacyName(instrument))
                {
                    issues.Add("Select the exact " + instrument.Trim() + " version in Owned Instruments; multi-slot plans are disabled until it is resolved.");
                }
                else if (BardInstrumentCatalog.ResolveDeclared(instrument) == null)
                {
                    issues.Add("Unknown owned instrument: " + instrument.Trim() + ".");
                }
            }

            if ((bard.PartySongs?.Count ?? 0) >= 5
                && !string.IsNullOrWhiteSpace(bard.PartySongs[4])
                && !string.IsNullOrWhiteSpace(bard.ClarionSong)
                && !bard.PartySongs[4].Trim().Equals(bard.ClarionSong.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add("Party song 5 (\"" + bard.PartySongs[4].Trim() + "\") conflicts with Clarion Song (\"" + bard.ClarionSong.Trim()
                    + "\"). Remove one or make them match; no songs will be silently discarded.");
            }

            return issues;
        }
    }
}
