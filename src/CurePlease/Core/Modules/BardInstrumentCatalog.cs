using System;
using System.Collections.Generic;
using System.Linq;

namespace CurePlease.Core.Modules
{
    public sealed class BardInstrumentDefinition
    {
        public string Name { get; private set; }
        public int[] ItemIds { get; private set; }
        public int BonusSlots { get; private set; }
        public bool GrantsHonorMarch { get; private set; }
        public bool GrantsAria { get; private set; }

        public BardInstrumentDefinition(string name, int bonusSlots, int[] itemIds,
            bool grantsHonorMarch = false, bool grantsAria = false)
        {
            Name = name;
            BonusSlots = bonusSlots;
            ItemIds = itemIds;
            GrantsHonorMarch = grantsHonorMarch;
            GrantsAria = grantsAria;
        }
    }

    public static class BardInstrumentCatalog
    {
        public const string Marsyas = "Marsyas";
        public const string DaurdablaPlus1 = "Daurdabla (90/95)";
        public const string DaurdablaPlus2 = "Daurdabla (99)";
        public const string LoughnashadeIncomplete = "Loughnashade (Incomplete)";
        public const string Loughnashade119 = "Loughnashade (119)";
        public const string Loughnashade119II = "Loughnashade (119 II)";
        public const string Loughnashade119III = "Loughnashade (119 III)";

        public static readonly IReadOnlyList<BardInstrumentDefinition> DeclaredInstruments = new[]
        {
            new BardInstrumentDefinition(Marsyas, 0, new[] { 21398 }, grantsHonorMarch: true),
            new BardInstrumentDefinition("Gjallarhorn", 0, new[] { 18342, 18572, 18577, 18578, 18579, 18580, 18840 }),
            new BardInstrumentDefinition(DaurdablaPlus1, 1, new[] { 18574, 18575, 18576 }),
            new BardInstrumentDefinition(DaurdablaPlus2, 2, new[] { 18571, 18839 }),
            new BardInstrumentDefinition("Blurred Harp", 1, new[] { 21400 }),
            new BardInstrumentDefinition("Blurred Harp +1", 1, new[] { 21401 }),
            new BardInstrumentDefinition("Terpander", 1, new[] { 21407 }),
            new BardInstrumentDefinition(LoughnashadeIncomplete, 0, new[] { 22304 }),
            new BardInstrumentDefinition(Loughnashade119, 0, new[] { 22305 }),
            new BardInstrumentDefinition(Loughnashade119II, 1, new[] { 22306 }, grantsAria: true),
            new BardInstrumentDefinition(Loughnashade119III, 2, new[] { 22307 }, grantsAria: true),
        };

        public static readonly IReadOnlyList<string> KnownNames =
            DeclaredInstruments.Select(instrument => instrument.Name).ToList();

        public static bool IsAmbiguousLegacyName(string name)
        {
            return string.Equals(name?.Trim(), "Loughnashade", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name?.Trim(), "Daurdabla", StringComparison.OrdinalIgnoreCase);
        }

        public static BardInstrumentDefinition ResolveDeclared(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || IsAmbiguousLegacyName(name))
            {
                return null;
            }

            string trimmed = name.Trim();
            return DeclaredInstruments.FirstOrDefault(instrument =>
                instrument.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        public static BardInstrumentDefinition ResolveItem(int itemId)
        {
            return DeclaredInstruments.FirstOrDefault(instrument => instrument.ItemIds.Contains(itemId));
        }
    }
}
