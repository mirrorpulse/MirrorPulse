using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
[SupportedOSPlatform("windows10.0.19041")]
public sealed class MirrorPulseContentConfirmationTests
{
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public void OnlyKnownHandleLossAfterCommittedPreparationAllowsAnObservation()
    {
        var mark = MirrorPulseContentConfirmationStage.Mark;
        var lost = new MirrorPulseContentConfirmationReceipt(MirrorPulseContentConfirmationOutcome.Failed, mark, mark,
            true, false, false, true, 10, 2, 0, null, unchecked((int)0x80070006), null, false, null, DateTimeOffset.UtcNow);
        Assert.IsFalse(lost.MayAcknowledge);
        Assert.IsTrue(MirrorPulseContentConfirmation.CanRecheckPreparedMark(lost));
        var reference = lost with
        {
            Outcome = MirrorPulseContentConfirmationOutcome.ProtectionLost,
            Stage = MirrorPulseContentConfirmationStage.Reference,
            NativeStage = MirrorPulseContentConfirmationStage.Reference,
            NativeErrorHResult = unchecked((int)0x80131509)
        };
        Assert.IsFalse(reference.MayAcknowledge);
        Assert.IsTrue(MirrorPulseContentConfirmation.CanRecheckPreparedMark(reference));
        foreach (var other in new[]
        {
            reference with { NativeStage = mark }, reference with { NativeApplied = true },
            reference with { Outcome = MirrorPulseContentConfirmationOutcome.Failed },
            reference with { NativeErrorHResult = lost.NativeErrorHResult },
            reference with { DurableProjectionCommitted = false }, reference with { NativeIdentityPrepared = false },
            lost with { Stage = MirrorPulseContentConfirmationStage.Read },
            lost with { NativeStage = MirrorPulseContentConfirmationStage.Prepare },
            lost with { NativeIdentityPrepared = false }, lost with { NativeApplied = true },
            lost with { NativeConfirmationVerified = true }, lost with { DurableProjectionCommitted = false },
            lost with { NativeMarkHResult = 0 }, lost with { ProjectionErrorHResult = 1 },
            lost with { NativeErrorHResult = unchecked((int)0x80070005) },
            lost with { Outcome = MirrorPulseContentConfirmationOutcome.IdentityMismatch }
        })
            Assert.IsFalse(MirrorPulseContentConfirmation.CanRecheckPreparedMark(other));
    }

    [TestMethod]
    public void ObservedContentRequestKeepsTheRealAcceptedTargetAndCannotPrepareAnotherIdentity()
    {
        var binding = new MirrorPulseLocalFileBinding(ulong.MaxValue, Guid.NewGuid(), Guid.NewGuid());
        var proof = new MirrorPulseContentAcceptanceProof(Guid.NewGuid(),
            new(binding, MirrorPulseContentPreparation.ReplacePlaceholderIdentity, Convert.ToBase64String([9, 8, 7])),
            Guid.NewGuid(), "accepted-object", "accepted-revision", 4, Convert.ToHexString(SHA256.HashData([1, 2, 3, 4])));
        string original = System.Text.Json.JsonSerializer.Serialize(proof);
        var request = MirrorPulseContentConfirmation.CreateObservationRequest(proof);
        Assert.AreEqual(CloudContentPreparation.None, request.Preparation);
        Assert.IsTrue(request.ExpectedPlaceholderIdentity.IsEmpty);
        Assert.AreEqual(proof.AcceptedItemId, request.AcceptedIdentity.ItemId);
        Assert.AreEqual(proof.RemoteId, request.AcceptedIdentity.RemoteId);
        Assert.AreEqual(proof.AcceptedRevision, request.AcceptedIdentity.RemoteRevision);
        Assert.AreEqual(proof.Sha256, Convert.ToHexString(request.ExpectedSha256.Span));
        Assert.AreEqual(binding.LocalFileId, request.ExpectedBinding.LocalFileId);
        Assert.AreEqual(original, System.Text.Json.JsonSerializer.Serialize(proof));
    }

