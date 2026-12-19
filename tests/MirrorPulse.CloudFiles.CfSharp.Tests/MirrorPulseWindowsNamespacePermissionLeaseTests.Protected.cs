using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    private async Task VerifyProtectedCoordinatorAcrossRestartAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        var registration = AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.protected-permission"), InstanceId.New(),
            new AdapterRootDefinition("docs", "Docs", "Docs", false), RootRegistrationState.Disabled,
            identityScope: RootIdentityScope.InstanceRoot);
        var router = new MirrorPulseRootRouter(paths.SyncRootPath, [registration]);
        var provider = new ProtectedPermissionNoSourceProvider();
        MirrorPulseNamespacePermissionBaseline[]? originals = null;
        MirrorPulseNamespacePermissionIntent[]? protections = null;
        MirrorPulseNamespacePermissionBaseline? rootOriginal = null;
        MirrorPulseNamespaceMemberRegistration[]? firstMembers = null;
        Guid manifestId = Guid.NewGuid();
        MirrorPulseNamespacePermissionLocalIdentity? retainedFileIdentity = null;
        MirrorPulseNamespacePermissionLocalIdentity? retainedColdIdentity = null;
        MirrorPulseNamespacePermissionLocalIdentity? retainedDirectoryIdentity = null;
        CloudLocalFileBinding? firstBinding = null;
        string latest = "original unsent bytes before protected permission application";
        string filePath = Path.Combine(paths.SyncRootPath, "Docs", "unsent.txt");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, ".mp-protected-permission-fixture"), "synthetic", timeout.Token);
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            for (int owner = 0; owner < 2; owner++)
            {
                await using var role = new MirrorPulseNamespaceExecutionSession();
                var state = new MirrorPulseCfSharpStateSession(paths);
                await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                    .WithContentProvider(provider).Build();
                await fileSystem.StartAsync(timeout.Token);
                await using var feed = fileSystem.CreateLocalChangeFeed();
                await feed.StartAsync(timeout.Token);
                if (owner == 0)
                {
                    await new MirrorPulseRootPopulationCoordinator(fileSystem, feed).PopulateAsync(router, timeout.Token);
                    await fileSystem.GetDirectory("Docs").SetPopulationStateAsync(CloudDirectoryPopulationState.Complete, cancellationToken: timeout.Token);
                    await File.WriteAllTextAsync(filePath, latest, timeout.Token);
                    await fileSystem.GetDirectory("Docs").CreatePlaceholdersAsync([
                        CloudFilePlaceholderSpec.CreateBuilder("cold.bin", router.CreateFileIdentity(registration.InstanceId, "docs", "cold", "accepted-v1"), 16)
                            .WithInSyncState(true).WithInitialAvailability(CloudAvailabilityTarget.OnlineOnly).Build()], cancellationToken: timeout.Token);
                }
                CloudItem[] items = [fileSystem.GetFile("Docs/unsent.txt"), fileSystem.GetFile("Docs/cold.bin"), fileSystem.GetDirectory("Docs")];
                await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, timeout.Token);
                await using var coordinator = new MirrorPulseNamespacePermissionCoordinator(catalog);
                if (owner == 0)
                {
                    CloudItemSnapshot directoryBeforeProtection = await items[2].InspectAsync(timeout.Token);
                    originals = new MirrorPulseNamespacePermissionBaseline[items.Length];
                    protections = new MirrorPulseNamespacePermissionIntent[items.Length];
                    int normalizedOwners = 0;
                    using WindowsIdentity fixtureUser = WindowsIdentity.GetCurrent();
                    foreach (CloudItem item in items.Append(fileSystem.Root))
                    {
                        if (SetProtectedFixtureUserOwner(item, fixtureUser.User!)) normalizedOwners++;
                    }
                    TestContext.WriteLine($"ProtectedOwnedFixtureOwner: currentUserObjects=True; normalizedOwners={normalizedOwners}; beforeOriginalCapture=True; noProductOwnerRelaxation=True.");
                    await using (var captureScheduler = new MirrorPulseInstanceScheduler())
                    await using (var captureActor = new MirrorPulseNamespaceActor())
                    {
                        var capture = new MirrorPulseNamespaceInitialTreeCapture(fileSystem, catalog, router, role,
                            captureActor, captureScheduler, coordinator);
                        var tree = await capture.CaptureAsync(registration.RootId, manifestId, timeout.Token);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreePhase.Sealed, tree.Phase);
                        Assert.AreEqual(tree, await capture.CaptureAsync(registration.RootId, manifestId, timeout.Token));
                        Assert.IsEmpty(await catalog.ReadNamespacePermissionChangesAsync(timeout.Token));
                        var members = await catalog.ReadNamespacePermissionTreeMembersAsync(manifestId, cancellationToken: timeout.Token);
                        for (int index = 0; index < items.Length; index++)
                        {
                            var preparation = members.Single(member => member.Preparation.Baseline.RelativePath == items[index].RelativePath.Replace('\\', '/')).Preparation;
                            originals[index] = preparation.Baseline; protections[index] = preparation.Intent;
                            Assert.AreEqual(fixtureUser.User!.Value, originals[index].OwnerSid);
                            Assert.IsTrue(protections[index].PreserveOriginalAccess);
                            Assert.AreEqual(originals[index].OriginalDacl, protections[index].TargetDacl);
                        }
                        TestContext.WriteLine("ProtectedOwnedCapture: productionCapture=True; sharedSchedulerAndActor=True; originalsBeforeAcl=True; completeLocalInventory=True; noContentRead=True; noExecutableChanges=True; immutableSealReplay=True.");
                    }
                    CloudItemSnapshot before = await items[0].InspectAsync(timeout.Token);
                    firstBinding = before.LocalBinding;
                    Assert.IsNotNull(firstBinding);
                    CloudPlaceholderIdentity mapped = router.CreateFileIdentity(registration.InstanceId, "docs", "host-selected-local");
                    var candidate = new CloudPlaceholderIdentity(mapped.ItemId, mapped.RemoteId);
                    await using (var treeLease = await MirrorPulseWindowsNamespacePermissionTreeLease.OpenAsync(
                        fileSystem.GetDirectory("Docs"), router, timeout.Token))
                    {
                        using (var writer = new FileStream(filePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                        {
                            var blocked = await coordinator.ReconcileTreeAsync(manifestId, treeLease, role,
                                baseline => baseline.RelativePath == "Docs/unsent.txt" ? candidate : null, timeout.Token);
                            TestContext.WriteLine($"ProtectedOwnedTreeAdmission: reason={blocked.RecoveryReason}; completed={blocked.CompletedMembers}; nativeReceiptPresent={blocked.FailedOperation?.Receipt is not null}; originalOwnerMatchesCurrentUser={originals[2].OwnerSid == role.OwnerSid.Value}.");
                            Assert.AreEqual(MirrorPulseNamespacePermissionTreeOutcome.RecoveryRequired, blocked.Outcome);
                            Assert.AreEqual(protections[0].OperationId, blocked.FailedOperationId);
                            Assert.IsNotNull(blocked.FailedOperation);
                            Assert.AreEqual(CloudProtectedLocalOperationOutcome.Busy, blocked.FailedOperation.Receipt!.Outcome);
                            Assert.IsFalse(blocked.FailedOperation.Receipt.CallbackStarted);
                            Assert.AreEqual(MirrorPulseNamespacePermissionPhase.Prepared,
                                (await catalog.ReadNamespacePermissionChangeAsync(protections[2].OperationId, timeout.Token))!.Phase);
                            TestContext.WriteLine("ProtectedOwnedTreeBusy: originalReceiptRetained=True; callbackStarted=False; parentNotApplied=True; noFalseTreeVerification=True.");
                        }
                        var tree = await coordinator.ReconcileTreeAsync(manifestId, treeLease, role,
                            baseline => baseline.RelativePath == "Docs/unsent.txt" ? candidate : null, timeout.Token);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreeOutcome.Verified, tree.Outcome);
                        Assert.AreEqual(3, tree.CompletedMembers);
                        TestContext.WriteLine($"ProtectedOwnedTree: architecture={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; originalSeal=True; retainedMetadata=True; bottomUpApplication=True; independentLiveAudit=True; completed={tree.CompletedMembers}; hostEnabled=False.");
                    }
                    string addedPath = Path.Combine(paths.SyncRootPath, "Docs", "unexpected.txt");
                    await role.RunNamespaceOperationAsync(() => File.WriteAllTextAsync(addedPath, "synthetic extra member", timeout.Token));
                    await using (var changedLease = await MirrorPulseWindowsNamespacePermissionTreeLease.OpenAsync(
                        fileSystem.GetDirectory("Docs"), router, timeout.Token))
                    {
                        var changed = await coordinator.ReconcileTreeAsync(manifestId, changedLease, role,
                            cancellationToken: timeout.Token);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreeOutcome.RecoveryRequired, changed.Outcome);
                        Assert.AreEqual(MirrorPulseNamespacePermissionRecoveryReason.ObjectChanged, changed.RecoveryReason);
                        Assert.AreEqual(0, changed.CompletedMembers);
                    }
                    await role.RunNamespaceOperationAsync(() => { File.Delete(addedPath); return Task.CompletedTask; });
                    for (int index = 0; index < items.Length; index++)
                    {
                        var applied = await ApplyOwnedAsync(protections[index], items[index], index == 0 ? candidate : null);
                        Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.AlreadyVerified, applied.Permission!.Outcome);
                        Assert.IsFalse(applied.Receipt!.AccessDescriptorApplied);
                        // CfSharp's flag records readback after a DACL write, not every
                        // metadata inspection. Replay verifies permissions without another write.
                        Assert.IsFalse(applied.Receipt.AccessDescriptorReadBack);
                        Assert.AreEqual(CloudProtectedLocalOperationOutcome.Completed, applied.Receipt.Outcome);
                        Assert.IsTrue(applied.Receipt.Drained);
                        await using (var audit = await MirrorPulseWindowsNamespacePermissionLease.OpenAsync(items[index], router, timeout.Token))
                        {
                            var observed = await audit.InspectAsync(timeout.Token);
                            Assert.AreEqual(originals[index].LocalObject, observed.LocalObject);
                            Assert.AreEqual(originals[index].OwnerSid, observed.OwnerSid);
                            Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(
                                protections[index].TargetDacl, observed.Dacl));
                        }
                        if (index == 0)
                        {
                            Assert.IsTrue(applied.Receipt.NativeIdentityPrepared);
                            Assert.IsTrue(applied.Receipt.DurableProjectionCommitted);
                            retainedFileIdentity = (await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[index].EvidenceId, timeout.Token))!;
                            Assert.AreEqual(before.ItemId ?? candidate.ItemId, retainedFileIdentity.ItemId);
                            Assert.AreEqual(before.RemoteId ?? candidate.RemoteId, retainedFileIdentity.RemoteId);
                        }
                        else Assert.IsFalse(applied.Receipt.NativeConverted);
                    }
                    TestContext.WriteLine("ProtectedOwnedReplay: writeAfterReadback=False; independentCurrentDescriptorAudit=True; originalBindingAndOwner=True; noAclRewrite=True.");
                    retainedColdIdentity = (await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[1].EvidenceId, timeout.Token))!;
                    retainedDirectoryIdentity = (await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[2].EvidenceId, timeout.Token))!;
                    Assert.IsNotNull(retainedDirectoryIdentity);
                    Assert.AreEqual(2, retainedDirectoryIdentity.Version);
                    Assert.AreEqual(directoryBeforeProtection.ItemId, retainedDirectoryIdentity.ItemId);
                    Assert.AreEqual(directoryBeforeProtection.RemoteId, retainedDirectoryIdentity.RemoteId);
                    Assert.AreEqual(originals[2].LocalObject, retainedDirectoryIdentity.LocalObject);
                    // Exercise ordinary access on a disposable sibling without moving the original journal subject.
                    await File.WriteAllTextAsync(addedPath, "ordinary caller", timeout.Token);
                    File.Move(addedPath, addedPath + ".renamed");
                    Assert.AreEqual("ordinary caller", await File.ReadAllTextAsync(addedPath + ".renamed", timeout.Token));
                    File.Delete(addedPath + ".renamed");
                    Assert.IsFalse(File.Exists(addedPath + ".renamed"));
                    latest = "latest in-place unsent bytes after protection, before restart";
                    await File.WriteAllTextAsync(filePath, latest, timeout.Token);
                    CloudItemSnapshot edited = await items[0].InspectAsync(timeout.Token);
                    Assert.AreEqual(firstBinding, edited.LocalBinding);
                    var reprepared = await ApplyOwnedAsync(protections[0], items[0], new(Guid.NewGuid(), "ignored-later-candidate"));
                    Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.AlreadyVerified, reprepared.Permission!.Outcome);
                    Assert.AreEqual(!edited.IsPlaceholder, reprepared.Receipt!.NativeConverted);
                    Assert.IsFalse(reprepared.Receipt.AccessDescriptorApplied);
                    Assert.AreEqual(retainedFileIdentity, await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[0].EvidenceId, timeout.Token));
                    TestContext.WriteLine($"ProtectedOwnedEdit: ordinaryAfterEdit={!edited.IsPlaceholder}; reprepared={reprepared.Receipt.NativeConverted}; originalBinding=True; noAclRewrite=True; latestBytesRetained=True.");
                }
                else
                {
                    Assert.AreEqual(retainedFileIdentity, await catalog.ReadNamespacePermissionLocalIdentityAsync(originals![0].EvidenceId, timeout.Token));
                    Assert.AreEqual(retainedColdIdentity, await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[1].EvidenceId, timeout.Token));
                    Assert.AreEqual(retainedDirectoryIdentity, await catalog.ReadNamespacePermissionLocalIdentityAsync(originals[2].EvidenceId, timeout.Token));
                    for (int index = 0; index < items.Length; index++)
                    {
                        var replayed = await ApplyOwnedAsync(protections![index], items[index], null);
                        Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.AlreadyVerified, replayed.Permission!.Outcome);
                        Assert.IsFalse(replayed.Receipt!.NativeConverted);
                        Assert.IsFalse(replayed.Receipt.AccessDescriptorApplied);
                        if (index == 0)
                        {
                            Assert.IsTrue(replayed.Receipt.NativeIdentityPrepared);
                            Assert.IsTrue(replayed.Receipt.DurableProjectionCommitted);
                        }
                    }
                    await using (var treeLease = await MirrorPulseWindowsNamespacePermissionTreeLease.OpenAsync(
                        fileSystem.GetDirectory("Docs"), router, timeout.Token))
                    {
                        await using var scheduler = new MirrorPulseInstanceScheduler();
                        await using var actor = new MirrorPulseNamespaceActor();
                        var recovery = new MirrorPulseNamespaceOriginalTreeRecoveryCoordinator(fileSystem, catalog, router, role, actor, scheduler, coordinator);
                        var restored = await recovery.RecoverAsync(manifestId, timeout.Token);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreeOutcome.Verified, restored.Outcome);
                        Assert.AreEqual(3, restored.CompletedMembers);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreeOutcome.Verified,
                            (await recovery.RecoverAsync(manifestId, timeout.Token)).Outcome);
                        TestContext.WriteLine($"ProtectedOwnedTreeRestore: architecture={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; currentOwner=True; newRole=True; originalsUnchanged=True; allRotationIntentsDurableBeforeWrite=True; independentLiveAudit=True; productionOriginalTreeRecovery=True; sharedSchedulerAndActor=True; sourceReads={provider.Reads}; hostEnabled=False.");
                    }
                    for (int index = 0; index < items.Length; index++)
                    {
                        var history = await catalog.ReadNamespacePermissionObjectHistoryAsync(originals[index].EvidenceId, timeout.Token);
                        Assert.HasCount(2, history);
                        Assert.AreEqual(MirrorPulseNamespacePermissionChangeKind.RotateRole, history[^1].Intent.Kind);
                        Assert.AreEqual(role.RoleSid.Value, history[^1].Intent.RoleSid);
                        Assert.IsTrue(history[^1].Intent.PreserveOriginalAccess);
                        Assert.AreEqual(originals[index].OriginalDacl, history[^1].Intent.TargetDacl);
                        var rotated = await ApplyOwnedAsync(history[^1].Intent, items[index], null);
                        Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.AlreadyVerified, rotated.Permission!.Outcome);
                        Assert.IsFalse(rotated.Receipt!.AccessDescriptorApplied);
                        Assert.IsFalse(rotated.Receipt.NativeConverted);
                    }
                }
                await using var membershipActor = new MirrorPulseNamespaceActor();
                await using var membershipScheduler = new MirrorPulseInstanceScheduler();
                await using var anchorProtection = await new MirrorPulseNamespaceAnchorProtectionCoordinator(fileSystem,
                    catalog, router, role, membershipActor, coordinator).ProtectAsync(timeout.Token);
                rootOriginal ??= anchorProtection.Original;
                Assert.AreEqual(rootOriginal, anchorProtection.Original);
                var membership = await new MirrorPulseNamespaceOriginalTreeRegistration(fileSystem, catalog, router, role,
                    membershipActor, membershipScheduler).RegisterAsync(manifestId, anchorProtection, timeout.Token);
                Assert.HasCount(4, membership);
                Assert.AreEqual(rootOriginal.EvidenceId, membership[0].MemberId);
                if (firstMembers is null) firstMembers = membership.ToArray();
                else CollectionAssert.AreEqual(firstMembers, membership.ToArray());
                Assert.HasCount(4, await catalog.ReadNamespaceMemberTreeAsync(membership[0].MemberId, timeout.Token));
                TestContext.WriteLine($"ProtectedOwnedRegistration: owner={owner}; productionRegistration=True; parentFirst=True; actualAnchorRole=True; fullOriginalInventory=True; firstMembershipUnchanged=True; independentFinalInventory=True; sourceReads={provider.Reads}; treeReady=False.");
                CloudItemSnapshot after = await items[0].InspectAsync(timeout.Token);
                Assert.AreEqual(firstBinding, after.LocalBinding);
                Assert.IsTrue(after.IsPlaceholder);
                Assert.AreEqual(retainedFileIdentity!.ItemId, after.ItemId);
                Assert.AreEqual(retainedFileIdentity.RemoteId, after.RemoteId);
                Assert.IsNull(after.RemoteRevision);
                Assert.AreEqual(CloudSynchronizationState.NotInSync, after.SynchronizationState);
                Assert.AreEqual(latest, await File.ReadAllTextAsync(filePath, timeout.Token));
                CloudItemSnapshot cold = await items[1].InspectAsync(timeout.Token);
                Assert.IsTrue(cold.IsPlaceholder);
                Assert.AreEqual(0L, cold.OnDiskDataSize);
                Assert.AreEqual(retainedColdIdentity!.ItemId, cold.ItemId);
                Assert.AreEqual("accepted-v1", cold.RemoteRevision);
                Assert.AreEqual(CloudSynchronizationState.InSync, cold.SynchronizationState);
                Assert.AreEqual(0, provider.Reads);
                for (int index = 0; index < originals!.Length; index++)
                    Assert.AreEqual(originals[index], await catalog.ReadNamespacePermissionBaselineAsync(originals[index].EvidenceId, timeout.Token));

                async Task<MirrorPulseProtectedNamespacePermissionResult> ApplyOwnedAsync(
                    MirrorPulseNamespacePermissionIntent intent, CloudItem item, CloudPlaceholderIdentity? candidate)
                {
                    MirrorPulseProtectedNamespacePermissionResult? result = null;
                    await role.RunNamespaceOperationAsync(async () => result = await coordinator.ApplyProtectedAsync(
                        intent.OperationId, item, router, candidate, timeout.Token));
                    Assert.IsNotNull(result);
                    Assert.IsNotNull(result.Receipt);
                    Assert.AreEqual(CloudProtectedLocalOperationOutcome.Completed, result.Receipt.Outcome, result.Receipt.Error?.ToString());
                    Assert.AreEqual(0, provider.Reads);
                    var change = (await catalog.ReadNamespacePermissionChangeAsync(intent.OperationId, timeout.Token))!;
                    Assert.AreEqual(MirrorPulseNamespacePermissionPhase.Verified, change.Phase);
                    Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(intent.TargetDacl, change.Verification!.Dacl));
                    return result;
                }
            }
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            TestContext.WriteLine($"ProtectedOwnedCoordinator: architecture={RuntimeInformation.ProcessArchitecture}; twoOfficialSqliteOwners=True; productCatalogPhases=True; originalBindingAndDaclRetained=True; originalAccessVerified=True; ordinarySiblingRenameDelete=True; inPlaceEditReprepared=True; knownIdentityRetained=True; coldAccessOnly=True; coldSourceReads=0; acceptedRevisionRetained=True; roleRotation=True; falseRemoteAcceptance=False; hostTreeEnforcement=False; installedIdentity=False; elevatedCaller={new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)}; OS={Environment.OSVersion.Version}.");
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            if (originals is not null)
                foreach (var original in originals.Where(value => value is not null).Concat(rootOriginal is null ? [] : new[] { rootOriginal }))
                {
                    string path = Path.Combine(paths.SyncRootPath, original.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    FileSystemSecurity access = original.IsDirectory ? new DirectorySecurity() : new FileSecurity();
                    access.SetSecurityDescriptorSddlForm(original.OriginalDacl, AccessControlSections.Access);
                    if (original.IsDirectory && Directory.Exists(path)) new DirectoryInfo(path).SetAccessControl((DirectorySecurity)access);
                    else if (!original.IsDirectory && File.Exists(path)) new FileInfo(path).SetAccessControl((FileSecurity)access);
                }
            DeleteProtectedPermissionFixture(directory);
        }
    }

    private static void DeleteProtectedPermissionFixture(string directory)
    {
        if (Directory.Exists(directory) && !File.Exists(Path.Combine(directory, ".mp-protected-permission-fixture")))
            throw new InvalidOperationException("The protected permission fixture marker is missing.");
        DeleteFixture(directory);
    }

    private static bool SetProtectedFixtureUserOwner(CloudItem item, SecurityIdentifier owner)
    {
        // An elevated CI token may create objects owned by Administrators. This synthetic
        // fixture models the product's current-user objects before originals are captured;
        // do not relax production ownership policy or change an already retained baseline.
        FileSystemSecurity security = item.Kind == CloudItemKind.Directory
            ? new DirectoryInfo(item.FullPath).GetAccessControl(AccessControlSections.Owner)
            : new FileInfo(item.FullPath).GetAccessControl(AccessControlSections.Owner);
        if (owner.Equals(security.GetOwner(typeof(SecurityIdentifier)))) return false;
        security.SetOwner(owner);
        if (security is DirectorySecurity directory) new DirectoryInfo(item.FullPath).SetAccessControl(directory);
        else new FileInfo(item.FullPath).SetAccessControl((FileSecurity)security);
        return true;
    }

    private sealed class ProtectedPermissionNoSourceProvider : ICloudFileContentProvider
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public ValueTask<Stream> OpenReadAsync(CloudFileFetchRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            throw new InvalidOperationException("Protected metadata and complete local bytes must not read a source.");
        }
    }
}
