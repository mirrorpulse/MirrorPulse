namespace MirrorPulse.Core.Host;

public enum RegistrationStage
{
    CheckStatus, Preview, Recall, Drain, CheckWork, CheckJournal, CheckRoot, CheckInventory,
    CheckMembership, CheckRevision, CheckRemote, CheckResident, Commit, StopRuntime, Unregister,
    VerifyOrdinaryFiles, StartWorkers, CheckOriginals, Register, Project, VerifyProjection,
    StartProjection, InspectRetainedTree, ConvertDirectory, ConfirmFile, ReadBackMember,
    FileBusy, FileIdentityChanged, FileContentChanged, FileUnavailable, FileProjectionFailed, FileProofIncomplete, RestoreOnline, CompleteDirectories
}

/// <summary>Only a bounded maintenance stage crosses the control boundary.</summary>
public sealed class RegistrationMaintenanceException(RegistrationStage stage, Exception cause)
    : Exception("Registration maintenance stopped. Check the current registration and pending changes before retrying.", cause)
{
    public RegistrationStage Stage { get; } = stage;
}
