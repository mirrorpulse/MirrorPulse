using System.Runtime.Versioning;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Registers a protected member only after fresh child and direct-parent native checks.</summary>
/// <remarks>
/// The caller retains the supplied shared namespace actor and root/ancestor lifetime guards. Metadata
/// handles alone do not freeze names. This boundary writes no ACL or content, performs no
/// conversion or source operation, and supplies no tree-readiness or upload acceptance proof.
/// First-location provenance remains immutable; relocation and retirement have separate lifecycles.
/// </remarks>
[SupportedOSPlatform("windows10.0.26100")]
public static class MirrorPulseNamespaceMemberRegistrar
{
    public static Task<MirrorPulseNamespaceMemberRegistration> RegisterAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceMemberRegistration member, CloudItem item, CloudDirectory? parent,
        MirrorPulseRootRouter router, MirrorPulseNamespaceActor namespaceActor, CancellationToken cancellationToken = default) =>
        RegisterCoreAsync(catalog, member, item, parent, router, namespaceActor, null, null, cancellationToken);

    internal static Task<MirrorPulseNamespaceMemberRegistration> RegisterObservedTransferAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceBirthIntent birth, MirrorPulseNamespaceBirthPlan plan, MirrorPulseNamespaceMemberRegistration member, CloudItem item,
        CloudDirectory parent, MirrorPulseRootRouter router, MirrorPulseNamespaceActor actor, CancellationToken token) =>
        RegisterCoreAsync(catalog, member, item, parent, router, actor, (birth, plan), null, token);

    internal static Task<MirrorPulseNamespaceMemberRegistration> RegisterRemountedAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseReleasedPublication publication, MirrorPulseNamespaceMemberRegistration member, CloudItem item, CloudDirectory parent,
        MirrorPulseRootRouter router, MirrorPulseNamespaceActor actor, CancellationToken token) =>
        RegisterCoreAsync(catalog, member, item, parent, router, actor, null, publication, token);

    private static async Task<MirrorPulseNamespaceMemberRegistration> RegisterCoreAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceMemberRegistration member, CloudItem item, CloudDirectory? parent,
        MirrorPulseRootRouter router, MirrorPulseNamespaceActor namespaceActor,
        (MirrorPulseNamespaceBirthIntent Birth, MirrorPulseNamespaceBirthPlan Plan)? transfer,
        MirrorPulseReleasedPublication? remount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(namespaceActor);
        cancellationToken.ThrowIfCancellationRequested();
        namespaceActor.AssertAccess();
        var replay = await catalog.ReadNamespaceMemberAsync(member.MemberId, cancellationToken).ConfigureAwait(false);
        if (replay is not null && replay != member)
            throw new InvalidOperationException("Native registration cannot replace immutable member provenance.");
        var proof = await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(catalog, member, cancellationToken).ConfigureAwait(false);
        if (replay is null && proof.ProtectionId != member.ProtectionId)
            throw new InvalidOperationException("New native registration requires the latest retained protection epoch.");
        if (transfer is { } target && (target.Birth.Origin != MirrorPulseNamespaceBirthOrigin.TransferTarget ||
            target.Birth.TransferEntry?.Version is not (1 or 2) || target.Birth.OperationId != member.MemberId ||
            member.Origin != MirrorPulseNamespaceMemberOrigin.ProtectedBirth || member.OriginId != member.MemberId ||
            member.ParentMemberId is null || member.RootId != target.Birth.RootId || member.RelativePath != target.Birth.RelativePath ||
            proof.Observation is not { IsInSync: true } observation || observation.ItemId != target.Plan.ItemId ||
            observation.RemoteId != target.Plan.RemoteId || observation.RemoteRevision != target.Plan.RemoteRevision))
            throw new InvalidDataException("Startup registration requires the exact observed transfer birth.");
        if (remount is not null)
        {
            await remount.RequireRetainedAsync(catalog, cancellationToken).ConfigureAwait(false);
            if (member.MemberId != remount.Birth.OperationId || member.Origin != MirrorPulseNamespaceMemberOrigin.ProtectedBirth ||
                member.OriginId != member.MemberId || member.ParentMemberId != remount.Retirement.Intent.ReleasedPlaceholder!.ParentMemberId ||
                member.RootId != remount.Birth.RootId || member.RelativePath != remount.Birth.RelativePath || member.IsDirectory ||
                proof.Observation is not { IsInSync: true } native || native.ItemId != remount.Plan.ItemId ||
                native.RemoteId != remount.Plan.RemoteId || native.RemoteRevision != remount.Plan.RemoteRevision)
                throw new InvalidDataException("Native registration requires its exact recovered online placeholder.");
        }
        RequireCaller(proof, requireRole: transfer is null && remount is null);
        if (member.ParentMemberId is { } parentId)
        {
            if (parent is null || item.Parent is null || !string.Equals(item.Parent.FullPath, parent.FullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Native registration requires the actual direct parent directory.");
            var parentMember = await catalog.ReadNamespaceMemberAsync(parentId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The direct parent has no retained member provenance.");
            var parentProof = await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(catalog, parentMember, cancellationToken).ConfigureAwait(false);
            RequireCaller(parentProof, requireRole: transfer is null && remount is null);
            if (!parentProof.IsDirectory || parentProof.RoleSid != proof.RoleSid)
                throw new InvalidDataException("The direct parent requires the same current namespace role.");
            await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, cancellationToken).ConfigureAwait(false);
            var before = await InspectAsync(catalog, parentMember, parentProof, parent, parentLease, cancellationToken).ConfigureAwait(false);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, cancellationToken).ConfigureAwait(false);
            _ = await InspectAsync(catalog, member, proof, item, lease, cancellationToken).ConfigureAwait(false);
            MirrorPulseNamespaceBirthProtectionVerifier.RequireUnchangedParent(before,
                await parentLease.InspectAsync(cancellationToken).ConfigureAwait(false));
            await RequireUnchangedProofAsync(catalog, parentMember, parentProof, cancellationToken).ConfigureAwait(false);
            await RequireUnchangedProofAsync(catalog, member, proof, cancellationToken).ConfigureAwait(false);
            namespaceActor.AssertAccess();
            return await catalog.RegisterNamespaceMemberAsync(member, cancellationToken).ConfigureAwait(false);
        }
        if (parent is not null || item.Parent is not null || !router.IsSyncRoot(item.FullPath))
            throw new InvalidDataException("Only the actual sync-root anchor can register without a direct parent.");
        await using var rootLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, cancellationToken).ConfigureAwait(false);
        _ = await InspectAsync(catalog, member, proof, item, rootLease, cancellationToken).ConfigureAwait(false);
        await RequireUnchangedProofAsync(catalog, member, proof, cancellationToken).ConfigureAwait(false);
        namespaceActor.AssertAccess();
        return await catalog.RegisterNamespaceMemberAsync(member, cancellationToken).ConfigureAwait(false);
    }

    private static void RequireCaller(MirrorPulseNamespaceProtectionProof proof, bool requireRole = true)
    {
        using WindowsIdentity caller = WindowsIdentity.GetCurrent();
        if (caller.User?.Value != proof.OwnerSid || requireRole && !new WindowsPrincipal(caller).IsInRole(new SecurityIdentifier(proof.RoleSid)))
            throw new UnauthorizedAccessException("Native member registration requires the original owner and current namespace role.");
    }

    // Audit committed locations and their current direct parents without replaying registration
    // against immutable first-parent facts. The permission coordinator revalidates
    // the entire admitted catalog inventory after these fresh native observations.
    internal static async Task InspectCurrentAuditAsync(MirrorPulseNamespaceCurrentTreeAuditAdmission admission,
        MirrorPulseNamespaceMemberProtectionSnapshot current, MirrorPulseNamespaceMemberProtectionSnapshot? currentParent,
        CloudItem item, CloudDirectory? parent, MirrorPulseRootRouter router, MirrorPulseNamespaceActor namespaceActor,
        CancellationToken token)
    {
        namespaceActor.AssertAccess();
        admission.RequireSnapshot(current);
        var proof = MirrorPulseNamespaceProtectionProofReader.FromSnapshot(current);
        RequireCaller(proof);
        if (current.Context.Location.ParentMemberId is { } parentId)
        {
            if (currentParent is null || parent is null || currentParent.Context.Member.MemberId != parentId ||
                !currentParent.Context.Member.IsDirectory || currentParent.Context.Protection.RoleSid != proof.RoleSid ||
                item.Parent is null || !string.Equals(item.Parent.FullPath, parent.FullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The current audit requires the actual committed direct parent.");
            admission.RequireSnapshot(currentParent);
            var parentProof = MirrorPulseNamespaceProtectionProofReader.FromSnapshot(currentParent); RequireCaller(parentProof);
            await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, token).ConfigureAwait(false);
            var before = await InspectAuditedSnapshotAsync(admission, currentParent, parentProof, parent, parentLease, token).ConfigureAwait(false);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, token).ConfigureAwait(false);
            _ = await InspectAuditedSnapshotAsync(admission, current, proof, item, lease, token).ConfigureAwait(false);
            MirrorPulseNamespaceBirthProtectionVerifier.RequireUnchangedParent(before, await parentLease.InspectAsync(token).ConfigureAwait(false));
        }
        else
        {
            if (currentParent is not null || parent is not null || !router.IsSyncRoot(item.FullPath))
                throw new InvalidDataException("Only the actual sync-root anchor has no current parent.");
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, token).ConfigureAwait(false);
            _ = await InspectAuditedSnapshotAsync(admission, current, proof, item, lease, token).ConfigureAwait(false);
        }
        admission.RequireActive();
        namespaceActor.AssertAccess();
    }

    // Directory publication and other standalone callers retain their individual catalog rechecks.
    internal static async Task InspectCurrentAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceMemberProtectionSnapshot current, MirrorPulseNamespaceMemberProtectionSnapshot? currentParent,
        CloudItem item, CloudDirectory? parent, MirrorPulseRootRouter router, MirrorPulseNamespaceActor namespaceActor,
        CancellationToken token)
    {
        namespaceActor.AssertAccess();
        var proof = MirrorPulseNamespaceProtectionProofReader.FromSnapshot(current);
        RequireCaller(proof);
        if (current != await catalog.ReadNamespaceMemberProtectionSnapshotAsync(current.Context.Member.MemberId, token).ConfigureAwait(false))
            throw new InvalidDataException("The current audit lost its coherent member snapshot.");
        if (current.Context.Location.ParentMemberId is { } parentId)
        {
            if (currentParent is null || parent is null || currentParent.Context.Member.MemberId != parentId ||
                !currentParent.Context.Member.IsDirectory || currentParent.Context.Protection.RoleSid != proof.RoleSid ||
                item.Parent is null || !string.Equals(item.Parent.FullPath, parent.FullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The current audit requires the actual committed direct parent.");
            var parentProof = MirrorPulseNamespaceProtectionProofReader.FromSnapshot(currentParent); RequireCaller(parentProof);
            await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, token).ConfigureAwait(false);
            var before = await InspectAsync(catalog, currentParent.Context.Member, parentProof, parent, parentLease, token).ConfigureAwait(false);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, token).ConfigureAwait(false);
            _ = await InspectAsync(catalog, current.Context.Member, proof, item, lease, token).ConfigureAwait(false);
            MirrorPulseNamespaceBirthProtectionVerifier.RequireUnchangedParent(before, await parentLease.InspectAsync(token).ConfigureAwait(false));
            await RequireUnchangedProofAsync(catalog, currentParent.Context.Member, parentProof, token).ConfigureAwait(false);
        }
        else
        {
            if (currentParent is not null || parent is not null || !router.IsSyncRoot(item.FullPath))
                throw new InvalidDataException("Only the actual sync-root anchor has no current parent.");
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, token).ConfigureAwait(false);
            _ = await InspectAsync(catalog, current.Context.Member, proof, item, lease, token).ConfigureAwait(false);
        }
        await RequireUnchangedProofAsync(catalog, current.Context.Member, proof, token).ConfigureAwait(false);
        namespaceActor.AssertAccess();
    }

    private static async Task<MirrorPulseNamespacePermissionObject> InspectAuditedSnapshotAsync(
        MirrorPulseNamespaceCurrentTreeAuditAdmission admission, MirrorPulseNamespaceMemberProtectionSnapshot current,
        MirrorPulseNamespaceProtectionProof proof, CloudItem item, MirrorPulseWindowsNamespacePermissionLease lease, CancellationToken token)
    {
        admission.RequireSnapshot(current);
        var facts = await lease.InspectAsync(token).ConfigureAwait(false);
        var snapshot = await item.InspectAsync(token).ConfigureAwait(false);
        RequireNativeMemberFacts(current.Context.Member, proof, current.Context.Location.RelativePath, facts, snapshot);
        // A truncating save can remove the placeholder from the original file.
        // Reject this audit. Only a drained reactivation may try protected recovery.
        if (current.Context.Member.Origin == MirrorPulseNamespaceMemberOrigin.ProtectedBirth &&
            snapshot.Kind == CloudItemKind.File && !snapshot.IsPlaceholder && snapshot.PlaceholderIdentity.IsEmpty &&
            snapshot.Attributes is { } attributes && !attributes.HasFlag(FileAttributes.ReparsePoint) &&
            CanRecoverOrdinaryIdentity(current.Identity, snapshot.ItemId, snapshot.RemoteId))
            throw new InvalidDataException("The bound file requires protected identity recovery.", new OrdinaryFileRecoveryRequired());
        MirrorPulseNamespaceBirthProtectionVerifier.RequireRegisteredPublicIdentity(snapshot, current.Identity,
            current.Context.Member.Origin == MirrorPulseNamespaceMemberOrigin.ProtectedBirth);
        admission.RequireActive();
        return facts;
    }

    internal sealed class OrdinaryFileRecoveryRequired : Exception;

    internal static bool CanRecoverOrdinaryIdentity(MirrorPulseNamespaceMemberIdentity identity, Guid? item, string? remote) =>
        identity.ItemId is { } retained && retained != Guid.Empty && !string.IsNullOrWhiteSpace(identity.RemoteId) &&
        ((item is null && remote is null) || (item == retained && remote == identity.RemoteId));

    private static async Task<MirrorPulseNamespacePermissionObject> InspectAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceMemberRegistration member, MirrorPulseNamespaceProtectionProof proof, CloudItem item,
        MirrorPulseWindowsNamespacePermissionLease lease, CancellationToken token)
    {
        var facts = await lease.InspectAsync(token).ConfigureAwait(false);
        var snapshot = await item.InspectAsync(token).ConfigureAwait(false);
        var registered = await catalog.ReadNamespaceMemberAsync(member.MemberId, token).ConfigureAwait(false);
        if (registered is not null && registered != member)
            throw new InvalidDataException("Native registration lost its immutable member provenance.");
        string path = registered is null ? member.RelativePath :
            (await catalog.ReadNamespaceMemberLocationAsync(member.MemberId, token).ConfigureAwait(false)).RelativePath;
        RequireNativeMemberFacts(member, proof, path, facts, snapshot);
        if (proof.CurrentIdentity is { } identity)
            MirrorPulseNamespaceBirthProtectionVerifier.RequireRegisteredPublicIdentity(snapshot, identity,
                member.Origin == MirrorPulseNamespaceMemberOrigin.ProtectedBirth);
        else if (proof.Observation is { } observation)
        {
            if (!snapshot.IsPlaceholder || snapshot.ItemId != observation.ItemId || snapshot.RemoteId != observation.RemoteId)
                throw new InvalidDataException("The born member lost its original public Cloud Files identity.");
        }
        else
        {
            var originalIdentity = await catalog.ReadNamespacePermissionLocalIdentityAsync(member.OriginId, token).ConfigureAwait(false);
            if (!member.IsDirectory && originalIdentity is null)
                throw new InvalidDataException("The original file member has no retained pre-conversion public identity.");
            if (originalIdentity is not null && (!snapshot.IsPlaceholder || snapshot.ItemId != originalIdentity.ItemId || snapshot.RemoteId != originalIdentity.RemoteId))
                throw new InvalidDataException("The original member lost its retained public Cloud Files identity.");
        }
        return facts;
    }

    private static void RequireNativeMemberFacts(MirrorPulseNamespaceMemberRegistration member,
        MirrorPulseNamespaceProtectionProof proof, string path, MirrorPulseNamespacePermissionObject facts, CloudItemSnapshot snapshot)
    {
        if (!snapshot.Exists || snapshot.IsTombstone || snapshot.LocalBinding is not { } binding ||
            facts.LocalObject != new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId) ||
            facts.LocalObject != member.LocalObject || facts.LocalObject != proof.Verification.LocalObject ||
            facts.OwnerSid != member.OwnerSid || facts.OwnerSid != proof.OwnerSid || facts.OwnerSid != proof.Verification.OwnerSid ||
            facts.RootId != member.RootId || facts.RootId != proof.RootId || facts.RelativePath != path || facts.RelativePath != proof.RelativePath ||
            facts.IsDirectory != member.IsDirectory || facts.IsDirectory != proof.IsDirectory ||
            (snapshot.Kind == CloudItemKind.Directory) != member.IsDirectory || facts.LinkCount != 1 || facts.Dacl != proof.Verification.Dacl ||
            !MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(proof.ExpectedDacl, facts.Dacl))
            throw new InvalidDataException("Native member registration requires the original object and its exact current protected location and descriptor.");
    }

    private static async Task RequireUnchangedProofAsync(MirrorPulseProductCatalog catalog,
        MirrorPulseNamespaceMemberRegistration member, MirrorPulseNamespaceProtectionProof before, CancellationToken token)
    {
        var after = await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(catalog, member, token).ConfigureAwait(false);
        if (after != before) throw new InvalidOperationException("Protection changed during native member registration.");
    }
}
