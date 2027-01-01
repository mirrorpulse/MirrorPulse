using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseActiveRemotePollerTests
{
    [TestMethod]
    public async Task IdenticalObjectsInTwoRootsHaveIndependentBatchesIdentitiesAndReopenedSnapshots()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        await using (var poller = fixture.Poller())
        {
            Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2"); fixture.Source.Set(fixture.Second, "v2");
            Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance)); Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        }
        Assert.HasCount(2, fixture.Applied);
        var first = fixture.Applied[0]; var second = fixture.Applied[1];
        Assert.AreNotEqual(first.BatchId, second.BatchId);
        Assert.AreNotEqual(first.Changes.Single().ChangeId, second.Changes.Single().ChangeId);
        Assert.AreNotEqual(first.Changes.Single().ItemId, second.Changes.Single().ItemId);
        Assert.IsFalse(first.FinalCursor.Span.SequenceEqual(second.FinalCursor.Span));
        Assert.AreEqual(fixture.First.DirectoryName + "\\file.bin", first.Changes.Single().RelativePath);
        Assert.AreEqual(fixture.Second.DirectoryName + "\\file.bin", second.Changes.Single().RelativePath);
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.Second))!["same"].RemoteRevision);
        Assert.IsNull(await fixture.Snapshots.LoadAsync(fixture.Instance));
        await fixture.ReopenCatalogAsync();
        await using var reopened = fixture.Poller();
        Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance));
        Assert.HasCount(2, fixture.Applied);
    }

    [TestMethod]
    public async Task ARejectedOrFencedRootDoesNotStarveItsSiblingAndReplaysItsOriginalBatchWithoutSourceReads()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        bool fail = true, replay = false;
        ValueTask<MirrorPulseRemotePollApplyOutcome> Apply(InstanceId _, CloudRemoteChangeBatch batch, CancellationToken __)
        {
            fixture.Applied.Add(batch);
            return fail && batch.BatchId.StartsWith(MirrorPulseRemotePollBatchScope.Prefix(fixture.First), StringComparison.Ordinal)
                ? ValueTask.FromException<MirrorPulseRemotePollApplyOutcome>(new IOException("Original root effect interrupted."))
                : ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor));
        }
        await using (var first = fixture.Poller(Apply))
        {
            Assert.IsFalse(await first.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await first.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2"); fixture.Source.Set(fixture.Second, "v2");
            await Assert.ThrowsExactlyAsync<IOException>(() => first.PollOnceAsync(fixture.Instance).AsTask());
            Assert.IsTrue(await first.PollOnceAsync(fixture.Instance));
        }
        var original = (await fixture.Pending.LoadAsync(fixture.First, default))!;
        Assert.IsNotNull(await fixture.Catalog.ReadPendingRemoteBatchAsync(fixture.Instance), "Streamed apply must still see a pending polling owner.");
        Assert.IsNull(await fixture.Pending.LoadAsync(fixture.Second, default));
        await fixture.ReopenCatalogAsync(); fail = false;
        fixture.Source.Set(fixture.First, "v3"); fixture.Source.Set(fixture.Second, "v3");
        await using var reopened = fixture.Poller(Apply, mayReplay: (_, _, _) => ValueTask.FromResult(replay));
        int reads = fixture.Source.Calls.Count;
        Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance)); Assert.HasCount(reads, fixture.Source.Calls);
        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance));
        Assert.AreEqual(fixture.Second.UniquenessKey, fixture.Source.Calls.Last());
        replay = true; reads = fixture.Source.Calls.Count;
        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance)); Assert.HasCount(reads, fixture.Source.Calls);
        var recovered = fixture.Applied.Last(); Assert.AreEqual(original.BatchId, recovered.BatchId);
        CollectionAssert.AreEqual(original.Fingerprint, recovered.Fingerprint.ToArray());
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        Assert.IsNull(await fixture.Catalog.ReadPendingRemoteBatchAsync(fixture.Instance));
    }

    [TestMethod]
    public async Task DisabledAndClosedRootsKeepTheirBaselineWhileTheSameInstanceSiblingContinues()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        await using var work = new MirrorPulseNamespaceWorkAdmission(fixture.Roots.Select(root => root.RootId));
        await OpenPollAdmissionAsync(work, fixture.First.RootId); await OpenPollAdmissionAsync(work, fixture.Second.RootId);
        await using var poller = fixture.Poller(work: work);
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Roots = [CopyRoot(fixture.First, RootRegistrationState.Disabled), fixture.Second];
        fixture.Source.Set(fixture.First, "v2"); fixture.Source.Set(fixture.Second, "v2");
        int reads = fixture.Source.Calls.Count;
        Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        Assert.HasCount(reads + 1, fixture.Source.Calls); Assert.AreEqual(fixture.Second.UniquenessKey, fixture.Source.Calls.Last());
        fixture.Roots = [fixture.First, fixture.Second];
        await using (await work.BeginRecoveryAsync([fixture.First.RootId])) { }
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.HasCount(reads + 1, fixture.Source.Calls);
        fixture.Source.Set(fixture.Second, "v3"); Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        await OpenPollAdmissionAsync(work, fixture.First.RootId);
        Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        Assert.AreEqual("v1", fixture.Applied.Last().Changes.Single().PreviousRemoteRevision);
        Assert.AreEqual("v2", fixture.Applied.Last().Changes.Single().RemoteRevision);
    }

    [TestMethod]
    public async Task QueuedPendingBatchKeepsItsOriginalIdentityAndBaselineThroughDisableAndReenable()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        bool fail = true;
        ValueTask<MirrorPulseRemotePollApplyOutcome> Apply(InstanceId _, CloudRemoteChangeBatch batch, CancellationToken __)
        {
            fixture.Applied.Add(batch);
            return fail && batch.BatchId.StartsWith(MirrorPulseRemotePollBatchScope.Prefix(fixture.First), StringComparison.Ordinal)
                ? ValueTask.FromException<MirrorPulseRemotePollApplyOutcome>(new IOException("Queued root effect interrupted."))
                : ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor));
        }
        await using var poller = fixture.Poller(Apply);
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Source.Set(fixture.First, "v2");
        await Assert.ThrowsExactlyAsync<IOException>(() => poller.PollOnceAsync(fixture.Instance).AsTask());
        var queued = fixture.Applied.Single();
        var pending = (await fixture.Pending.LoadAsync(fixture.First, default))!;
        Assert.AreEqual(queued.BatchId, pending.BatchId);
        CollectionAssert.AreEqual(queued.Fingerprint.ToArray(), pending.Fingerprint);
        Assert.AreEqual("v1", queued.Changes.Single().PreviousRemoteRevision);
        Assert.AreEqual("v2", queued.Changes.Single().RemoteRevision);
        Assert.AreEqual("v1", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        fixture.Roots = [CopyRoot(fixture.First, RootRegistrationState.Disabled), fixture.Second];
        fixture.Source.Set(fixture.First, "v3"); fixture.Source.Set(fixture.Second, "v3");
        int reads = fixture.Source.Calls.Count;
        Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        Assert.AreEqual(fixture.Second.UniquenessKey, fixture.Source.Calls.Last());
        Assert.IsFalse(fixture.Source.Calls.Skip(reads).Contains(fixture.First.UniquenessKey));
        Assert.AreEqual("v3", fixture.Applied.Last().Changes.Single().RemoteRevision);
        var held = (await fixture.Pending.LoadAsync(fixture.First, default))!;
        Assert.AreEqual(pending.BatchId, held.BatchId);
        CollectionAssert.AreEqual(pending.Fingerprint, held.Fingerprint);
        Assert.AreEqual("v1", held.Previous["same"].RemoteRevision);
        Assert.AreEqual("v2", held.Candidate["same"].RemoteRevision);
        Assert.AreEqual("v1", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        fixture.Source.Set(fixture.First, "v3", relativePath: "renamed.bin");
        fixture.Roots = [fixture.First, fixture.Second]; fail = false;
        int firstReads = fixture.Source.Calls.Count(call => call == fixture.First.UniquenessKey);
        int applied = fixture.Applied.Count;
        bool replayedOriginal = false;
        for (int turn = 0; turn < 2 && !replayedOriginal; turn++)
        {
            bool published = await poller.PollOnceAsync(fixture.Instance);
            replayedOriginal = published && fixture.Applied.Count == applied + 1 && fixture.Applied.Last().BatchId == queued.BatchId;
        }
        Assert.IsTrue(replayedOriginal);
        Assert.AreEqual(firstReads, fixture.Source.Calls.Count(call => call == fixture.First.UniquenessKey));
        var replayed = fixture.Applied.Last();
        Assert.AreEqual(queued.BatchId, replayed.BatchId);
        Assert.AreEqual(queued.Changes.Single().ChangeId, replayed.Changes.Single().ChangeId);
        Assert.AreEqual(queued.Changes.Single().ItemId, replayed.Changes.Single().ItemId);
        CollectionAssert.AreEqual(queued.Fingerprint.ToArray(), replayed.Fingerprint.ToArray());
        Assert.AreEqual("v1", replayed.Changes.Single().PreviousRemoteRevision);
        Assert.AreEqual("v2", replayed.Changes.Single().RemoteRevision);
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        Assert.IsNull(await fixture.Pending.LoadAsync(fixture.First, default));
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        Assert.AreEqual(fixture.Second.UniquenessKey, fixture.Source.Calls.Last());
        Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        var successor = fixture.Applied.Last();
        var moved = successor.Changes.Single();
        Assert.AreNotEqual(queued.BatchId, successor.BatchId);
        Assert.AreNotEqual(queued.Changes.Single().ChangeId, moved.ChangeId);
        Assert.AreEqual(queued.Changes.Single().ItemId, moved.ItemId);
        Assert.AreEqual(CloudRemoteChangeKind.Move, moved.Kind);
        Assert.AreEqual(fixture.First.DirectoryName + "\\file.bin", moved.PreviousRelativePath);
        Assert.AreEqual(fixture.First.DirectoryName + "\\renamed.bin", moved.RelativePath);
        Assert.AreEqual("v2", moved.PreviousRemoteRevision);
        Assert.AreEqual("v3", moved.RemoteRevision);
        CollectionAssert.AreEqual(replayed.FinalCursor.ToArray(), successor.InitialCursor.ToArray());
        var current = (await fixture.Snapshots.LoadAsync(fixture.First))!["same"];
        Assert.AreEqual("v3", current.RemoteRevision);
        Assert.AreEqual("renamed.bin", current.RelativePath);
        Assert.AreEqual("v3", (await fixture.Snapshots.LoadAsync(fixture.Second))!["same"].RemoteRevision);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingRootCannotAcquireAnotherLabelOrSourceMapping(bool changeSourceKey)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        await using var poller = fixture.Poller((_, batch, _) => ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(false, batch.InitialCursor)));
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Source.Set(fixture.First, "v2"); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        var original = (await fixture.Pending.LoadAsync(fixture.First, default))!;
        fixture.Roots = [CopyRoot(fixture.First, RootRegistrationState.Active,
            changeSourceKey ? null : "Renamed", changeSourceKey ? "different-source" : null), fixture.Second];
        int reads = fixture.Source.Calls.Count;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => poller.PollOnceAsync(fixture.Instance).AsTask());
        Assert.HasCount(reads, fixture.Source.Calls);
        Assert.AreEqual(original.BatchId, (await fixture.Pending.LoadAsync(fixture.First, default))!.BatchId);
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.HasCount(reads + 1, fixture.Source.Calls);
    }

    [TestMethod]
    public async Task AnUnscopedLegacySnapshotIsRetainedInsteadOfBeingCopiedIntoSeveralRoots()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        await fixture.Snapshots.SaveAsync(fixture.Instance, new Dictionary<string, MirrorPulseRemoteSnapshotEntry>());
        await using var poller = fixture.Poller();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => poller.PollOnceAsync(fixture.Instance).AsTask());
        Assert.IsEmpty(fixture.Source.Calls); Assert.IsNotNull(await fixture.Snapshots.LoadAsync(fixture.Instance));
        Assert.IsNull(await fixture.Snapshots.LoadAsync(fixture.First)); Assert.IsNull(await fixture.Snapshots.LoadAsync(fixture.Second));
    }

    [TestMethod]
    public async Task ACommittedSnapshotRejectsAChangedSourceKeyBeforeReadingThatSource()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        await using var poller = fixture.Poller();
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Roots = [CopyRoot(fixture.First, RootRegistrationState.Active, key: "changed"), fixture.Second];
        int reads = fixture.Source.Calls.Count;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => poller.PollOnceAsync(fixture.Instance).AsTask());
        Assert.HasCount(reads, fixture.Source.Calls);
    }

    [TestMethod]
    public async Task OpaqueIdsAndRevisionsCannotAliasEachOtherThroughDelimiterCharacters()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Source.Set(fixture.First, "c", "a\nb");
        await using var poller = fixture.Poller();
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Source.Set(fixture.First, "b\nc", "a");
        Assert.IsTrue(await poller.PollOnceAsync(fixture.Instance));
        Assert.HasCount(2, fixture.Applied.Single().Changes);
        Assert.AreNotEqual(fixture.Applied.Single().Changes[0].ItemId, fixture.Applied.Single().Changes[1].ItemId);
    }

    [TestMethod]
    public async Task RepeatedSnapshotTransitionsGetNewBatchesAfterRestartAndKeepPartialCursorsPrivate()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        await using (var original = fixture.Poller())
        {
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2", "replacement");
            Assert.IsTrue(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v1");
            Assert.IsTrue(await original.PollOnceAsync(fixture.Instance));
        }

        var originalTransition = fixture.Applied[0];
        var returnTransition = fixture.Applied[1];
        var durable = (await fixture.Snapshots.LoadBaselineAsync(fixture.First))!;
        CollectionAssert.AreEqual(returnTransition.FinalCursor.ToArray(), durable.Cursor.ToArray());
        fixture.Source.Set(fixture.First, "v2", "replacement");

        await fixture.ReopenCatalogAsync();
        await using (var partial = fixture.Poller((_, batch, _) =>
        {
            fixture.Applied.Add(batch);
            Assert.HasCount(2, batch.Changes);
            Assert.IsTrue(batch.Changes.All(change => change.CursorAfter.IsEmpty),
                "A synthetic poll cursor advances only on full-batch completion.");
            return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(false, batch.InitialCursor));
        }))
        {
            Assert.IsFalse(await partial.PollOnceAsync(fixture.Instance));
        }

        var repeatedTransition = fixture.Applied[^1];
        Assert.AreNotEqual(originalTransition.BatchId, repeatedTransition.BatchId);
        CollectionAssert.AreEqual(returnTransition.FinalCursor.ToArray(), repeatedTransition.InitialCursor.ToArray());
        CollectionAssert.AreEqual(durable.Cursor.ToArray(), (await fixture.Snapshots.LoadBaselineAsync(fixture.First))!.Cursor.ToArray());
        Assert.IsNotNull(await fixture.Pending.LoadAsync(fixture.First, default));

        int reads = fixture.Source.Calls.Count;
        await fixture.ReopenCatalogAsync();
        await using var replay = fixture.Poller();
        Assert.IsTrue(await replay.PollOnceAsync(fixture.Instance));
        Assert.HasCount(reads, fixture.Source.Calls);
        CollectionAssert.AreEqual(repeatedTransition.Fingerprint.ToArray(), fixture.Applied[^1].Fingerprint.ToArray());
        CollectionAssert.AreEqual(repeatedTransition.FinalCursor.ToArray(), (await fixture.Snapshots.LoadBaselineAsync(fixture.First))!.Cursor.ToArray());
        Assert.IsNull(await fixture.Pending.LoadAsync(fixture.First, default));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CorruptRootBaselineUsesOnlyVerifiedRecoveryAndKeepsTheOldEvidence(bool validCopy)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        await using (var original = fixture.Poller())
        {
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2");
            Assert.IsTrue(await original.PollOnceAsync(fixture.Instance));
        }
        var confirmed = fixture.Applied.Single();
        string primary = Path.Combine(fixture.Paths.DataRootPath, "remote-poll", fixture.Instance.ToString(), fixture.First.RootId + ".json");
        string altered = (await File.ReadAllTextAsync(primary)).Replace("\"v2\"", "\"v9\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(primary, altered);
        if (!validCopy) await File.WriteAllTextAsync(primary + ".recovery", altered);
        fixture.Source.Set(fixture.First, "v3");
        int reads = fixture.Source.Calls.Count;

        await fixture.ReopenCatalogAsync();
        await using var reopened = fixture.Poller();
        if (!validCopy)
        {
            await Assert.ThrowsExactlyAsync<MirrorPulsePollBaselineCorruptException>(() => reopened.PollOnceAsync(fixture.Instance).AsTask());
            Assert.HasCount(reads, fixture.Source.Calls);
            Assert.HasCount(1, fixture.Applied);
            Assert.AreEqual("PollBaselineCorrupt", reopened.ReadRootStatus(fixture.First).Reason);
            Assert.IsTrue(reopened.HasFailures);
            Assert.AreEqual("Paused", reopened.ReadRootStatus(fixture.First).Phase);
            Assert.IsNull(reopened.ReadRootStatus(fixture.First).NextAttemptAt);
            Assert.IsFalse(await reopened.RefreshAsync(fixture.Instance, force: false));
            Assert.IsFalse(reopened.NotifyNetworkRestored(fixture.First));
            Assert.HasCount(reads, fixture.Source.Calls);
            Assert.AreEqual(altered, await File.ReadAllTextAsync(primary));
            return;
        }

        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance));
        var next = fixture.Applied[1];
        Assert.AreEqual("v2", next.Changes.Single().PreviousRemoteRevision);
        CollectionAssert.AreEqual(confirmed.FinalCursor.ToArray(), next.InitialCursor.ToArray());
        string preserved = Directory.GetFiles(Path.GetDirectoryName(primary)!, Path.GetFileName(primary) + ".corrupt-*").Single();
        Assert.AreEqual(altered, await File.ReadAllTextAsync(preserved));
        Assert.AreEqual("v3", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LostBaselineRebuildsFromAFullListingWithoutInventingDeletes(bool hasDamagedCopies)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        await using (var original = fixture.Poller())
        {
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2");
            Assert.IsTrue(await original.PollOnceAsync(fixture.Instance));
        }

        var committedCursor = fixture.Applied.Single().FinalCursor;
        string primary = Path.Combine(fixture.Paths.DataRootPath, "remote-poll", fixture.Instance.ToString(), fixture.First.RootId + ".json");
        string replica = primary + ".recovery";
        if (hasDamagedCopies)
        {
            await File.WriteAllTextAsync(primary, "damaged original");
            await File.WriteAllTextAsync(replica, "damaged copy");
        }
        else
        {
            File.Delete(primary);
            File.Delete(replica);
        }

        fixture.Source.Set(fixture.First, "r1", "other", "other.txt");
        await fixture.ReopenCatalogAsync();
        await using var reopened = fixture.Poller(readPublishedCursor: (_, _) => ValueTask.FromResult<ReadOnlyMemory<byte>?>(committedCursor));
        Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance));
        Assert.HasCount(1, fixture.Applied);
        var rebuilt = (await fixture.Snapshots.LoadBaselineAsync(fixture.First))!;
        Assert.AreEqual("other", rebuilt.Entries.Single().Key);
        CollectionAssert.AreEqual(committedCursor.ToArray(), rebuilt.Cursor.ToArray());
        Assert.HasCount(hasDamagedCopies ? 2 : 0, Directory.GetFiles(Path.GetDirectoryName(primary)!, "*.corrupt-*"));

        fixture.Source.Set(fixture.First, "r2", "other", "other.txt");
        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance));
        var next = fixture.Applied[^1];
        Assert.AreEqual(CloudRemoteChangeKind.FileUpsert, next.Changes.Single().Kind);
        Assert.AreEqual("r1", next.Changes.Single().PreviousRemoteRevision);
        CollectionAssert.AreEqual(committedCursor.ToArray(), next.InitialCursor.ToArray());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(16)]
    [DataRow(32)]
    public async Task PublishedCursorMismatchStopsBeforeEnumerationAndPreservesBothRecords(int length)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        await using (var original = fixture.Poller())
        {
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2");
            Assert.IsTrue(await original.PollOnceAsync(fixture.Instance));
        }

        int reads = fixture.Source.Calls.Count;
        ReadOnlyMemory<byte>? mismatched = length == 0 ? (ReadOnlyMemory<byte>?)null : new byte[length];
        await using var reopened = fixture.Poller(readPublishedCursor: (_, _) => ValueTask.FromResult(mismatched));
        await Assert.ThrowsExactlyAsync<MirrorPulsePollCursorMismatchException>(() => reopened.PollOnceAsync(fixture.Instance).AsTask());
        Assert.HasCount(reads, fixture.Source.Calls);
        Assert.HasCount(1, fixture.Applied);
        Assert.AreEqual("PollCursorMismatch", reopened.ReadRootStatus(fixture.First).Reason);
        CollectionAssert.AreEqual(fixture.Applied.Single().FinalCursor.ToArray(),
            (await fixture.Snapshots.LoadBaselineAsync(fixture.First))!.Cursor.ToArray());
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task PollRecognizesOnlyConfirmedContentAndRetainsIndependentTimes(bool confirmed, bool timestamp)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        int checks = 0;
        await using var poller = fixture.Poller(
            readMaterializedItems: (ids, _) => ValueTask.FromResult<IReadOnlySet<Guid>>(ids.ToHashSet()),
            compareFileRevision: (root, identity, path, length, _) =>
            {
                Assert.AreEqual(fixture.First, root);
                Assert.AreEqual("v2", identity.RemoteRevision);
                Assert.AreEqual("file.bin", path);
                Assert.AreEqual(1L, length);
                checks++;
                return ValueTask.FromResult(confirmed ? MirrorPulsePollRevision.Confirmed : MirrorPulsePollRevision.RevisionChanged);
            });
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Source.Set(fixture.First, "v2", lastWriteTime: timestamp ? DateTimeOffset.UnixEpoch : null);
        bool apply = !confirmed || timestamp;
        Assert.AreEqual(apply, await poller.PollOnceAsync(fixture.Instance));
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        Assert.AreEqual(1, checks);
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        if (apply)
        {
            var change = fixture.Applied.Single().Changes.Single();
            Assert.AreEqual(confirmed ? CloudRemoteChangeKind.MetadataUpdate : CloudRemoteChangeKind.FileUpsert, change.Kind);
            Assert.AreEqual(confirmed ? "v2" : "v1", change.PreviousRemoteRevision);
        }
        else Assert.IsEmpty(fixture.Applied);
    }

    [TestMethod]
    [DataRow(MirrorPulsePollRevision.ConfirmedUpload, false, false)]
    [DataRow(MirrorPulsePollRevision.ConfirmedUpload, true, false)]
    [DataRow(MirrorPulsePollRevision.ConfirmedUpload, false, true)]
    [DataRow(MirrorPulsePollRevision.Confirmed, false, false)]
    [DataRow(MirrorPulsePollRevision.MissingReceipt, false, false)]
    public async Task FirstObservationRequiresAnAcknowledgedUploadAndPreservesTimes(
        MirrorPulsePollRevision result, bool timestamp, bool replacement)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        if (!replacement) fixture.Source.SetEmpty(fixture.First);
        int checks = 0;
        await using var poller = fixture.Poller(
            readMaterializedItems: (ids, _) => ValueTask.FromResult<IReadOnlySet<Guid>>(ids.ToHashSet()),
            compareFileRevision: (_, _, _, _, _) =>
            {
                checks++;
                return ValueTask.FromResult(result);
            });
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        fixture.Source.Set(fixture.First, "v2", "new", lastWriteTime: timestamp ? DateTimeOffset.UnixEpoch : null, useDefaultTimestamp: false);
        bool echo = !replacement && result == MirrorPulsePollRevision.ConfirmedUpload;
        Assert.AreEqual(!echo || timestamp, await poller.PollOnceAsync(fixture.Instance));
        Assert.IsFalse(await poller.PollOnceAsync(fixture.Instance));
        Assert.AreEqual(replacement ? 0 : 1, checks);
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["new"].RemoteRevision);
        if (echo && !timestamp) Assert.IsEmpty(fixture.Applied);
        else if (echo) Assert.AreEqual(CloudRemoteChangeKind.MetadataUpdate, fixture.Applied.Single().Changes.Single().Kind);
        else Assert.IsTrue(fixture.Applied.Single().Changes.Any(change => change.Kind == CloudRemoteChangeKind.FileUpsert));
    }

    [TestMethod]
    public async Task ChangedTimestampWaitsForTheExistingPlaceholderAndReplaysAsMetadataOnly()
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        fixture.Roots = [fixture.First];
        bool materialized = false;
        int selections = 0;
        ValueTask<IReadOnlySet<Guid>> ReadMaterializedAsync(IReadOnlyCollection<Guid> items, CancellationToken _)
        {
            Assert.HasCount(1, items);
            selections++;
            return ValueTask.FromResult<IReadOnlySet<Guid>>(materialized ? items.ToHashSet() : new HashSet<Guid>());
        }
        DateTimeOffset changedTime = new(2025, 1, 1, 10, 25, 0, TimeSpan.FromHours(2));
        await using (var original = fixture.Poller((_, batch, _) =>
        {
            fixture.Applied.Add(batch);
            return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(false, batch.InitialCursor));
        }, readMaterializedItems: ReadMaterializedAsync))
        {
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v1", lastWriteTime: changedTime);
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
            Assert.IsEmpty(fixture.Applied);
            Assert.AreNotEqual(changedTime, (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].Metadata.LastWriteTime);
            materialized = true;
            Assert.IsFalse(await original.PollOnceAsync(fixture.Instance));
        }

        var batch = fixture.Applied.Single();
        var entry = batch.Changes.Single();
        Assert.AreEqual(CloudRemoteChangeKind.MetadataUpdate, entry.Kind);
        Assert.AreEqual("v1", entry.RemoteRevision);
        Assert.AreEqual("v1", entry.PreviousRemoteRevision);
        Assert.IsNull(entry.Length);
        Assert.AreEqual(changedTime.ToUniversalTime(), entry.Metadata!.LastWriteTime);
        Assert.AreEqual(TimeSpan.Zero, entry.Metadata.LastWriteTime!.Value.Offset);
        Assert.AreEqual(6, (await fixture.Pending.LoadAsync(fixture.First, default))!.ProjectionVersion);

        int reads = fixture.Source.Calls.Count;
        await fixture.ReopenCatalogAsync();
        await using var reopened = fixture.Poller(readMaterializedItems: ReadMaterializedAsync);
        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance));
        Assert.HasCount(reads, fixture.Source.Calls);
        CollectionAssert.AreEqual(batch.Fingerprint.ToArray(), fixture.Applied[^1].Fingerprint.ToArray());
        Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance), "The same instant with another offset is not a new change.");
        Assert.HasCount(2, fixture.Applied);
        Assert.AreEqual(2, selections);
    }

    [TestMethod]
    [DataRow("before-apply")]
    [DataRow("after-apply")]
    [DataRow("snapshot-commit")]
    [DataRow("pending-clear")]
    public async Task EachRootRecoversItsCommittedIntentAcrossEveryPollCommitGap(string fault)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        bool inject = true;
        var successful = new HashSet<string>(StringComparer.Ordinal);
        ValueTask<MirrorPulseRemotePollApplyOutcome> Apply(InstanceId _, CloudRemoteChangeBatch batch, CancellationToken __)
        {
            fixture.Applied.Add(batch);
            if (inject && fault == "before-apply") throw new IOException("Before apply.");
            successful.Add(batch.BatchId);
            if (inject && fault == "after-apply") throw new IOException("After apply.");
            return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor));
        }
        await using (var first = fixture.Poller(Apply,
            snapshots: new RootFaultingSnapshotStore(fixture.Snapshots, fault == "snapshot-commit"),
            pending: new RootFaultingPendingStore(fixture.Pending, fault == "pending-clear")))
        {
            Assert.IsFalse(await first.PollOnceAsync(fixture.Instance)); Assert.IsFalse(await first.PollOnceAsync(fixture.Instance));
            fixture.Source.Set(fixture.First, "v2");
            await Assert.ThrowsExactlyAsync<IOException>(() => first.PollOnceAsync(fixture.Instance).AsTask());
        }
        var original = (await fixture.Pending.LoadAsync(fixture.First, default))!;
        inject = false; fixture.Source.Set(fixture.First, "v3"); int reads = fixture.Source.Calls.Count;
        await fixture.ReopenCatalogAsync();
        await using var reopened = fixture.Poller(Apply);
        Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance)); Assert.HasCount(reads, fixture.Source.Calls);
        Assert.AreEqual(original.BatchId, fixture.Applied.Last().BatchId);
        CollectionAssert.AreEqual(original.Fingerprint, fixture.Applied.Last().Fingerprint.ToArray());
        Assert.HasCount(1, successful); Assert.IsNull(await fixture.Pending.LoadAsync(fixture.First, default));
        Assert.AreEqual("v2", (await fixture.Snapshots.LoadAsync(fixture.First))!["same"].RemoteRevision);
        Assert.AreEqual("v1", (await fixture.Snapshots.LoadAsync(fixture.Second))!["same"].RemoteRevision);
        Assert.IsFalse(await reopened.PollOnceAsync(fixture.Instance)); Assert.IsTrue(await reopened.PollOnceAsync(fixture.Instance));
        Assert.AreEqual("v2", fixture.Applied.Last().Changes.Single().PreviousRemoteRevision);
        CollectionAssert.AreEqual(fixture.Applied[0].FinalCursor.ToArray(), fixture.Applied.Last().InitialCursor.ToArray());
    }

    private static RootRegistration CopyRoot(RootRegistration root, RootRegistrationState state, string? label = null, string? key = null) =>
        new(root.AdapterId, root.InstanceId, root.RootId, key ?? root.UniquenessKey, label ?? root.DirectoryName,
            label ?? root.Label, root.CustomEntry, state, root.RegisteredAt, root.IdentityScope);

    [TestMethod]
    [DataRow("cross-root")]
    [DataRow("disabled")]
    [DataRow("missing-root")]
    [DataRow("cursor")]
    public async Task RootCursorScopeStillRequiresItsCurrentMappingAndOriginalCursorIdentity(string fault)
    {
        await using var fixture = await RootPollFixture.CreateAsync();
        byte[] initial = new byte[32], final = Enumerable.Repeat((byte)1, 32).ToArray();
        var pathRoot = fault == "cross-root" ? fixture.Second : fixture.First;
        var change = new CloudRemoteChange("change", CloudRemoteChangeKind.FileUpsert, "file", "v1", CloudItemKind.File,
            pathRoot.DirectoryName + "\\file.bin", Guid.NewGuid(), length: 1, metadata: CloudPlaceholderMetadata.CreateFileBuilder().Build());
        var batch = new CloudRemoteChangeBatch(MirrorPulseRemotePollBatchScope.Prefix(fixture.First) +
            Convert.ToHexString(initial) + "/" + Convert.ToHexString(final), fault == "cursor" ? final : initial, [change], final);
        var roots = fault == "disabled" ? new[] { CopyRoot(fixture.First, RootRegistrationState.Disabled), fixture.Second } :
            fault == "missing-root" ? new[] { fixture.Second } : fixture.Roots;
        var router = new MirrorPulseRootRouter(fixture.Paths.SyncRootPath, roots);
        if (fault == "disabled") Assert.ThrowsExactly<InvalidOperationException>(() => MirrorPulseRemotePollBatchScope.RequireCurrentMapping(fixture.Instance, batch, router));
        else Assert.ThrowsExactly<InvalidDataException>(() => MirrorPulseRemotePollBatchScope.RequireCurrentMapping(fixture.Instance, batch, router));
        Assert.IsEmpty(fixture.Source.Calls);
    }

    private sealed class RootPollFixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "MirrorPulse-root-poll", Guid.NewGuid().ToString("N"));
        private RootPollFixture() { }
        internal InstanceId Instance { get; } = InstanceId.New();
        internal RootRegistration[] Roots { get; set; } = [];
        internal RootRegistration First { get; private set; } = null!;
        internal RootRegistration Second { get; private set; } = null!;
        internal MirrorPulseStoragePaths Paths { get; private set; } = null!;
        internal MirrorPulseProductCatalog Catalog { get; private set; } = null!;
        internal MirrorPulseFileRemotePollSnapshotStore Snapshots { get; private set; } = null!;
        internal MirrorPulseCatalogRemotePollPendingStore Pending => new(Catalog);
        internal RootPollSource Source { get; } = new();
        internal List<CloudRemoteChangeBatch> Applied { get; } = [];

        internal static async Task<RootPollFixture> CreateAsync()
        {
            var fixture = new RootPollFixture();
            fixture.Paths = new(Path.Combine(fixture._directory, "sync"), Path.Combine(fixture._directory, "data"));
            fixture.Catalog = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
            fixture.Snapshots = new(fixture.Paths.DataRootPath);
            fixture.Roots = AdapterRootRegistrationMapper.MapAll(AdapterId.Parse("example.root-poll"), fixture.Instance,
                [new("first", "First", "First", false), new("second", "Second", "Second", false)], RootRegistrationState.Active,
                identityScope: RootIdentityScope.InstanceRoot)
                .OrderBy(root => root.RootId.ToString(), StringComparer.Ordinal).ToArray();
            fixture.First = fixture.Roots[0]; fixture.Second = fixture.Roots[1];
            fixture.Source.Set(fixture.First, "v1"); fixture.Source.Set(fixture.Second, "v1");
            return fixture;
        }

        internal MirrorPulseActiveRemotePoller Poller(Func<InstanceId, CloudRemoteChangeBatch, CancellationToken, ValueTask<MirrorPulseRemotePollApplyOutcome>>? apply = null,
            MirrorPulseNamespaceWorkAdmission? work = null,
            Func<RootRegistration, CloudRemoteChangeBatch, CancellationToken, ValueTask<bool>>? mayReplay = null,
            IMirrorPulseRemotePollSnapshotStore? snapshots = null, IMirrorPulseRemotePollPendingStore? pending = null,
            Func<RootRegistration, CancellationToken, ValueTask<ReadOnlyMemory<byte>?>>? readPublishedCursor = null,
            Func<IReadOnlyCollection<Guid>, CancellationToken, ValueTask<IReadOnlySet<Guid>>>? readMaterializedItems = null,
            Func<RootRegistration, CloudPlaceholderIdentity, string, long, CancellationToken, ValueTask<MirrorPulsePollRevision>>? compareFileRevision = null) =>
            new(Source, [AdmissionAdapter(First)], Roots, apply ?? ((_, batch, _) =>
            { Applied.Add(batch); return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor)); }),
                snapshotStore: snapshots ?? Snapshots, pendingStore: pending ?? Pending, currentRoots: () => Roots, namespaceWork: work,
                mayReplay: mayReplay, readPublishedCursor: readPublishedCursor, readMaterializedItems: readMaterializedItems, compareFileRevision: compareFileRevision);

        internal async Task ReopenCatalogAsync() { await Catalog.DisposeAsync(); Catalog = await MirrorPulseProductCatalog.OpenAsync(Paths); }
        public async ValueTask DisposeAsync() { await Catalog.DisposeAsync(); Directory.Delete(_directory, true); }
    }

    private sealed class RootPollSource : IMirrorPulseDirectoryPageSource
    {
        private readonly Dictionary<string, FakeDirectorySource> _sources = new(StringComparer.Ordinal);
        internal List<string> Calls { get; } = [];
        internal void SetEmpty(RootRegistration root)
        {
            var source = new FakeDirectorySource();
            source.Set();
            _sources[root.UniquenessKey] = source;
        }

        internal void Set(RootRegistration root, string revision, string remoteId = "same", string relativePath = "file.bin",
            DateTimeOffset? lastWriteTime = null, bool useDefaultTimestamp = true)
        {
            var source = new FakeDirectorySource(useDefaultTimestamp); source.Set(new FakeEntry(remoteId, revision, CloudItemKind.File, relativePath, 1, lastWriteTime));
            _sources[root.UniquenessKey] = source;
        }
        public ValueTask<CloudRemoteDirectoryPage> ReadPageAsync(InstanceId instanceId, string path, ReadOnlyMemory<byte> cursor, int size, CancellationToken token) =>
            throw new InvalidOperationException("Root polling must identify its Worker root.");
        public ValueTask<CloudRemoteDirectoryPage> ReadPageAsync(InstanceId instanceId, string rootKey, string path, ReadOnlyMemory<byte> cursor, int size, CancellationToken token)
        { Calls.Add(rootKey); return _sources[rootKey].ReadPageAsync(instanceId, path, cursor, size, token); }
    }

    private sealed class RootFaultingSnapshotStore(IMirrorPulseRootRemotePollSnapshotStore inner, bool fail) : IMirrorPulseRootRemotePollSnapshotStore
    {
        public ValueTask<IReadOnlyDictionary<string, MirrorPulseRemoteSnapshotEntry>?> LoadAsync(InstanceId instance, CancellationToken token = default) => inner.LoadAsync(instance, token);
        public ValueTask SaveAsync(InstanceId instance, IReadOnlyDictionary<string, MirrorPulseRemoteSnapshotEntry> snapshot, CancellationToken token = default) => inner.SaveAsync(instance, snapshot, token);
        public ValueTask ClearLegacyAsync(InstanceId instance, CancellationToken token = default) => inner.ClearLegacyAsync(instance, token);
        public ValueTask<IReadOnlyDictionary<string, MirrorPulseRemoteSnapshotEntry>?> LoadAsync(RootRegistration root, CancellationToken token = default) => inner.LoadAsync(root, token);
        public async ValueTask SaveAsync(RootRegistration root, IReadOnlyDictionary<string, MirrorPulseRemoteSnapshotEntry> snapshot, CancellationToken token = default)
        {
            await inner.SaveAsync(root, snapshot, token);
            if (fail && snapshot.Values.Any(entry => entry.RemoteRevision == "v2")) throw new IOException("After root snapshot commit.");
        }
    }

    private sealed class RootFaultingPendingStore(IMirrorPulseRootRemotePollPendingStore inner, bool fail) : IMirrorPulseRootRemotePollPendingStore
    {
        public ValueTask<MirrorPulsePendingRemotePoll?> LoadAsync(InstanceId instance, CancellationToken token) => inner.LoadAsync(instance, token);
        public ValueTask SaveAsync(InstanceId instance, MirrorPulsePendingRemotePoll pending, CancellationToken token) => inner.SaveAsync(instance, pending, token);
        public ValueTask ClearAsync(InstanceId instance, string batchId, CancellationToken token) => inner.ClearAsync(instance, batchId, token);
        public ValueTask<MirrorPulsePendingRemotePoll?> LoadAsync(RootRegistration root, CancellationToken token) => inner.LoadAsync(root, token);
        public ValueTask SaveAsync(RootRegistration root, MirrorPulsePendingRemotePoll pending, CancellationToken token) => inner.SaveAsync(root, pending, token);
        public ValueTask ClearAsync(RootRegistration root, string batchId, CancellationToken token) =>
            fail ? ValueTask.FromException(new IOException("Before root pending clear.")) : inner.ClearAsync(root, batchId, token);
    }
}
