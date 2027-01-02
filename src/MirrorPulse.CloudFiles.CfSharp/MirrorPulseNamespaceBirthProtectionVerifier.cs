using System.Runtime.Versioning;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Records a separate native protection check of an originally observed born object.</summary>
/// <remarks>
/// The Host must retain its shared namespace actor and root/ancestor lifetime guards. Metadata
/// handles alone do not freeze names. This boundary neither changes ACLs nor converts files,
/// hydrates content, accepts uploads, releases reservations or declares a tree ready.
/// </remarks>
[SupportedOSPlatform("windows10.0.26100")]
public static partial class MirrorPulseNamespaceBirthProtectionVerifier
{
    public static Task<MirrorPulseNamespaceBirthProtection> RecordAsync(MirrorPulseProductCatalog catalog,
        Guid protectionId, Guid birthOperationId, CloudItem item, CloudDirectory parent,
        MirrorPulseRootRouter router, CancellationToken cancellationToken = default) =>
        RecordCoreAsync(catalog, protectionId, birthOperationId, item, parent, router, null, null, cancellationToken);

    internal static Task<MirrorPulseNamespaceBirthProtection> SettleObservedTransferAsync(MirrorPulseProductCatalog catalog,
        Guid protectionId, MirrorPulseNamespaceBirthIntent birth, MirrorPulseNamespaceBirthPlan plan, CloudItem item, CloudDirectory parent,
        MirrorPulseRootRouter router, CancellationToken token) =>
        RecordCoreAsync(catalog, protectionId, birth.OperationId, item, parent, router, (birth, plan), null, token);

    internal static Task<MirrorPulseNamespaceBirthProtection> SettleRemountedAsync(MirrorPulseProductCatalog catalog,
        Guid protectionId, MirrorPulseReleasedPublication publication, CloudItem item, CloudDirectory parent,
        MirrorPulseRootRouter router, CancellationToken token) =>
        RecordCoreAsync(catalog, protectionId, publication.Birth.OperationId, item, parent, router, null, publication, token);