    [TestMethod]
    public void ProductProofMapsFullNativeBindingAndExactAcceptedIdentityToPublicRequest()
    {
        var binding = new MirrorPulseLocalFileBinding(ulong.MaxValue, Guid.NewGuid(), Guid.NewGuid());
        var proof = new MirrorPulseContentAcceptanceProof(Guid.NewGuid(),
            new(binding, MirrorPulseContentPreparation.ReplacePlaceholderIdentity, Convert.ToBase64String([9, 8, 7])),
            Guid.NewGuid(), "remote-object", "accepted", 0, Convert.ToHexString(SHA256.HashData([])));
        CloudContentConfirmationRequest request = MirrorPulseContentConfirmation.CreateRequest(proof);
        Assert.AreEqual(binding.VolumeSerialNumber, request.ExpectedBinding.VolumeSerialNumber);
        Assert.AreEqual(binding.SyncRootFileId, request.ExpectedBinding.SyncRootFileId);
        Assert.AreEqual(binding.LocalFileId, request.ExpectedBinding.LocalFileId);
        Assert.AreEqual(proof.AcceptedItemId, request.AcceptedIdentity.ItemId);
        Assert.AreEqual(proof.AcceptedRevision, request.AcceptedIdentity.RemoteRevision);
        Assert.AreEqual(proof.Sha256, Convert.ToHexString(request.ExpectedSha256.Span));
        Assert.AreEqual(CloudContentPreparation.ReplacePlaceholderIdentity, request.Preparation);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, request.ExpectedPlaceholderIdentity.ToArray());
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeManagedConfirmationHonorsActualPolicyAndReplaysExactProof() => VerifyPolicyAsync(false);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeManagedConfirmationRejectsActualTrackedPolicyBeforeReading() => VerifyPolicyAsync(true);

