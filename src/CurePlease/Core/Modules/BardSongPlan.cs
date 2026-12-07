using System;
using System.Collections.Generic;

namespace CurePlease.Core.Modules
{
    public enum BardPlanKind
    {
        FreshRebuild,
        FullMaintenance,
        TargetedRefresh,
        SingleMemberRecovery,
        PianissimoOverride,
    }

    public enum BardPlanActionKind
    {
        JobAbility,
        AoESong,
        PianissimoSong,
        DummyAoE,
        DummyPianissimo,
    }

    public enum BardInstrumentRole
    {
        Any,
        Potency,
        ExtraSlot,
        Marsyas,
        LoughnashadeII,
        LoughnashadeIII,
    }

    public enum BardSlotSource
    {
        Unknown,
        Base,
        Instrument,
        Clarion,
    }

    public enum BardExecutionPhase
    {
        IdleReconcile,
        BuildPlan,
        OfferAction,
        AwaitDispatch,
        AwaitExecutionResult,
        WaitForAbility,
        VerifyStep,
        Complete,
        Retry,
        Degraded,
        Cancelled,
    }

    public sealed class BardSimulatedSong
    {
        public string SongName { get; set; }
        public int Family { get; set; }
        public double RelativeRemaining { get; set; }
        public BardSlotSource SlotSource { get; set; }

        public BardSimulatedSong Clone()
        {
            return new BardSimulatedSong
            {
                SongName = SongName,
                Family = Family,
                RelativeRemaining = RelativeRemaining,
                SlotSource = SlotSource,
            };
        }
    }

    public sealed class BardSimulatedRecipientState
    {
        public IReadOnlyList<BardSimulatedSong> Songs { get; set; } = Array.Empty<BardSimulatedSong>();
        public BardSimulatedSong RemovedSong { get; set; }
        public bool AddedSong { get; set; }
        public bool RefreshedSong { get; set; }

        public BardSimulatedRecipientState Clone()
        {
            var songs = new List<BardSimulatedSong>();
            foreach (BardSimulatedSong song in Songs)
            {
                songs.Add(song.Clone());
            }

            return new BardSimulatedRecipientState { Songs = songs };
        }
    }

    public sealed class BardPlanStepDefinition
    {
        public int StepId { get; set; }
        public BardPlanActionKind ActionKind { get; set; }
        public string ActionName { get; set; }
        public string TargetName { get; set; } = "<me>";
        public uint TargetId { get; set; }
        public BardInstrumentRole InstrumentRole { get; set; }
        public IReadOnlyList<string> RequiredJaBuffs { get; set; } = Array.Empty<string>();
        public BardSimulatedRecipientState SimulatedNextState { get; set; }

        public bool IsJobAbility => ActionKind == BardPlanActionKind.JobAbility;
        public bool IsDummy => ActionKind == BardPlanActionKind.DummyAoE || ActionKind == BardPlanActionKind.DummyPianissimo;
        public bool IsPianissimo => ActionKind == BardPlanActionKind.PianissimoSong || ActionKind == BardPlanActionKind.DummyPianissimo;
    }

    public sealed class BardSongPlanDefinition
    {
        public Guid PlanId { get; set; }
        public BardPlanKind Kind { get; set; }
        public DateTime CreatedUtc { get; set; }
        public IReadOnlyList<string> DesiredAoESongs { get; set; } = Array.Empty<string>();
        public int? AoETargetSlotCount { get; set; }
        public IReadOnlyList<BardPlanStepDefinition> Steps { get; set; } = Array.Empty<BardPlanStepDefinition>();
        public BardSongPlanDefinition ContinuationPlan { get; set; }
    }

    public sealed class BardSongPlanExecution
    {
        public BardSongPlanExecution(BardSongPlanDefinition definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            Phase = BardExecutionPhase.BuildPlan;
        }

        public BardSongPlanDefinition Definition { get; }
        public int CurrentStepIndex { get; set; }
        public BardExecutionPhase Phase { get; set; }
        public Guid ActiveAttemptId { get; set; }
        public ActionCandidate OfferedCandidate { get; set; }
        public CastResult ExecutionResult { get; set; }
        public int RetryCount { get; set; }
        public DateTime NextEligibleUtc { get; set; }
        public DateTime WaitStartedUtc { get; set; }
        public string PrepIntentHeld { get; set; }
        public string InvalidationReason { get; set; }
        public string BardSettingsJson { get; set; }

        public BardPlanStepDefinition CurrentStep =>
            CurrentStepIndex >= 0 && CurrentStepIndex < Definition.Steps.Count
                ? Definition.Steps[CurrentStepIndex]
                : null;
    }

    public sealed class BardPlanBuildResult
    {
        public BardSongPlanDefinition Plan { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public bool Succeeded => Plan != null && Errors.Count == 0;
    }
}