    private static async Task<MirrorPulseNamespaceBirthProtection> RecordCoreAsync(MirrorPulseProductCatalog catalog,
        Guid protectionId, Guid birthOperationId, CloudItem item, CloudDirectory parent,
        MirrorPulseRootRouter router, (MirrorPulseNamespaceBirthIntent Birth, MirrorPulseNamespaceBirthPlan Plan)? transfer,
        MirrorPulseReleasedPublication? remount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(router);
        if (protectionId == Guid.Empty) throw new ArgumentException("A protection epoch ID is required.", nameof(protectionId));
        var birth = await catalog.ReadNamespaceBirthAsync(birthOperationId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The original birth admission is missing.");
        var original = await catalog.ReadNamespaceBirthObservationAsync(birthOperationId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The original native birth observation is missing.");
        var retainedParent = await ReadRetainedParentAsync(catalog, birth, cancellationToken).ConfigureAwait(false);
        using WindowsIdentity caller = WindowsIdentity.GetCurrent();
        if (transfer is { } target && (target.Birth != birth || birth.Origin != MirrorPulseNamespaceBirthOrigin.TransferTarget ||
            birth.TransferEntry?.Version is not (1 or 2) || !original.IsInSync || original.ItemId != target.Plan.ItemId ||
            original.RemoteId != target.Plan.RemoteId || original.RemoteRevision != target.Plan.RemoteRevision))
            throw new InvalidDataException("Startup protection settlement requires the exact observed transfer birth.");
        if (remount is not null)
        {
            await remount.RequireRetainedAsync(catalog, cancellationToken).ConfigureAwait(false);
            if (original.ItemId != remount.Plan.ItemId || original.RemoteId != remount.Plan.RemoteId ||
                original.RemoteRevision != remount.Plan.RemoteRevision || !original.IsInSync ||
                original.OwnerSid != remount.Retirement.Intent.OwnerSid)
                throw new InvalidDataException("Remount requires the observed original successor.");
        }
        if (caller.User?.Value != original.OwnerSid ||
            (transfer is null && remount is null && !new WindowsPrincipal(caller).IsInRole(new SecurityIdentifier(retainedParent.RoleSid))))
            throw new UnauthorizedAccessException("The current namespace role and original owner are required for protection verification.");
        await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, cancellationToken).ConfigureAwait(false);
        var before = await InspectRetainedParentAsync(birth, parent, retainedParent, parentLease, cancellationToken).ConfigureAwait(false);
        string expectedDacl = MirrorPulseWindowsNamespaceInheritance.CreateInheritedDacl(before.Dacl, birth.IsDirectory);
        await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, cancellationToken).ConfigureAwait(false);
        var facts = await lease.InspectAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await item.InspectAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.Exists || !snapshot.IsPlaceholder || snapshot.IsTombstone || snapshot.LocalBinding is not { } binding ||
            facts.LocalObject != original.LocalObject || facts.OwnerSid != original.OwnerSid ||
            facts.LocalObject != new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId) ||
            facts.RootId != birth.RootId || facts.RelativePath != birth.RelativePath || facts.IsDirectory != birth.IsDirectory ||
            (snapshot.Kind == CloudItemKind.Directory) != birth.IsDirectory || facts.LinkCount != 1 ||
            snapshot.ItemId != original.ItemId || snapshot.RemoteId != original.RemoteId ||
            (transfer is not null && snapshot.SynchronizationState != CloudSynchronizationState.InSync))
            throw new InvalidDataException("The actual born object does not retain its original identity.");
        if (!MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(expectedDacl, facts.Dacl) &&
            (birth.IsDirectory || birth.Origin != MirrorPulseNamespaceBirthOrigin.LocalDiscovery ||
                !MirrorPulseWindowsNamespaceInheritance.MatchesDiscoveredFile(expectedDacl, facts.Dacl)))
            throw new InvalidDataException("The born object does not inherit the retained parent's access entries.");
        RequireUnchangedParent(before, await parentLease.InspectAsync(cancellationToken).ConfigureAwait(false));
        var latest = await catalog.ReadLatestNamespaceBirthProtectionAsync(birthOperationId, cancellationToken).ConfigureAwait(false);
        if (latest?.ProtectionId == protectionId)
        {
            if (latest.ParentPermissionOperationId != retainedParent.PermissionOperationId || latest.BornParent != retainedParent.BornParent ||
                latest.RoleSid != retainedParent.RoleSid ||
                latest.Verification.LocalObject != facts.LocalObject || latest.Verification.OwnerSid != facts.OwnerSid ||
                latest.Verification.Dacl != facts.Dacl)
                throw new InvalidDataException("A changed parent or object cannot replace a retained protection epoch.");
            return latest;
        }
        return await catalog.RecordNamespaceBirthProtectionAsync(new(retainedParent.BornParent is null ? 1 : 2, protectionId, birthOperationId,
            latest?.ProtectionId, retainedParent.PermissionOperationId, retainedParent.RoleSid,
            new(facts.LocalObject, facts.OwnerSid, facts.Dacl, facts.ObservedAt), true, facts.LinkCount.Value)
        { BornParent = retainedParent.BornParent }, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<MirrorPulseNamespacePermissionObject> InspectRetainedParentAsync(MirrorPulseNamespaceBirthIntent birth,
        CloudDirectory parent, MirrorPulseNamespaceProtectionProof retainedParent, MirrorPulseWindowsNamespacePermissionLease parentLease, CancellationToken token)
    {
        var before = await parentLease.InspectAsync(token).ConfigureAwait(false);
        if (!before.IsDirectory || before.LocalObject != birth.ParentLocalObject || before.OwnerSid != retainedParent.OwnerSid ||
            before.LocalObject != retainedParent.Verification.LocalObject || before.RootId != retainedParent.RootId ||
            before.RelativePath != retainedParent.RelativePath || before.Dacl != retainedParent.Verification.Dacl || before.LinkCount != 1 ||
            !MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(retainedParent.ExpectedDacl, before.Dacl))
            throw new InvalidDataException("The actual direct parent does not retain its verified binding, owner and protection.");
        if (retainedParent.CurrentIdentity is not null || retainedParent.Observation is not null)
        {
            var parentSnapshot = await parent.InspectAsync(token).ConfigureAwait(false);
            if (!parentSnapshot.Exists || parentSnapshot.IsTombstone ||
                parentSnapshot.Kind != CloudItemKind.Directory || parentSnapshot.LocalBinding is not { } parentBinding ||
                before.LocalObject != new MirrorPulseLocalFileBinding(parentBinding.VolumeSerialNumber, parentBinding.SyncRootFileId, parentBinding.LocalFileId))
                throw new InvalidDataException("The retained direct parent lost its actual public native directory binding.");
            if (retainedParent.CurrentIdentity is { } identity)
                RequireRegisteredPublicIdentity(parentSnapshot, identity, retainedParent.Observation is not null);
            else if (retainedParent.Observation is { } parentObservation &&
                (!parentSnapshot.IsPlaceholder || parentSnapshot.ItemId != parentObservation.ItemId || parentSnapshot.RemoteId != parentObservation.RemoteId))
                throw new InvalidDataException("The born parent no longer retains its original public Cloud Files identity.");
        }
        return before;
    }

    internal static void RequireUnchangedParent(MirrorPulseNamespacePermissionObject before, MirrorPulseNamespacePermissionObject after)
    {
        if (after.LocalObject != before.LocalObject || after.OwnerSid != before.OwnerSid || after.Dacl != before.Dacl ||
            after.RootId != before.RootId || after.RelativePath != before.RelativePath || !after.IsDirectory || after.LinkCount != 1)
            throw new InvalidDataException("The protected parent changed during the native child verification.");
    }

    internal static async Task<MirrorPulseNamespaceProtectionProof> ReadRetainedParentAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceBirthIntent birth, CancellationToken token)
    {
        MirrorPulseNamespaceProtectionProof proof;
        if (birth.BornParent is { } bornParent)
        {
            proof = await MirrorPulseNamespaceProtectionProofReader.ReadBirthAsync(catalog, bornParent.BirthOperationId, token).ConfigureAwait(false);
            if (!proof.IsDirectory || proof.Verification.LocalObject != birth.ParentLocalObject)
                throw new InvalidDataException("The retained born parent is not the admitted native directory.");
        }
        else
            proof = await MirrorPulseNamespaceProtectionProofReader.ReadOriginalAsync(catalog, birth.ParentEvidenceId, token).ConfigureAwait(false);
        var registered = await catalog.ReadNamespaceMemberByBindingAsync(proof.Verification.LocalObject, token).ConfigureAwait(false);
        return registered is null ? proof :
            await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(catalog, registered, token).ConfigureAwait(false);
    }
}
