namespace MirrorPulse.Core.Host;

public enum DeploymentRemovalBlock { DedicatedEdition, NotPaused, JournalUnavailable, Reconciliation, LocalChanges, RemoteBatch, Recovery, Conflict }

public sealed class DeploymentRemovalException(DeploymentRemovalBlock reason) : InvalidOperationException(reason switch
{
    DeploymentRemovalBlock.DedicatedEdition => "This edition requires its dedicated deployment.",
    DeploymentRemovalBlock.NotPaused => "Pause this single-root deployment before removing it.",
    DeploymentRemovalBlock.JournalUnavailable => "The deployment journal is unavailable.",
    DeploymentRemovalBlock.Reconciliation => "Resume and finish reconciliation before removing this deployment.",
    DeploymentRemovalBlock.LocalChanges => "Resume and finish pending local changes before removing this deployment.",
    DeploymentRemovalBlock.RemoteBatch => "Resume and finish the pending remote batch before removing this deployment.",
    DeploymentRemovalBlock.Recovery => "Finish namespace recovery before removing this deployment.",
    _ => "Resolve pending conflicts before removing this deployment.",
});