    private async Task VerifyPolicyAsync(bool tracked)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        try
        {
            Directory.CreateDirectory(paths.SyncRootPath);
            CloudSyncRoot.Register(paths.SyncRootPath, SyncRootRegistrationOptions.CreateBuilder("MirrorPulse-test", "1.0")
                .WithInSyncPolicy(tracked ? CloudInSyncPolicy.TrackAll : CloudInSyncPolicy.None).Build());
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using CloudFileSystem fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
            await fileSystem.StartAsync();
            await using CloudLocalChangeFeed feed = fileSystem.CreateLocalChangeFeed();
            await feed.StartAsync();
            byte[] bytes = [1, 2, 3, 4, 5];
            await File.WriteAllBytesAsync(Path.Combine(paths.SyncRootPath, "content.bin"), bytes);
            CloudFile file = fileSystem.GetFile("content.bin");
            CloudItemSnapshot snapshot = await file.InspectAsync();
            MirrorPulseUploadBinding binding = MirrorPulseContentConfirmation.CaptureUploadBinding(snapshot);
            InstanceId instance = InstanceId.New();
            CloudPlaceholderIdentity accepted = MirrorPulsePlaceholderIdentity.Create(instance, "remote", "accepted").ToCfSharp();
            var proof = new MirrorPulseContentAcceptanceProof(Guid.NewGuid(), binding, accepted.ItemId, "remote", "accepted",
                bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
            MirrorPulseContentConfirmationReceipt receipt = await MirrorPulseContentConfirmation.ConfirmAsync(file, proof, default);
            bool prepared = receipt.NativeIdentityPrepared;
            for (int attempt = 1; ; attempt++)
            {
                TestContext.WriteLine($"Confirmation: attempt={attempt}, tracked={tracked}, outcome={receipt.Outcome}, stage={receipt.Stage}, " +
                    $"nativeStage={receipt.NativeStage}, prepared={receipt.NativeIdentityPrepared}, applied={receipt.NativeApplied}, " +
                    $"verified={receipt.NativeConfirmationVerified}, projected={receipt.DurableProjectionCommitted}, bytes={receipt.BytesVerified}, " +
                    $"nativeHResult={receipt.NativeErrorHResult:X8}, projectionHResult={receipt.ProjectionErrorHResult:X8}");
                if (!tracked && MirrorPulseContentConfirmation.CanRecheckPreparedMark(receipt))
                {
                    Assert.IsFalse(receipt.MayAcknowledge);
                    var projected = await file.InspectAsync();
                    Assert.AreEqual(snapshot.LocalBinding, projected.LocalBinding);
                    CollectionAssert.AreEqual(accepted.Encode(), projected.PlaceholderIdentity.ToArray());
                    receipt = await MirrorPulseContentConfirmation.RecheckAsync(file, proof, default);
                    Assert.IsFalse(receipt.NativeIdentityPrepared);
                    TestContext.WriteLine($"Prepared mark recheck: outcome={receipt.Outcome}, verified={receipt.NativeConfirmationVerified}");
                    break;
                }
                if (attempt == 3 || receipt.Outcome is not (MirrorPulseContentConfirmationOutcome.Busy or MirrorPulseContentConfirmationOutcome.ProtectionLost)) break;
                await Task.Delay(50);
                // Retry the identical durable request; no new binding, identity, hash or upload.
                receipt = await MirrorPulseContentConfirmation.ConfirmAsync(file, proof, default);
                prepared |= receipt.NativeIdentityPrepared;
            }
            if (tracked) Assert.AreEqual(MirrorPulseContentConfirmationOutcome.NotApplicable, receipt.Outcome);
            else Assert.IsTrue(receipt.Outcome is MirrorPulseContentConfirmationOutcome.Confirmed or MirrorPulseContentConfirmationOutcome.AlreadyConfirmed);
            Assert.AreEqual(!tracked, receipt.MayAcknowledge);
            Assert.AreEqual(!tracked, prepared);
            Assert.AreEqual(!tracked, receipt.NativeConfirmationVerified);
            Assert.AreEqual(!tracked, receipt.DurableProjectionCommitted);
            if (tracked)
            {
                Assert.AreEqual(0, receipt.BytesVerified);
                Assert.IsFalse((await file.InspectAsync()).IsPlaceholder);
            }
            else
            {
                CloudItemSnapshot confirmed = await file.InspectAsync();
                Assert.AreEqual(snapshot.LocalBinding, confirmed.LocalBinding);
                Assert.AreEqual(proof.RemoteId, confirmed.RemoteId);
                Assert.IsTrue(MirrorPulseJournalContentPolicy.IsAcceptedObservation(confirmed, instance, "accepted"));
                Assert.IsFalse(MirrorPulseJournalContentPolicy.IsAcceptedObservation(confirmed, InstanceId.New(), "accepted"));
                Assert.IsFalse(MirrorPulseJournalContentPolicy.IsAcceptedObservation(confirmed, instance, "changed"));
                MirrorPulseContentConfirmationReceipt replay = await MirrorPulseContentConfirmation.ConfirmAsync(file, proof, default);
                Assert.AreEqual(MirrorPulseContentConfirmationOutcome.AlreadyConfirmed, replay.Outcome);
                Assert.IsTrue(replay.MayAcknowledge);
                Assert.IsFalse(replay.NativeApplied);
                var check = await MirrorPulseContentConfirmation.RecheckAsync(file, proof, default);
                Assert.AreEqual(MirrorPulseContentConfirmationOutcome.AlreadyConfirmed, check.Outcome);
                Assert.IsTrue(check.MayAcknowledge);
                Assert.IsFalse(check.NativeIdentityPrepared || check.NativeApplied);
                var replacementProof = proof with { UploadBinding = binding with { LocalObject = binding.LocalObject with { LocalFileId = Guid.NewGuid() } } };
                Assert.AreEqual(MirrorPulseContentConfirmationOutcome.LocalObjectMismatch,
                    (await MirrorPulseContentConfirmation.ConfirmAsync(file, replacementProof, default)).Outcome);
            }
            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(file.FullPath));
            if (!tracked)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                // Establish a post-conversion watcher boundary before the independent
                // same-length edit. Keep the original feed open and all originals pending.
                string marker = Path.Combine(paths.SyncRootPath, "after-confirmation.txt");
                await File.WriteAllTextAsync(marker, "ready", timeout.Token);
                byte[] editedBytes = [5, 4, 3, 2, 1];
                async Task ReconcileAsync(CloudLocalChangeBatch batch, bool edited)
                {
                    var rescan = new MirrorPulseCfSharpFullRescanAdapter(feed, async token =>
                    {
                        CollectionAssert.AreEquivalent(new[] { marker, file.FullPath },
                            Directory.GetFileSystemEntries(paths.SyncRootPath));
                        Assert.AreEqual("ready", await File.ReadAllTextAsync(marker, token));
                        var current = await file.InspectAsync(token);
                        Assert.IsTrue(current.IsPlaceholder);
                        Assert.AreEqual(snapshot.LocalBinding, current.LocalBinding);
                        Assert.AreEqual(accepted.ItemId, current.ItemId);
                        Assert.AreEqual(edited ? CloudSynchronizationState.NotInSync : CloudSynchronizationState.InSync,
                            current.SynchronizationState);
                        CollectionAssert.AreEqual(edited ? editedBytes : bytes, await File.ReadAllBytesAsync(file.FullPath, token));
                        return 2;
                    });
                    await rescan.HandleAsync(batch, timeout.Token);
                    TestContext.WriteLine($"Reconciled both files before resuming the original feed. Edited={edited}");
                }

                CloudLocalChangeBatch beforeEdit;
                do
                {
                    beforeEdit = await feed.ReadBatchAsync(timeout.Token);
                    if (beforeEdit.RequiresFullRescan)
                    {
                        await ReconcileAsync(beforeEdit, false);
                        continue;
                    }
                    if (beforeEdit.Changes.Any(change => change.RelativePath == "after-confirmation.txt")) break;
                    await Task.Delay(20, timeout.Token);
                } while (true);
                long sequence = (await feed.BeginScanAsync(timeout.Token)).ThroughSequence;
                await using (var edit = new FileStream(file.FullPath, FileMode.Open, FileAccess.Write, FileShare.Read))
                {
                    await edit.WriteAsync(editedBytes, timeout.Token);
                    await edit.FlushAsync();
                }
                CloudItemSnapshot dirty = await file.InspectAsync();
                Assert.IsTrue(dirty.IsPlaceholder);
                Assert.AreEqual(snapshot.LocalBinding, dirty.LocalBinding);
                Assert.AreEqual(CloudSynchronizationState.NotInSync, dirty.SynchronizationState);
                Assert.IsFalse(MirrorPulseJournalContentPolicy.IsAcceptedObservation(dirty, instance, "accepted"));
                static bool IsNewEdit(CloudLocalChange change, long sequence) =>
                    change.RelativePath == "content.bin" && change.Sequence > sequence && change.Kind == CloudLocalChangeKind.ContentUpdate;
                CloudLocalChangeBatch afterEdit;
                do
                {
                    afterEdit = await feed.ReadBatchAsync(timeout.Token);
                    if (afterEdit.RequiresFullRescan)
                    {
                        await ReconcileAsync(afterEdit, true);
                        continue;
                    }
                    if (!afterEdit.Changes.Any(change => IsNewEdit(change, sequence)))
                        await Task.Delay(20, timeout.Token);
                } while (!afterEdit.Changes.Any(change => IsNewEdit(change, sequence)));
                Assert.IsTrue(afterEdit.Changes.Any(change => change.RelativePath == "content.bin" &&
                    change.Sequence > sequence && change.Kind == CloudLocalChangeKind.ContentUpdate));
                var stale = await MirrorPulseContentConfirmation.RecheckAsync(file, proof, timeout.Token);
                Assert.AreEqual(MirrorPulseContentConfirmationOutcome.ContentMismatch, stale.Outcome);
                Assert.IsFalse(stale.MayAcknowledge || stale.NativeApplied || stale.NativeIdentityPrepared);
                CollectionAssert.AreEqual(editedBytes, await File.ReadAllBytesAsync(file.FullPath, timeout.Token));
            }
        }
        finally
        {
            if (Directory.Exists(paths.SyncRootPath)) CloudSyncRoot.Open(paths.SyncRootPath).Unregister();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
