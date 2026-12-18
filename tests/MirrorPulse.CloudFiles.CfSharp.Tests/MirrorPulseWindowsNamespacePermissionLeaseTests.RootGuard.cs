using System.Security.AccessControl;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    private static async Task AssertOrdinaryCreationAsync(string directory, CancellationToken token)
    {
        string path = Path.Combine(directory, "access-" + Guid.NewGuid().ToString("N"));
        await using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await writer.WriteAsync(new byte[] { 7, 31 }, token);
        File.Move(path, path + ".renamed");
        CollectionAssert.AreEqual(new byte[] { 7, 31 }, await File.ReadAllBytesAsync(path + ".renamed", token));
        File.Delete(path + ".renamed");
        Assert.IsFalse(File.Exists(path + ".renamed"));
    }

    // Ask Windows for DELETE access without setting delete disposition or
    // hydrating the fixture. A real delete would invalidate later assertions.
    private static void AssertOrdinaryDeleteAccess(string path)
    {
        using var handle = OpenRemoteMoveObservationHandle(path, 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        Assert.IsFalse(handle.IsInvalid, $"Ordinary access failed with Win32 {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}.");
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeSyncRootGuardBlocksAncestorMovesWithoutBlockingControlledChildOperations()
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var router = new MirrorPulseRootRouter(paths.SyncRootPath, []);
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using WindowsIdentity caller = WindowsIdentity.GetCurrent();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, timeout.Token);
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
            await fileSystem.StartAsync(timeout.Token);
            SetProtectedFixtureUserOwner(fileSystem.Root, caller.User!);
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, timeout.Token);
            await using var coordinator = new MirrorPulseNamespacePermissionCoordinator(catalog);
            await using var role = new MirrorPulseNamespaceExecutionSession();
            // Retain only the root and its ancestors throughout the operation. Holding every
            // descendant name would also block the Host's own controlled rename and delete.
            await using var actor = new MirrorPulseNamespaceActor();
            var anchor = new MirrorPulseNamespaceAnchorProtectionCoordinator(fileSystem, catalog, router, role, actor, coordinator);
            await using var guard = await anchor.ProtectAsync(timeout.Token);
            var observed = await guard.InspectAsync(timeout.Token);
            Assert.IsNull(observed.RootId);
            Assert.AreEqual(string.Empty, observed.RelativePath);
            Assert.AreEqual(caller.User!.Value, observed.OwnerSid);
            var original = guard.Original;
            Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.Verified, guard.Result.Permission!.Outcome);
            Assert.AreEqual(CloudProtectedLocalOperationOutcome.Completed, guard.Result.Receipt!.Outcome);
            Assert.IsTrue(guard.Result.Receipt.Drained);
            foreach (string target in new[] { paths.SyncRootPath, directory })
            {
                await Assert.ThrowsAsync<IOException>(() => Task.Run(() => Directory.Move(target, target + ".moved"), timeout.Token));
                Assert.IsTrue(Directory.Exists(target));
                Assert.IsFalse(Directory.Exists(target + ".moved"));
            }
            Assert.IsFalse(guard.Result.Receipt.AccessDescriptorApplied);
            Assert.AreEqual(original.OriginalDacl, observed.Dacl);
            await AssertOrdinaryCreationAsync(paths.SyncRootPath, timeout.Token);
            string child = Path.Combine(paths.SyncRootPath, "controlled");
            string renamed = Path.Combine(paths.SyncRootPath, "renamed");
            await role.RunNamespaceOperationAsync(async () =>
            {
                Directory.CreateDirectory(child);
                await File.WriteAllTextAsync(Path.Combine(child, "latest.txt"), "retained bytes", timeout.Token);
                Directory.Move(child, renamed);
                Assert.AreEqual("retained bytes", await File.ReadAllTextAsync(Path.Combine(renamed, "latest.txt"), timeout.Token));
                File.Delete(Path.Combine(renamed, "latest.txt"));
                Directory.Delete(renamed);
            });
            Assert.IsFalse(Directory.Exists(child));
            Assert.IsFalse(Directory.Exists(renamed));
            var current = await guard.InspectAsync(timeout.Token);
            Assert.AreEqual(original.LocalObject, current.LocalObject);
            Assert.AreEqual(original.OwnerSid, current.OwnerSid);
            await using var successor = new MirrorPulseNamespaceExecutionSession();
            var successorAnchor = new MirrorPulseNamespaceAnchorProtectionCoordinator(fileSystem, catalog, router, successor, actor, coordinator);
            await using var rotated = await successorAnchor.ProtectAsync(timeout.Token);
            Assert.AreEqual(original, rotated.Original);
            Assert.AreEqual(MirrorPulseNamespacePermissionChangeKind.RotateRole, rotated.Change.Intent.Kind);
            Assert.AreEqual(successor.RoleSid.Value, rotated.Change.Intent.RoleSid);
            Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.Verified, rotated.Result.Permission!.Outcome);
            await using (var replay = await successorAnchor.ProtectAsync(timeout.Token))
            {
                Assert.AreEqual(rotated.Change, replay.Change);
                Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.AlreadyVerified, replay.Result.Permission!.Outcome);
                Assert.IsFalse(replay.Result.Receipt!.AccessDescriptorApplied);
            }
            current = await rotated.InspectAsync(timeout.Token);
            Assert.AreEqual(original.OriginalDacl, current.Dacl);
            Assert.IsFalse(rotated.Result.Receipt!.AccessDescriptorApplied);
            await AssertOrdinaryCreationAsync(paths.SyncRootPath, timeout.Token);
            Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(original.OriginalDacl,
                (await guard.InspectAsync(timeout.Token)).Dacl));
            TestContext.WriteLine($"SyncRootGuard: productionAnchorCoordinator=True; fullBindingOriginalLookup=True; currentRoleRotation=True; immutableOriginal=True; replayWithoutAclWrite=True; rootAndAncestorsRetained=True; ancestorAclWrites=0; ordinaryCreationAndRename=True; controlledChildCreateRenameDelete=True; originalRootBindingAndOwner=True; originalDaclUnchanged=True; elevatedCaller={new WindowsPrincipal(caller).IsInRole(WindowsBuiltInRole.Administrator)}; hostIntegrated=False.");
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            if (Directory.Exists(paths.SyncRootPath)) RestoreRootGuardFixtureForCleanup(directory, paths.SyncRootPath, caller.User!);
            DeleteFixture(directory);
        }
    }

    private static void RestoreRootGuardFixtureForCleanup(string directory, string syncRoot, SecurityIdentifier user)
    {
        string prefix = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(directory), "N", out _) ||
            !File.Exists(Path.Combine(directory, ".mp-permission-fixture")) ||
            !string.Equals(Path.GetFullPath(syncRoot), Path.GetFullPath(Path.Combine(directory, "sync")), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The disposable root permission cleanup target is invalid.");
        var cleanup = new DirectorySecurity();
        cleanup.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        cleanup.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(syncRoot).SetAccessControl(cleanup);
    }
}
