namespace MirrorPulse.Control.Contracts;

/// <summary>Shared user-facing explanations for the Host's stable conflict reason codes.</summary>
public static class ConflictChoiceText
{
    public static string Explain(string reason) => reason switch
    {
        "ConflictUploadRequired" => "This action needs an original upload from this device.",
        "ConflictOriginalUnavailable" => "MirrorPulse could not verify the original operation and file identity.",
        "ConflictRemoteEvidenceUnavailable" => "MirrorPulse could not verify the remote object for this choice.",
        "ConflictDirectoryUnsupported" => "This action is unavailable for directories.",
        "ConflictRemoteRevisionRequired" => "MirrorPulse needs a verified remote version for this choice.",
        "ConflictDeploymentUnavailable" => "This deployment is unavailable.",
        "ConflictNoLongerPending" => "This conflict is no longer pending.",
        "ConflictAlreadyOwned" => "Another choice is already being processed.",
        "ConflictRecoveryPending" => "The previous choice is still being verified. Its outcome remains pending.",
        "ConflictSnapshotChanged" => "This conflict changed. Open it again before choosing an action.",
        "ConflictDeletionConfirmationRequired" => "Open the current conflict and explicitly confirm the deletion.",
        "ConflictNotApplicable" => "MirrorPulse could not verify the requirements for this choice.",
        "DirectoryPreservedDecisionRequired" => "The directory archive is ready. The conflict still needs a choice.",
        _ => reason
    };

    public static IEnumerable<string> DescribeUnavailable(MirrorPulseControlConflict conflict)
    {
        if (conflict.BlockedActions is { Count: > 0 } blocked)
        {
            foreach (var group in blocked.GroupBy(item => item.Value, StringComparer.Ordinal))
                yield return $"Unavailable ({string.Join(", ", group.Select(item => item.Key))}). {Explain(group.Key)}";
        }
        else if (conflict.ActionBlockReason is { } reason)
            yield return Explain(reason);
    }
}
