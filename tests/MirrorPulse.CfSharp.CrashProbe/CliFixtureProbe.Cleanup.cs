using System.Security.AccessControl;
using System.Security.Principal;
using CfSharp;
using CfSharp.Storage.Sqlite;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.CfSharp.CrashProbe;

public sealed record CliFixtureCleanupResult(int SchemaVersion, bool ExclusiveCatalogOwner,
    int ValidatedObjects, int RestoredObjects, bool ProtectedNamespace = true, bool CloudRootUnregistered = false);

public static partial class CliFixtureProbe
{
    private sealed record CleanupBoundFile(string RelativePath, MirrorPulseLocalFileBinding LocalObject);

    // This entry point is available only in the test probe. RunAsync has already
    // validated the exact temporary GUID directory and its bounded fixture marker.
    // No arbitrary path or recursive ACL operation is accepted.
    private static async Task<CliFixtureCleanupResult> CleanupPermissionsAsync(string root, CliFixtureMarker marker)
    {
        string stage = "CatalogOwnership";
        try { return await CleanupPermissionsCoreAsync(root, marker, value => stage = value); }
        catch (Exception failure) { failure.Data["CliFixtureCleanupStage"] = stage; throw; }
    }

    private static async Task<CliFixtureCleanupResult> CleanupPermissionsCoreAsync(string root, CliFixtureMarker marker, Action<string> setStage)
    {
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        foreach (string path in new[] { paths.DataRootPath, Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!, paths.ProductCatalogDatabasePath })
            if (!Path.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Fixture cleanup requires an existing, unredirected product catalog.");
        // This is the same exclusive owner lease as the Host. Never relax a live
        // Host's ACLs, even if its control pipe has already stopped responding.
        await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
        var topology = await catalog.ReadAdapterTopologyAsync();
        setStage("RouteValidation");
        bool anchorOnly = IsAnchorOnlyCleanup(marker);
        CleanupRootLabelRoute? renamedRoot = null;
        CleanupBoundFile? movedFile = null;
        CleanupBoundFile? replacementFile = null;
        RootRegistration[] roots;
        if (anchorOnly)
        {
            if (topology.Instances.Count != 0 || topology.Roots.Count != 0)
                throw new InvalidDataException("Anchor-only cleanup cannot include a configured Adapter namespace.");
            roots = [];
        }
        else
        {
            InstanceId instance = InstanceId.Parse(marker.InstanceId);
            var registration = topology.Roots.Single(candidate => candidate.RootId == RootId.Parse(marker.RootId));
            if (topology.Instances.Count != 1 || topology.Roots.Count != 1 || topology.Instances[0].InstanceId != instance ||
                registration.InstanceId != instance || registration.UniquenessKey != marker.RootKey)
                throw new InvalidDataException("Fixture cleanup requires the exact synthetic route.");
            if (registration.DirectoryName != marker.DirectoryName)
                renamedRoot = await AuthenticateRenamedCleanupRootAsync(catalog, marker, registration);
            if (marker.ControlledMoveOperationId is { } operation)
            {
                if (renamedRoot is not null) throw new InvalidDataException("The controlled file fixture cannot also own a root Label change.");
                setStage("ControlledMoveValidation");
                movedFile = await AuthenticateCleanupMovedFileAsync(catalog, registration, operation, marker.IntermediateMoveOperationId);
            }
            if (marker.ControlledReplacementOperationId is { } replacementId)
            {
                if (marker.ControlledMoveOperationId is not null)
                    throw new InvalidDataException("The replacement fixture cannot also own a controlled file move.");
                setStage("ControlledReplacementValidation");
                replacementFile = await AuthenticateCleanupReplacementAsync(catalog, marker, registration, replacementId);
            }
            roots = [registration];
        }
        var allowed = new Dictionary<string, bool>(StringComparer.Ordinal) { [""] = true };
        if (!anchorOnly)
        {
            string name = renamedRoot?.DirectoryName ?? marker.DirectoryName;
            allowed.Add(name, true);
            if (roots.Single().AdapterId.ToString() == "com.mirrorpulse.adapter.webdav")
            {
                allowed.Add(name + "/fixture.txt", false);
                allowed.Add(name + "/cli-roundtrip.txt", false);
            }
            else
            {
                allowed.Add(name + "/nested", true);
                allowed.Add(name + "/nested/fixture.txt", false); allowed.Add(name + "/nested/fixture.bin", false);
                allowed.Add(movedFile?.RelativePath ?? name + "/cli-roundtrip.txt", false); allowed.Add(name + "/queued-upload.txt", false);
            }
        }
        if (replacementFile is not null) allowed.Add(replacementFile.RelativePath, false);
        return await CleanupAuthenticatedInventoryAsync(root, paths, catalog, roots, allowed, setStage, renamedRoot, replacementFile ?? movedFile);
    }

    private static async Task<CleanupBoundFile?> AuthenticateCleanupMovedFileAsync(MirrorPulseProductCatalog catalog,
        RootRegistration root, Guid operationId, Guid? intermediateOperationId)
    {
        string source = root.DirectoryName + "/cli-roundtrip.txt", target = root.DirectoryName + "/cli-roundtrip-moved.txt";
        MirrorPulseNamespaceMemberMoveIntent? first = null;
        if (intermediateOperationId is { } intermediate)
        {
            string intermediatePath = root.DirectoryName + "/cli-roundtrip-intermediate.txt";
            first = await ReadCompletedMoveAsync(intermediate, source, intermediatePath);
            if (first is null)
            {
                if (await catalog.ReadNamespaceMemberMoveAsync(operationId) is not null)
                    throw new InvalidDataException("The final fixture move has no completed intermediate move.");
                return null;
            }
            source = intermediatePath;
        }
        var final = await ReadCompletedMoveAsync(operationId, source, target);
        if (first is not null && final is not null &&
            ((final.SourcePositionOperationId ?? final.PreviousMoveOperationId) != first.OperationId ||
             final.MemberId != first.MemberId || final.ItemId != first.ItemId || final.LocalObject != first.LocalObject ||
             final.Source.ParentMemberId != first.Target.ParentMemberId))
            throw new InvalidDataException("The completed fixture moves do not form one native file lineage.");
        if ((final ?? first) is not { } current) return null;
        var member = await catalog.ReadNamespaceMemberByBindingAsync(current.LocalObject);
        var location = await catalog.ReadNamespaceMemberLocationAsync(current.MemberId);
        if (member is not { IsDirectory: false } || member.MemberId != current.MemberId || member.RootId != root.RootId ||
            location.RelativePath != current.Target.RelativePath || location.ParentMemberId != current.Target.ParentMemberId ||
            location.CurrentPositionOperationId != current.OperationId)
            throw new InvalidDataException("The moved fixture file lost its exact current placement or original native binding.");
        return new(current.Target.RelativePath, current.LocalObject);

        async Task<MirrorPulseNamespaceMemberMoveIntent?> ReadCompletedMoveAsync(Guid id, string from, string to)
        {
            var move = await catalog.ReadNamespaceMemberMoveAsync(id);
            if (move is null) return null;
            if (move is not { Version: 1, RemoteEntry: null, DirectoryMoveEvidence: null } || move.RootId != root.RootId ||
                move.Source.RelativePath != from || move.Target.RelativePath != to || move.Source.ParentMemberId != move.Target.ParentMemberId)
                throw new InvalidDataException("Fixture cleanup requires the exact original controlled file Move.");
            var completed = await catalog.ReadNamespaceMemberMoveCompletionAsync(id);
            if (completed is null) return null;
            if (completed.IsDirectory || completed.ItemId != move.ItemId || completed.RelativePath != to ||
                completed.Child.LocalObject != move.LocalObject || completed.Child.OwnerSid != move.OwnerSid)
                throw new InvalidDataException("The fixture Move completion lost its original file binding.");
            return move;
        }
    }

    private static async Task<CleanupBoundFile> AuthenticateCleanupReplacementAsync(MirrorPulseProductCatalog catalog,
        CliFixtureMarker marker, RootRegistration root, Guid operationId)
    {
        const string fileName = "cli-active-replacement.bin";
        var execution = await catalog.ReadNamespaceReplacementExecutionAsync(operationId);
        var completion = await catalog.ReadNamespaceReplacementCompletionAsync(operationId);
        if (execution is null || execution.Intent.RootId != root.RootId ||
            execution.Intent.Original.Context.Location.RelativePath != marker.DirectoryName + "/" + fileName ||
            completion is not { IsPlaceholder: true, LinkCount: 1 } || completion.MemberId != execution.Intent.MemberId)
            throw new InvalidDataException("Fixture cleanup requires the completed original active replacement.");
        var original = execution.Intent.Original.Context.Member;
        var member = await catalog.ReadNamespaceMemberAsync(original.MemberId);
        if (member is not { IsDirectory: false } || member.RootId != root.RootId ||
            member.LocalObject != original.LocalObject || completion.Child.LocalObject != original.LocalObject)
            throw new InvalidDataException("The replacement fixture member no longer owns the original binding.");
        var location = await catalog.ReadNamespaceMemberLocationAsync(member.MemberId);
        if (location.RelativePath != root.DirectoryName + "/" + fileName)
            throw new InvalidDataException("The replacement fixture member lost its authenticated current path.");
        return new(location.RelativePath, member.LocalObject);
    }

    private static async Task<CliFixtureCleanupResult> CleanupAuthenticatedInventoryAsync(string root,
        MirrorPulseStoragePaths paths, MirrorPulseProductCatalog catalog, IReadOnlyList<RootRegistration> roots,
        IReadOnlyDictionary<string, bool> allowed, Action<string> setStage, CleanupRootLabelRoute? renamedRoot = null,
        CleanupBoundFile? requiredFile = null)
    {
        // An unprotected fixture requires no permission restoration.
        // Every MP ACL write is preceded by a permission intent or birth intent.
        // With neither present, do not acquire a protected-object lease or rewrite
        // ordinary ACLs. The harness still validates its exact GUID deletion target.
        if ((await catalog.ReadNamespacePermissionChangesAsync()).Count == 0 &&
            (await catalog.BeginNamespaceBirthRecoveryScanAsync()).ThroughSequence == 0)
            return new(1, true, 0, 0, ProtectedNamespace: false);
        setStage("InspectionStore");
        string inspection = Path.Combine(root, "inspection");
        if (Path.Exists(inspection) && (File.GetAttributes(inspection) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The fixture inspection directory was redirected.");
        Directory.CreateDirectory(inspection);
        string database = Path.Combine(inspection, "cfsharp.db");
        if (Path.Exists(database) && (File.GetAttributes(database) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The fixture inspection database was redirected.");
        setStage("SdkConstruction");
        CliFixtureCleanupResult result;
        await using (var fileSystem = CloudFileSystem.CreateBuilder(paths.SyncRootPath)
            .WithStateStore(new SqliteCloudStateStoreFactory(database)).Build())
        {
            setStage("SdkStart");
            await fileSystem.StartAsync();
            var router = new MirrorPulseRootRouter(paths.SyncRootPath, roots);
            using var user = WindowsIdentity.GetCurrent();
            string owner = user.User?.Value ?? throw new InvalidOperationException("Fixture cleanup requires a Windows user.");
            var leases = new List<MirrorPulseWindowsNamespacePermissionLease>();
            var observed = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<CloudItem>(); pending.Enqueue(fileSystem.Root);
            bool restored = false;
            try
            {
                while (pending.TryDequeue(out var item))
                {
                    setStage("InventoryValidation");
                    string relative = item.RelativePath.Replace('\\', '/');
                    if (!allowed.TryGetValue(relative, out bool directory) || directory != (item.Kind == CloudItemKind.Directory) || !observed.Add(relative))
                        throw new InvalidDataException("An unexpected namespace entry prevents fixture cleanup.");
                    setStage("PermissionLease");
                    var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenAsync(item, router);
                    leases.Add(lease);
                    var facts = await lease.InspectAsync(CancellationToken.None);
                    if (facts.OwnerSid != owner || facts.LinkCount != 1)
                        throw new InvalidDataException("Fixture cleanup cannot change a foreign or aliased object.");
                    if (renamedRoot is not null && relative == renamedRoot.DirectoryName && facts.LocalObject != renamedRoot.LocalObject)
                        throw new InvalidDataException("The renamed fixture root no longer has its authenticated original binding.");
                    if (requiredFile is not null && relative == requiredFile.RelativePath && facts.LocalObject != requiredFile.LocalObject)
                        throw new InvalidDataException("The expected fixture file lost its original native binding.");
                    // Public inspection and retained object/ancestor handles reject foreign
                    // reparse points without following a directory link or reading content.
                    setStage("ChildInventoryValidation");
                    if (item is CloudDirectory folder)
                        await foreach (var child in folder.EnumerateLocalChildrenAsync())
                        {
                            if (!allowed.ContainsKey(child.RelativePath.Replace('\\', '/')) || pending.Count + observed.Count >= allowed.Count)
                                throw new InvalidDataException("An unexpected namespace entry prevents fixture cleanup.");
                            pending.Enqueue(child);
                        }
                }
                if (requiredFile is not null && !observed.Contains(requiredFile.RelativePath))
                    throw new InvalidDataException("The authenticated fixture file is missing.");
                // Complete validation precedes the first ACL write. Children are restored
                // before their parents; all names remain retained until writes finish.
                for (int index = leases.Count - 1; index >= 0; index--)
                {
                    setStage("PermissionRestoration");
                    var facts = await leases[index].InspectAsync(CancellationToken.None);
                    if (facts.OwnerSid != owner || facts.LinkCount != 1)
                        throw new InvalidDataException("A fixture object changed before permission cleanup.");
                    if (renamedRoot is not null && facts.RelativePath == renamedRoot.DirectoryName && facts.LocalObject != renamedRoot.LocalObject)
                        throw new InvalidDataException("The renamed fixture root changed before permission cleanup.");
                    if (requiredFile is not null && facts.RelativePath == requiredFile.RelativePath && facts.LocalObject != requiredFile.LocalObject)
                        throw new InvalidDataException("The authenticated fixture file changed before permission cleanup.");
                    string access = CreateCleanupAccessDescriptor(new SecurityIdentifier(owner), facts.IsDirectory);
                    await leases[index].ApplyDaclAsync(access, CancellationToken.None);
                }
                result = new(1, true, observed.Count, leases.Count);
                restored = true;
            }
            finally
            {
                if (restored) setStage("PermissionLeaseDisposal");
                for (int index = leases.Count - 1; index >= 0; index--) await leases[index].DisposeAsync();
            }
            setStage("SdkDisposal");
        }
        // The synthetic root has been fully authenticated and its ACLs restored.
        // Unregistration requires a disconnected provider and must precede ordinary
        // recursive fixture deletion, which can otherwise request offline population.
        setStage("CloudRootUnregistration");
        new CfSharpMirrorPulseCloudRootRegistry().Unregister(paths.SyncRootPath);
        return result with { CloudRootUnregistered = true };
    }

    public static string CreateCleanupAccessDescriptor(SecurityIdentifier owner, bool isDirectory) =>
        new RawSecurityDescriptor(isDirectory ? "D:P(A;OICI;FA;;;" + owner.Value + ")" : "D:P(A;;FA;;;" + owner.Value + ")")
            .GetSddlForm(AccessControlSections.Access);
}
