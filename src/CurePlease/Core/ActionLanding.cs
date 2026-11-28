using System;
using System.Collections.Generic;

namespace CurePlease.Core
{
    public enum ActionTargetOutcome
    {
        Unknown,
        Landed,
        Resisted,
        Immune,
        NoEffect,
    }

    public sealed class ActionTargetResult
    {
        public uint TargetId { get; set; }
        public int ResultCode { get; set; }
        public int MessageId { get; set; }
        public ActionTargetOutcome Outcome { get; set; }
    }

    public sealed class ActionLanding
    {
        public string CasterName { get; set; } = string.Empty;
        public uint CasterId { get; set; }
        public int SpellId { get; set; }
        public DateTime ReceivedUtc { get; set; }
        public IReadOnlyList<ActionTargetResult> Targets { get; set; } = Array.Empty<ActionTargetResult>();
    }
}
