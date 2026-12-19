namespace MirrorPulse.Core.Conflicts;

public enum MirrorPulseConflictAction
{
    KeepLocal,
    KeepRemote,
    KeepBoth,
    Retry,
    DeleteLocal,
    DeleteRemote,
    Defer,
}

public sealed record MirrorPulseConflictResolution(
    Guid ResolutionId,
    Guid ConflictId,
    MirrorPulseConflictAction Action,
    string? PreservedPath,
    DateTimeOffset AppliedAt);

/// <summary>Reports actual execution separately from acceptance of a conflict choice.</summary>
public sealed record MirrorPulseConflictCommandResult(Guid CommandId, Guid ConflictId, string State,
    string? PreservedPath = null, string? ErrorCode = null);
