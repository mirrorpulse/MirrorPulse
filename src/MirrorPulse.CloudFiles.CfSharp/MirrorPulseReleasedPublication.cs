using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Authorizes readback of one existing native creation receipt during suspended remount.</summary>
internal sealed record MirrorPulseReleasedPublication(MirrorPulseNamespaceRetirement Retirement,
    MirrorPulseNamespaceBirthIntent Birth, MirrorPulseNamespaceBirthPlan Plan)
{
    internal async Task RequireRetainedAsync(MirrorPulseProductCatalog catalog, CancellationToken token)
    {
        var release = Retirement.Intent.ReleasedPlaceholder;
        if (release is null || Retirement.Phase != MirrorPulseNamespaceRetirementPhase.Completed ||
            Birth.OperationId != release.PublicationId || Birth.IsDirectory ||
            Birth.Origin != MirrorPulseNamespaceBirthOrigin.RemotePopulation ||
            Birth.RootId != Retirement.Intent.RootId || Birth.RelativePath != Retirement.Intent.RelativePath ||
            Plan.OperationId != Birth.OperationId || Plan.RemoteRevision != release.OriginalRevision ||
            Plan.ItemId == release.OriginalItemId || Plan.RemoteId == release.OriginalRemoteId ||
            await catalog.ReadNamespaceRetirementAsync(Retirement.OperationId, token).ConfigureAwait(false) != Retirement ||
            await catalog.ReadNamespaceBirthAsync(Birth.OperationId, token).ConfigureAwait(false) != Birth ||
            await catalog.ReadNamespaceBirthPlanAsync(Birth.OperationId, token).ConfigureAwait(false) != Plan ||
            await catalog.ReadNamespaceBirthStartAsync(Birth.OperationId, token).ConfigureAwait(false) is not { Version: 2 })
            throw new InvalidDataException("The remount publication lost its original release, birth or creation intent.");
    }
}
