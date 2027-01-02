namespace MirrorPulse.Core.Host;

/// <summary>The Host could not validate the existing local tree during resume.</summary>
public sealed class DeploymentResumeException(Exception innerException)
    : InvalidOperationException("The sync folder could not be verified during resume.", innerException);
