using System;
using CurePlease.Core;

namespace CurePlease
{
    /// <summary>How much attention a status needs; decides its color.</summary>
    public enum StatusLevel
    {
        /// <summary>Nothing is set up yet.</summary>
        Idle,

        /// <summary>Running normally.</summary>
        Good,

        /// <summary>Not acting: stopped, paused, or waiting for something.</summary>
        Waiting,

        /// <summary>Something is wrong and needs the user.</summary>
        Problem,
    }

    /// <summary>The state of one healer in plain words, for the status bar and the tab.</summary>
    public sealed class HealerStatus : IEquatable<HealerStatus>
    {
        private HealerStatus(StatusLevel level, string label, string message)
        {
            Level = level;
            Label = label;
            Message = message;
        }

        public StatusLevel Level { get; }

        /// <summary>One or two words, such as "Running".</summary>
        public string Label { get; }

        /// <summary>What is going on, or what to do next. Empty while running.</summary>
        public string Message { get; }

        /// <summary>Theme brush for this status.</summary>
        public string BrushKey => LevelBrushKey(Level);

        public static string LevelBrushKey(StatusLevel level)
        {
            switch (level)
            {
                case StatusLevel.Good: return "StatusSuccessBrush";
                case StatusLevel.Waiting: return "StatusWarningBrush";
                case StatusLevel.Problem: return "StatusErrorBrush";
                default: return "TextMutedBrush";
            }
        }

        public static HealerStatus Describe(ConnectionState connection, bool healerAttached, bool watchedAttached,
            bool running, bool pausedByUser, bool pausedByZone, bool pausedByDeath)
        {
            if (connection == ConnectionState.Lost)
            {
                return new HealerStatus(StatusLevel.Problem, "Lost connection",
                    "The game is not answering. If it was closed, press Detach, then attach again.");
            }

            if (!healerAttached)
            {
                return new HealerStatus(StatusLevel.Idle, "Not connected",
                    "Choose your healer and press Attach.");
            }

            if (!watchedAttached)
            {
                return new HealerStatus(StatusLevel.Waiting, "Not ready",
                    "Choose the character to watch and press Attach.");
            }

            // Pauses come before the login check, so a paused healer never reads as about to act again.
            if (running && pausedByDeath)
            {
                return new HealerStatus(StatusLevel.Waiting, "Paused",
                    "Your healer was knocked out. Press Resume once raised.");
            }

            if (running && pausedByZone)
            {
                return new HealerStatus(StatusLevel.Waiting, "Paused",
                    "Paused after changing zones. Press Resume when ready.");
            }

            if (running && pausedByUser)
            {
                return new HealerStatus(StatusLevel.Waiting, "Paused",
                    "Nothing is cast until you press Resume.");
            }

            if (connection != ConnectionState.Connected)
            {
                return new HealerStatus(StatusLevel.Waiting, "Waiting",
                    "Your healer is zoning or not logged in yet.");
            }

            return running
                ? new HealerStatus(StatusLevel.Good, "Running", string.Empty)
                : new HealerStatus(StatusLevel.Waiting, "Stopped", "Press Start to begin.");
        }

        public bool Equals(HealerStatus other)
        {
            return other != null && Level == other.Level && Label == other.Label && Message == other.Message;
        }

        public override bool Equals(object obj) => Equals(obj as HealerStatus);

        public override int GetHashCode() => HashCode.Combine(Level, Label, Message);
    }
}
