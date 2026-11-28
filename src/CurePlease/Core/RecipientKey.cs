using System;

namespace CurePlease.Core
{
    public readonly struct RecipientKey : IEquatable<RecipientKey>
    {
        public RecipientKey(uint serverId, string displayName)
        {
            ServerId = serverId;
            DisplayName = displayName?.Trim() ?? string.Empty;
        }

        public uint ServerId { get; }
        public string DisplayName { get; }

        public bool Equals(RecipientKey other)
        {
            if (ServerId != 0 || other.ServerId != 0)
            {
                return ServerId != 0 && ServerId == other.ServerId;
            }

            return string.Equals(DisplayName, other.DisplayName, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj) => obj is RecipientKey other && Equals(other);

        public override int GetHashCode()
        {
            return ServerId != 0
                ? ServerId.GetHashCode()
                : StringComparer.OrdinalIgnoreCase.GetHashCode(DisplayName ?? string.Empty);
        }

        public override string ToString() => DisplayName;
    }
}
