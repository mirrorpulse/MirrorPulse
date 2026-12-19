using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.Conflicts;

/// <summary>
/// Checks whether a rejected upload can enter protected KeepRemote execution.
/// </summary>
public static class MirrorPulseConflictKeepRemote
{
    /// <summary>Checks the original effect shape shared by protected admission and the durable file start.</summary>
    /// <remarks>The caller still needs the exact selected conflict, private copies, journal and native protection.</remarks>
    public static bool SupportsProtectedFileEffect(MirrorPulseJournalCoalescingPlan plan, MirrorPulseMutationIntent? rejected) =>
        rejected is { IsDirectory: false } && (rejected.Kind switch
        {
            MirrorPulseWorkerChangeKind.ContentUpdate => true,
            MirrorPulseWorkerChangeKind.Create => plan.Effect == MirrorPulseCoalescedEffect.CreateFile && rejected.ExpectedRevision is null,
            MirrorPulseWorkerChangeKind.Move => plan.Effect is MirrorPulseCoalescedEffect.MoveFile or MirrorPulseCoalescedEffect.MoveAndUpdateFile &&
                !string.IsNullOrEmpty(rejected.ExpectedRevision) && rejected.PreviousRelativePath == plan.OriginalPath &&
                rejected.RelativePath == plan.FinalPath && plan.OriginalPath != plan.FinalPath,
            _ => false,
        });
}
