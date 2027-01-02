using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

internal sealed record MirrorPulseJournalDirectoryMoveMember(Guid MemberId, MirrorPulseLocalFileBinding Binding,
    string SourcePath, string TargetPath, bool IsDirectory, Guid OriginalItemId, string OriginalRemoteId,
    string? OriginalRevision, string? OriginalNativeRevision, Guid? PreviousIdentityAcceptance);

internal sealed record MirrorPulseJournalDirectoryMoveAdmission(Guid JournalOperationId, long JournalSequence,
    string OriginalJournalPayloadSha256, Guid LocalMoveOperationId, RootId RootId, InstanceId InstanceId,
    string RootKey, IReadOnlyList<MirrorPulseJournalDirectoryMoveMember> Members)
{
    // The original member versions remain the synchronization baselines.
    // Only a verified external rename can carry a later directory precondition.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? VerifiedSourceRevision { get; init; }
    internal string? ConditionalRevision => VerifiedSourceRevision ?? Root.OriginalRevision;
    internal MirrorPulseJournalDirectoryMoveMember Root => Members[0];
}

internal sealed record MirrorPulseDirectoryMoveTarget(Guid MemberId, Guid ItemId, string RemoteId, string? Revision);

internal sealed record MirrorPulseDirectoryMoveProjectionReadback(MirrorPulseDirectoryMoveTarget Target, DateTimeOffset ObservedAt);

internal sealed record MirrorPulseJournalDirectoryMove(MirrorPulseJournalDirectoryMoveAdmission Admission,
    MirrorPulseMutationRecord Mutation, IReadOnlyList<MirrorPulseDirectoryMoveTarget>? Targets,
    int ProjectedMemberCount, bool AcknowledgementStarted);
