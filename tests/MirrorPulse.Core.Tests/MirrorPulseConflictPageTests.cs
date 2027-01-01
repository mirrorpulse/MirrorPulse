using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class MirrorPulseConflictPageTests
{
    [TestMethod]
    public async Task ReplacementConflictUpgradesExistingReviewWithoutGrantingTransientCleanup()
    {
        await using var fixture = await Fixture.OpenAsync();
        var catalog = fixture.Catalog;
        var review = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), InstanceId.New(), "Docs/report.doc",
            MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired, DateTimeOffset.UtcNow);
        var conflict = review with
        {
            Reason = MirrorPulseLocalOperationBlockReason.LocalReplacementConflict,
            ObservedAt = review.ObservedAt.AddSeconds(1)
        };
        await catalog.SaveBlockedLocalOperationAsync(review);
        await catalog.SaveBlockedLocalOperationAsync(conflict);
        await catalog.SaveBlockedLocalOperationAsync(review);
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review, default));
        Assert.IsFalse(await catalog.CompletePathReviewAsync(conflict, default));
        await catalog.ClearBlockedLocalOperationAsync(review.OperationId);
        Assert.IsFalse(await catalog.CompleteVerifiedReplacementAsync(review, default));
        Assert.IsFalse(await catalog.CompleteVerifiedReplacementAsync(conflict with { ObservedAt = review.ObservedAt }, default));
        Assert.AreEqual(conflict, (await catalog.ReadBlockedPageAsync(10, null, default, actionableOnly: true)).Items.Single());
        Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
        Assert.IsTrue((await catalog.ReadReplacementReviewIdsAsync(default)).Contains(conflict.OperationId));
        Assert.IsTrue(await catalog.CompleteVerifiedReplacementAsync(conflict, default));
        Assert.IsEmpty(await catalog.ReadReplacementReviewIdsAsync(default));
    }

    [TestMethod]
    public async Task PathReviewCompletionPreservesNewerEvidenceOtherInstancesAndDeletionDecisions()
    {
        await using var fixture = await Fixture.OpenAsync();
        var catalog = fixture.Catalog;
        var review = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), InstanceId.New(), "Photos/~$you.doc",
            MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired, DateTimeOffset.UtcNow);
        await catalog.SaveBlockedLocalOperationAsync(review);
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review with { ObservedAt = review.ObservedAt.AddTicks(-1) }, default));
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review with { InstanceId = InstanceId.New() }, default));
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review with { RelativePath = "Photos/you.doc" }, default));
        var later = review with { ObservedAt = review.ObservedAt.AddSeconds(1) };
        await catalog.SaveBlockedLocalOperationAsync(later);
        await catalog.SaveBlockedLocalOperationAsync(review);
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review, default));
        Assert.IsTrue(await catalog.CompletePathReviewAsync(later, default));
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review, default));
        var deletion = review with { Reason = MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired };
        await catalog.SaveBlockedLocalOperationAsync(deletion);
        Assert.IsFalse(await catalog.CompletePathReviewAsync(review, default));
        Assert.IsFalse(await catalog.CompletePathReviewAsync(deletion, default));
        Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
    }

    [TestMethod]
    [DataRow(MirrorPulseConflictAction.Retry)]
    [DataRow(MirrorPulseConflictAction.DeleteLocal)]
    [DataRow(MirrorPulseConflictAction.DeleteRemote)]
    [DataRow(MirrorPulseConflictAction.KeepLocal)]
    [DataRow(MirrorPulseConflictAction.KeepRemote)]
    [DataRow(MirrorPulseConflictAction.KeepBoth)]
    public async Task AcceptedChoiceCannotResolveOrChangeDirectionByReplayAfterRestart(MirrorPulseConflictAction action)
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, action);
        if (action == MirrorPulseConflictAction.KeepBoth)
            request = request with { Side = MirrorPulseConflictPreservedSide.Local, Destination = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "copy.bin") };
        var snapshot = MirrorPulseProductCatalog.ConflictSnapshot(original);
        var first = await fixture.Catalog.EnqueueObservedConflictAsync(request, snapshot);
        await fixture.Catalog.DisposeAsync();
        await using var catalog = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        Assert.AreEqual("queued", first.State);
        Assert.AreEqual(first, await catalog.EnqueueObservedConflictAsync(request, snapshot));
        var other = action == MirrorPulseConflictAction.DeleteRemote ? MirrorPulseConflictAction.DeleteLocal : MirrorPulseConflictAction.DeleteRemote;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            catalog.EnqueueObservedConflictAsync(new(request.CommandId, original.ConflictId, other), snapshot));
        await Assert.ThrowsExactlyAsync<ConflictChoiceBusyException>(() =>
            catalog.EnqueueObservedConflictAsync(new(Guid.NewGuid(), original.ConflictId, other), snapshot));
        Assert.IsTrue(await catalog.HasPendingUploadConflictAsync(original.ConflictId));
        Assert.AreEqual(first, await catalog.ReadConflictRequestAsync(request.CommandId));
    }

    [TestMethod]
    public async Task DisconnectDistinguishesRoutedMetadataHistoryFromOutstandingReviewWithoutDiscardingEither()
    {
        await using var fixture = await Fixture.OpenAsync();
        var catalog = fixture.Catalog;
        Assert.IsFalse(await catalog.HasDisconnectBlockerAsync(default));
        var metadata = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), InstanceId.New(), "Docs/item",
            MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange, DateTimeOffset.UtcNow);
        await catalog.SaveBlockedLocalOperationAsync(metadata);
        Assert.IsFalse(await catalog.HasDisconnectBlockerAsync(default));
        var unrouted = metadata with { OperationId = Guid.NewGuid(), InstanceId = null };
        await catalog.SaveBlockedLocalOperationAsync(unrouted);
        Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
        await catalog.ClearBlockedLocalOperationAsync(unrouted.OperationId);
        foreach (var reason in Enum.GetValues<MirrorPulseLocalOperationBlockReason>()
            .Where(reason => reason != metadata.Reason && reason != MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved).OrderBy(reason => reason == MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired))
        {
            var pending = metadata with { OperationId = Guid.NewGuid(), Reason = reason };
            Assert.IsFalse(await catalog.HasDisconnectBlockerAsync(default));
            await catalog.SaveBlockedLocalOperationAsync(pending);
            Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default), reason.ToString());
            await catalog.ClearBlockedLocalOperationAsync(pending.OperationId);
            if (reason == MirrorPulseLocalOperationBlockReason.LocalReplacementConflict)
            {
                Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
                Assert.IsTrue(await catalog.CompleteVerifiedReplacementAsync(pending, default));
                Assert.IsFalse(await catalog.HasDisconnectBlockerAsync(default));
            }
        }
        Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
        Assert.Contains(metadata, await catalog.ReadBlockedLocalOperationsAsync());
    }

    [TestMethod]
    public async Task LooseFileRemovalRequiresExactPriorReviewAndSurvivesLostFeedAcknowledgement()
    {
        await using var fixture = await Fixture.OpenAsync();
        var catalog = fixture.Catalog;
        var observed = DateTimeOffset.UtcNow;
        var review = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), InstanceId.New(), "Photos/extra.txt",
            MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired, observed);
        var id = Guid.NewGuid();
        Task<bool> Record(MirrorPulseBlockedLocalOperation original, DateTimeOffset time) =>
            catalog.RecordLooseFileRemovalAsync(original, id, "extra.txt", time, default);
        var removed = observed.AddSeconds(1);
        Assert.IsFalse(await Record(review, removed));
        await catalog.SaveBlockedLocalOperationAsync(review);
        Assert.IsFalse(await Record(review with { InstanceId = InstanceId.New() }, removed));
        Assert.IsFalse(await Record(review with { RelativePath = "Photos/other.txt" }, removed));
        Assert.IsFalse(await Record(review, observed.AddSeconds(-1)));
        Assert.IsFalse(await catalog.RecordLooseFileRemovalAsync(review, id, "other.txt", removed, default));
        var unrelated = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), review.InstanceId, "other.txt",
            MirrorPulseLocalOperationBlockReason.UnsupportedDirectoryCreate, removed);
        await catalog.SaveBlockedLocalOperationAsync(unrelated);
        Assert.IsFalse(await catalog.RecordLooseFileRemovalAsync(review, unrelated.OperationId, "extra.txt", removed, default));
        Assert.Contains(review, await catalog.ReadBlockedLocalOperationsAsync());
        await catalog.ClearBlockedLocalOperationAsync(unrelated.OperationId);
        Assert.IsTrue(await catalog.HasDisconnectBlockerAsync(default));
        await catalog.SaveBlockedLocalOperationAsync(new(id, review.InstanceId, "extra.txt",
            MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired, removed));
        Assert.IsTrue(await Record(review, removed));
        await catalog.ClearBlockedLocalOperationAsync(id);
        Assert.IsTrue(await Record(review, removed));
        Assert.IsFalse(await Record(review, removed.AddSeconds(1)));
        Assert.IsFalse(await catalog.HasDisconnectBlockerAsync(default));
        var outstanding = await catalog.ReadBlockedPageAsync(100, null, default, actionableOnly: true);
        Assert.AreEqual(0L, outstanding.Total);
        Assert.IsEmpty(outstanding.Items);
        var history = (await catalog.ReadBlockedLocalOperationsAsync()).Single();
        Assert.AreEqual(review with
        {
            Reason = MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved,
            OperationId = id,
            ObservedAt = removed
        }, history);
    }

    [TestMethod]
    public async Task AutomaticReadmissionCannotClearOrReplaceDeletionReview()
    {
        await using var fixture = await Fixture.OpenAsync();
        var conflict = Record(1, DateTimeOffset.UtcNow, false);
        var held = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), conflict.InstanceId, conflict.RelativePath,
            MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired, DateTimeOffset.UtcNow);
        await fixture.Catalog.SaveBlockedLocalOperationAsync(held);
        await fixture.Catalog.ClearBlockedLocalOperationAsync(held.OperationId);
        await fixture.Catalog.SaveBlockedLocalOperationAsync(held with
        {
            RelativePath = "another-file",
            Reason = MirrorPulseLocalOperationBlockReason.RequestIdentityMismatch
        });
        Assert.AreEqual(held, (await fixture.Catalog.ReadBlockedLocalOperationsAsync()).Single());
    }

    [TestMethod]
    public async Task ReopenedStatusPreservesUnroutedEvidenceAndReviewsAcrossMetadataPages()
    {
        await using var fixture = await Fixture.OpenAsync();
        var id = InstanceId.New();
        var now = DateTimeOffset.UtcNow;
        var history = Enumerable.Range(0, 128).Select(i => new MirrorPulseBlockedLocalOperation(
            Guid.NewGuid(), id, "Docs/example.doc", MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange,
            now.AddSeconds(i))).ToArray();
        foreach (var row in history) await fixture.Catalog.SaveBlockedLocalOperationAsync(row);
        var held = new MirrorPulseBlockedLocalOperation(Guid.NewGuid(), id, "Docs/example.doc",
            MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired, now.AddMinutes(3));
        var unknown = history[0] with { OperationId = Guid.NewGuid(), InstanceId = null };
        await fixture.Catalog.SaveBlockedLocalOperationAsync(held);
        await fixture.Catalog.SaveBlockedLocalOperationAsync(unknown);
        await fixture.Catalog.DisposeAsync();
        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        foreach (var batch in history.Chunk(32)) await reopened.SaveUnsupportedMetadataAsync(batch, default);
        var first = await reopened.ReadBlockedPageAsync(1, null, default, actionableOnly: true);
        Assert.AreEqual(2L, first.Total);
        Assert.AreEqual(unknown, first.Items.Single());
        Assert.IsNotNull(first.NextCursor);
        var second = await reopened.ReadBlockedPageAsync(1, first.NextCursor, default, actionableOnly: true);
        Assert.AreEqual(held, second.Items.Single());
        Assert.IsNull(second.NextCursor);
        Assert.IsTrue(await reopened.HasDisconnectBlockerAsync(default));
        Assert.HasCount(130, await reopened.ReadBlockedLocalOperationsAsync());
    }

    [TestMethod]
    public async Task ActionablePageExcludesAssignedHistoryWithoutDeletingEvidence()
    {
        await using var fixture = await Fixture.OpenAsync();
        var instance = MirrorPulse.Core.Contracts.InstanceId.New();
        foreach (var reason in new[] { MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange,
            MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired,
            MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved,
            MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired })
            await fixture.Catalog.SaveBlockedLocalOperationAsync(new(Guid.NewGuid(), instance, "Docs/file", reason, DateTimeOffset.UtcNow));
        var page = await fixture.Catalog.ReadBlockedPageAsync(1, null, default, actionableOnly: true);
        Assert.AreEqual(2L, page.Total);
        Assert.IsNotNull(page.NextCursor);
        var next = await fixture.Catalog.ReadBlockedPageAsync(1, page.NextCursor, default, actionableOnly: true);
        Assert.HasCount(1, next.Items);
        Assert.IsNull(next.NextCursor);
        Assert.AreNotEqual(page.Items[0].OperationId, next.Items[0].OperationId);
        Assert.HasCount(4, await fixture.Catalog.ReadBlockedLocalOperationsAsync());
    }

    [TestMethod]
    public async Task BlockedOperationsPageThroughEqualTimestampsAfterTheCursorRowIsCleared()
    {
        await using var fixture = await Fixture.OpenAsync();
        using var seed = Connection(fixture.Catalog).CreateCommand();
        seed.CommandText = """
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<10000)
            INSERT INTO blocked_local_operations(operation_id, relative_path, reason, observed_utc)
            SELECT printf('00000000-0000-0000-0000-%012d',i), 'folder/file', 0,
                '2026-12-15T00:00:00.0000000+00:00' FROM n;
            """;
        await seed.ExecuteNonQueryAsync();
        var first = await fixture.Catalog.ReadBlockedPageAsync(50, null, default);
        Assert.AreEqual(10000L, first.Total);
        Assert.HasCount(50, first.Items);
        Assert.IsNotNull(first.NextCursor);
        await fixture.Catalog.ClearBlockedLocalOperationAsync(first.Items[^1].OperationId);
        var seen = first.Items.Select(item => item.OperationId).ToHashSet();
        string? cursor = first.NextCursor;
        while (cursor is not null)
        {
            var page = await fixture.Catalog.ReadBlockedPageAsync(100, cursor, default);
            Assert.AreEqual(9999L, page.Total);
            Assert.IsTrue(page.Items.Count is > 0 and <= 100);
            foreach (var row in page.Items) Assert.IsTrue(seen.Add(row.OperationId));
            cursor = page.NextCursor;
        }
        Assert.HasCount(10000, seen);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => fixture.Catalog.ReadBlockedPageAsync(1, "invalid", default));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.Catalog.ReadBlockedPageAsync(101, null, default));
    }

    [TestMethod]
    public async Task ARejectedGroupCannotExposeAPartialChoice()
    {
        await using var fixture = await Fixture.OpenAsync();
        var first = Record(1, DateTimeOffset.UtcNow, false);
        var second = Record(2, DateTimeOffset.UtcNow, false);
        using var trigger = Connection(fixture.Catalog).CreateCommand();
        trigger.CommandText = """
            CREATE TEMP TRIGGER reject_second BEFORE INSERT ON upload_conflicts
            WHEN (SELECT COUNT(*) FROM upload_conflicts) = 1
            BEGIN SELECT RAISE(ABORT, 'interrupted group'); END;
            """;
        await trigger.ExecuteNonQueryAsync();
        await Assert.ThrowsExactlyAsync<SqliteException>(() =>
            fixture.Catalog.SaveUploadConflictGroupAsync([first, second], default));
        Assert.IsEmpty((await fixture.Catalog.ReadPendingConflictPageAsync()).Items);
        trigger.CommandText = "DROP TRIGGER reject_second;";
        await trigger.ExecuteNonQueryAsync();
        await fixture.Catalog.SaveUploadConflictGroupAsync([first, second], default);
        await fixture.Catalog.SaveUploadConflictGroupAsync([first, second], default);
        Assert.HasCount(2, (await fixture.Catalog.ReadPendingConflictPageAsync()).Items);
    }

    [TestMethod]
    public async Task StatusPreviewBoundsBothFamiliesAndRetainsTotalsAndSnoozeFlags()
    {
        await using var fixture = await Fixture.OpenAsync();
        var now = DateTimeOffset.UtcNow;
        var live = new HashSet<Guid>();
        for (int i = 1; i <= 120; i++)
        {
            var row = Record(i, now.AddTicks(i), i > 60);
            await fixture.SaveAsync(row);
            if (i > 60 && i != 120) live.Add(row.ConflictId);
            if (i is 60 or 119) await fixture.Catalog.SetConflictSnoozedAsync(row.ConflictId, true);
        }
        var (total, preview) = await fixture.Catalog.ReadConflictPreviewAsync(live, default);
        Assert.AreEqual(60, total);
        Assert.HasCount(99, preview);
        Assert.AreEqual(50, preview.Count(row => row.Source == MirrorPulseConflictSource.Upload));
        Assert.AreEqual(now.AddTicks(119), preview[0].DetectedAt);
        Assert.AreEqual(now.AddTicks(11), preview[^1].DetectedAt);
        Assert.AreEqual(2, preview.Count(row => row.Snoozed));
        Assert.HasCount(120, (await fixture.Catalog.ReadPendingConflictPageAsync(200)).Items);
    }

    [TestMethod]
    [DataRow(MirrorPulseConflictAction.Retry)]
    [DataRow(MirrorPulseConflictAction.DeleteLocal)]
    [DataRow(MirrorPulseConflictAction.DeleteRemote)]
    public async Task ChangedObservationCannotAcquireOrReplayTheOriginalChoice(MirrorPulseConflictAction action)
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, action);
        string matching = MirrorPulseProductCatalog.ConflictSnapshot(original);
        await Assert.ThrowsExactlyAsync<ConflictSnapshotChangedException>(() =>
            fixture.Catalog.EnqueueObservedConflictAsync(new(request.CommandId, Guid.NewGuid(), action), matching));
        string changed = MirrorPulseProductCatalog.ConflictSnapshot(new MirrorPulseConflictRecord(
            original.ConflictId, original.InstanceId, original.ChangeId, original.RelativePath, original.Reason,
            original.VersionComparison, original.LocalRevision, "different", original.DetectedAt));
        await Assert.ThrowsExactlyAsync<ConflictSnapshotChangedException>(() =>
            fixture.Catalog.EnqueueObservedConflictAsync(request, expectedSnapshot: changed));
        Assert.IsNull(await fixture.Catalog.ReadConflictRequestAsync(request.CommandId));
        var queued = await fixture.Catalog.EnqueueObservedConflictAsync(request, expectedSnapshot: matching);
        var replay = await fixture.Catalog.EnqueueObservedConflictAsync(request, expectedSnapshot: matching);
        Assert.AreEqual(queued.Sequence, replay.Sequence);
        await Assert.ThrowsExactlyAsync<ConflictSnapshotChangedException>(() =>
            fixture.Catalog.EnqueueObservedConflictAsync(request, expectedSnapshot: changed));
        Assert.AreEqual(queued, await fixture.Catalog.ReadConflictRequestAsync(request.CommandId));
        Assert.AreEqual(original, await fixture.Catalog.FindPendingConflictAsync(original.ConflictId));
    }

    [TestMethod]
    public async Task InvalidPreparationReleasesTheOriginalChoiceWithoutResolvingItsConflict()
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, MirrorPulseConflictAction.DeleteRemote);
        await using var executor = new ConflictCommandExecutor(fixture.Catalog, async (_, token) =>
        {
            await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, "deleteremote", original.ConflictId.ToString("D"), "failed"), token);
            throw new NotSupportedException();
        }, default);
        var failed = await executor.SubmitAsync(request, default);
        Assert.AreEqual("failed", failed.State);
        Assert.AreEqual("ConflictNotApplicable", failed.ErrorCode);
        Assert.AreEqual(original, await fixture.Catalog.FindPendingConflictAsync(original.ConflictId));
        var retry = await fixture.Catalog.EnqueueConflictRequestAsync(request with { CommandId = Guid.NewGuid() });
        Assert.AreEqual("queued", retry.State);
        Assert.AreEqual(failed, await executor.SubmitAsync(request, default));
    }

    [TestMethod]
    public async Task KeepBothLocalArchivePreservesPublicIntentAcrossRemoteWinnerSettlement()
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, MirrorPulseConflictAction.KeepBoth,
            MirrorPulseConflictPreservedSide.Local, Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "archive.bin"));
        await using var executor = new ConflictCommandExecutor(fixture.Catalog, async (intent, token) =>
        {
            Assert.AreEqual(request, intent.Request);
            await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, "keepremote", original.ConflictId.ToString("D"), "pending"), token);
            return new(request.CommandId, original.ConflictId, "pending");
        }, default);
        Assert.AreEqual("pending", (await executor.SubmitAsync(request, default)).State);
        await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, "keepremote", original.ConflictId.ToString("D"), "resolved"));
        await executor.RecoverPageAsync(default);
        var replay = await executor.SubmitAsync(request, default);
        Assert.AreEqual("resolved", replay.State);
        Assert.AreEqual(request.Destination, replay.PreservedPath);
        Assert.AreEqual(request, (await fixture.Catalog.ReadConflictRequestAsync(request.CommandId))!.Intent.Request);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => executor.SubmitAsync(request with { Side = MirrorPulseConflictPreservedSide.Remote }, default));
    }

    [TestMethod]
    public async Task RemindersSurviveRestartAndAnOlderDeliveryCannotClearANewerSnooze()
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        var id = original.ConflictId;
        await fixture.SaveAsync(original);
        await fixture.Catalog.SetConflictSnoozedAsync(id, true);
        await fixture.Catalog.DisposeAsync();
        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        Assert.IsEmpty(await reopened.ReadDueConflictRemindersAsync(DateTimeOffset.UtcNow.AddMinutes(59), default));
        var later = DateTimeOffset.UtcNow.AddHours(2);
        var due = (await reopened.ReadDueConflictRemindersAsync(later, default)).Single();
        Assert.AreEqual(id, due.Id);
        await reopened.SetConflictSnoozedAsync(id, true);
        Assert.IsFalse(await reopened.CompleteReminderAsync(id, due.Stamp, default));
        var next = (await reopened.ReadDueConflictRemindersAsync(later, default)).Single();
        Assert.IsTrue(await reopened.CompleteReminderAsync(id, next.Stamp, default));
        Assert.IsFalse(await reopened.IsConflictSnoozedAsync(id, default));
        Assert.AreEqual(original, await reopened.FindPendingConflictAsync(id));
        var random = new Random(164);
        for (int i = 0; i < 128; i++)
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            Guid conflict = new(bytes);
            Uri link = ConflictNavigation.Create(conflict);
            Assert.IsTrue(ConflictNavigation.TryRead(link, out var read));
            Assert.AreEqual(conflict, read);
            Assert.IsFalse(ConflictNavigation.TryRead(new Uri(link + "?view=" + i), out var ignored));
            Assert.AreEqual(Guid.Empty, ignored);
        }

        var uri = ConflictNavigation.Create(id);
        Assert.IsTrue(ConflictNavigation.TryRead(uri, out var selected));
        Assert.AreEqual(id, selected);
        Assert.IsFalse(ConflictNavigation.TryRead(new Uri($"mirrorpulse-another-edition://conflict/{id:D}"), out _));
        Assert.IsFalse(ConflictNavigation.TryRead(new Uri(uri + "?action=delete"), out _));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SingleRetryRequiresTheOriginalJournalAcknowledgementAndReopensOnAnotherRejection(bool reject)
    {
        await using var fixture = await Fixture.OpenAsync();
        var catalog = fixture.Catalog;
        var id = Guid.NewGuid();
        var original = new MirrorPulseConflictRecord(id, InstanceId.New(), id.ToString("D"), "Docs/file",
            MirrorPulseConflictReason.StaleRemoteRevision, MirrorPulseVersionComparison.Diverged, "base", "v2", DateTimeOffset.UtcNow);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), id, MirrorPulseConflictAction.KeepLocal);
        await using var executor = new ConflictCommandExecutor(catalog, async (_, token) =>
        {
            Assert.IsTrue(await catalog.BlocksJournalUploadAsync(id, token));
            await catalog.SaveUserCommandAsync(new(request.CommandId, "keeplocal", id.ToString("D"), "pending"), token);
            return new(request.CommandId, id, "pending");
        }, default);
        Assert.AreEqual("pending", (await executor.SubmitAsync(request, default)).State);
        Assert.IsFalse(await catalog.BlocksJournalUploadAsync(id, default));
        Assert.IsTrue(await catalog.HasPendingUploadConflictAsync(id));
        var entry = (await catalog.ReadSingleUploadRetryAsync(id, default))!;
        Assert.IsFalse(await catalog.SettleSingleUploadRetryAsync(entry, null, default));
        if (reject)
        {
            var changed = new MirrorPulseConflictRecord(id, original.InstanceId, original.ChangeId, original.RelativePath,
                original.Reason, original.VersionComparison, "base", "v3", DateTimeOffset.UtcNow);
            Assert.IsTrue(await catalog.SettleSingleUploadRetryAsync(entry, changed, default));
            Assert.IsTrue(await catalog.BlocksJournalUploadAsync(id, default));
            Assert.AreEqual("v3", (await catalog.FindPendingConflictAsync(id))!.RemoteRevision);
        }
        else
        {
            await catalog.PrepareMutationAsync(new(id, original.InstanceId, "docs", MirrorPulseWorkerChangeKind.ContentUpdate,
                "file", null, false, "v2", 1, new string('A', 64), MirrorPulseMutationOrigin.Journal));
            await catalog.TransitionMutationAsync(id, MirrorPulseMutationState.Prepared, MirrorPulseMutationState.Executing);
            await catalog.TransitionMutationAsync(id, MirrorPulseMutationState.Executing, MirrorPulseMutationState.RemoteAccepted, "v4");
            Assert.IsFalse(await catalog.SettleSingleUploadRetryAsync(entry, null, default));
            await catalog.TransitionMutationAsync(id, MirrorPulseMutationState.RemoteAccepted, MirrorPulseMutationState.Acknowledged);
        }
        await executor.RecoverPageAsync(default);
        Assert.AreEqual(reject ? "failed" : "resolved", (await executor.SubmitAsync(request, default)).State);
        Assert.AreEqual(reject, await catalog.HasPendingUploadConflictAsync(id));
    }

    [TestMethod]
    public async Task ConflictRecoveryWaitsForRootAndKeepsTheSameCommand()
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, true);
        await fixture.SaveAsync(original);
        var upload = new MirrorPulseConflictRecord(Guid.NewGuid(), original.InstanceId, "upload",
            original.RelativePath.Replace('/', '\\'), MirrorPulseConflictReason.Content,
            MirrorPulseVersionComparison.Diverged, "local", "remote", original.DetectedAt,
            source: MirrorPulseConflictSource.Upload);
        await fixture.SaveAsync(upload);
        var uploadRequest = new ConflictRequest(Guid.NewGuid(), upload.ConflictId, MirrorPulseConflictAction.KeepLocal);
        await fixture.Catalog.EnqueueConflictRequestAsync(uploadRequest);
        await fixture.Catalog.SaveUserCommandAsync(new(uploadRequest.CommandId, "keeplocal", upload.ConflictId.ToString("D"), "resolved"));
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, MirrorPulseConflictAction.KeepLocal);
        bool ready = false;
        int effects = 0;
        await using var executor = new ConflictCommandExecutor(fixture.Catalog, async (intent, token) =>
        {
            Assert.AreEqual(request, intent.Request);
            if (!ready) throw new ConflictRootNotReadyException();
            effects++;
            await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, "keeplocal", original.ConflictId.ToString("D"), "resolved"), token);
            return new(request.CommandId, original.ConflictId, "resolved");
        }, default);
        Assert.AreEqual("ConflictRootNotReady", (await executor.SubmitAsync(request, default)).ErrorCode);
        await executor.RecoverPageAsync(default);
        Assert.AreEqual(0, effects);
        Assert.AreEqual("resolved", (await fixture.Catalog.ReadConflictRequestAsync(uploadRequest.CommandId))!.State);
        Assert.AreEqual("executing", (await fixture.Catalog.ReadConflictRequestAsync(request.CommandId))!.State);
        Assert.IsNull(await fixture.Catalog.ReadUserCommandAsync(request.CommandId, default));
        ready = true;
        await executor.RecoverPageAsync(default);
        Assert.AreEqual("resolved", (await executor.SubmitAsync(request, default)).State);
        Assert.AreEqual(1, effects);
    }

    [TestMethod]
    [DataRow(MirrorPulseConflictAction.Retry)]
    [DataRow(MirrorPulseConflictAction.DeleteLocal)]
    [DataRow(MirrorPulseConflictAction.DeleteRemote)]
    public async Task ConflictRequestResumesInterruptedDispatchAndReconcilesLostTerminalReply(MirrorPulseConflictAction action)
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, action);
        int attempts = 0;
        using var interrupted = new CancellationTokenSource();
        await using (var executor = new ConflictCommandExecutor(fixture.Catalog, (_, token) =>
        {
            attempts++;
            interrupted.Cancel();
            throw new OperationCanceledException(token);
        }, default))
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => executor.SubmitAsync(request, interrupted.Token));
        }
        await fixture.Catalog.DisposeAsync();
        await using var catalog = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        await using var resumed = new ConflictCommandExecutor(catalog, async (intent, token) =>
        {
            Assert.AreEqual(request, intent.Request);
            attempts++;
            await catalog.SaveUserCommandAsync(new(request.CommandId, action.ToString().ToLowerInvariant(), original.ConflictId.ToString("D"), "resolved"), token);
            throw new IOException("Lost reply after durable effect");
        }, default);
        await resumed.RecoverPageAsync(default);
        var duplicate = await resumed.SubmitAsync(request, default);
        Assert.AreEqual("resolved", duplicate.State);
        Assert.AreEqual(2, attempts);
        Assert.IsEmpty(await catalog.ReadConflictRecoveryPageAsync(0, default));
    }

    [TestMethod]
    [DataRow(MirrorPulseConflictAction.Retry)]
    [DataRow(MirrorPulseConflictAction.DeleteLocal)]
    [DataRow(MirrorPulseConflictAction.DeleteRemote)]
    public async Task ConflictRequestSerializesDuplicateClientsAndDoesNotCancelAppliedEffects(MirrorPulseConflictAction action)
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, false);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, action);
        int effects = 0;
        await using var executor = new ConflictCommandExecutor(fixture.Catalog, async (intent, token) =>
        {
            await Task.Yield();
            Interlocked.Increment(ref effects);
            await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, action.ToString().ToLowerInvariant(), original.ConflictId.ToString("D"), "pending"), token);
            return new(intent.Request.CommandId, intent.Request.ConflictId, "pending");
        }, default);
        var queued = await fixture.Catalog.EnqueueConflictRequestAsync(request);
        Assert.AreEqual("cancelled", (await executor.CancelAsync(queued, default)).State);
        Assert.AreEqual("cancelled", (await executor.SubmitAsync(request, default)).State);
        request = request with { CommandId = Guid.NewGuid() };
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => executor.SubmitAsync(request, default)));
        Assert.IsTrue(responses.All(item => item.CommandId == request.CommandId && item.State == "pending"));
        Assert.AreEqual(1, effects);
        var active = (await fixture.Catalog.ReadConflictRequestAsync(request.CommandId))!;
        await Assert.ThrowsExactlyAsync<ConflictChoiceBusyException>(() => executor.CancelAsync(active, default));
        await fixture.Catalog.SaveUserCommandAsync(new(request.CommandId, action.ToString().ToLowerInvariant(), original.ConflictId.ToString("D"), "resolved"));
        await executor.RecoverPageAsync(default);
        Assert.AreEqual("resolved", (await fixture.Catalog.ReadConflictRequestAsync(request.CommandId))!.State);
        Assert.AreEqual(1, effects);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AdmissionSurvivesReopenAndOnlyOneActionOwnsAnEpoch(bool remote)
    {
        await using var fixture = await Fixture.OpenAsync();
        var original = Record(1, DateTimeOffset.UtcNow, remote);
        await fixture.SaveAsync(original);
        var request = new ConflictRequest(Guid.NewGuid(), original.ConflictId, MirrorPulseConflictAction.KeepBoth,
            MirrorPulseConflictPreservedSide.Local, "result.txt");
        var first = await fixture.Catalog.EnqueueConflictRequestAsync(request);
        Assert.AreEqual(first, await fixture.Catalog.EnqueueConflictRequestAsync(request));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => fixture.Catalog.EnqueueConflictRequestAsync(
            request with { Side = MirrorPulseConflictPreservedSide.Remote }));
        await Assert.ThrowsExactlyAsync<ConflictChoiceBusyException>(() => fixture.Catalog.EnqueueConflictRequestAsync(
            new(Guid.NewGuid(), original.ConflictId, MirrorPulseConflictAction.DeleteRemote)));
        await fixture.Catalog.DisposeAsync();
        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        var recovered = (await reopened.ReadConflictRecoveryPageAsync(0, default)).Single();
        Assert.AreEqual(first, recovered);
        Assert.AreEqual(original, recovered.Intent.Original);
        var started = await reopened.AdvanceConflictRequestAsync(recovered, "executing", null, null, default);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            reopened.AdvanceConflictRequestAsync(started, "resolved", null, null, default));
        Assert.AreEqual(started, await reopened.AdvanceConflictRequestAsync(recovered, "cancelled", null, null, default));
        Assert.AreEqual(started, await reopened.EnqueueConflictRequestAsync(request));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(7)]
    public async Task BothPendingFamiliesKeepExactUtcTicksAndDeterministicTiesAcrossEveryPage(int size)
    {
        await using var fixture = await Fixture.OpenAsync();
        var instant = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(9_999_999);
        var records = new List<MirrorPulseConflictRecord>();
        for (int index = 0; index < 12; index++)
        {
            var detected = instant.AddTicks(index / 4).ToOffset(TimeSpan.FromHours(index % 2 == 0 ? 8 : -7));
            var record = Record(index + 1, detected, index % 3 == 0); records.Add(record); await fixture.SaveAsync(record);
        }
        var resolved = Record(100, instant.AddDays(1), remote: false); await fixture.SaveAsync(resolved);
        await fixture.Catalog.SetUploadConflictStatusAsync(resolved.ConflictId, MirrorPulseConflictStatus.Resolved);
        var expected = records.OrderByDescending(record => record.DetectedAt).ThenBy(record => record.Source == MirrorPulseConflictSource.CfSharpRemote ? 0 : 1)
            .ThenBy(record => record.ConflictId.ToString("D"), StringComparer.Ordinal).ToArray();
        var actual = new List<MirrorPulseConflictRecord>(); string? cursor = null; var cursors = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            var page = await fixture.Catalog.ReadPendingConflictPageAsync(size, cursor); Assert.IsLessThanOrEqualTo(size, page.Items.Count);
            actual.AddRange(page.Items); cursor = page.NextCursor;
            if (cursor is not null) Assert.IsTrue(cursors.Add(cursor), "Every returned cursor must advance.");
        } while (cursor is not null);
        CollectionAssert.AreEqual(expected.Select(Key).ToArray(), actual.Select(Key).ToArray());
        Assert.IsFalse(File.Exists(fixture.Paths.CfSharpStateDatabasePath)); Assert.IsFalse(Directory.Exists(fixture.Paths.SyncRootPath));
    }

    [TestMethod]
    public async Task ResolvingAnEarlierPageAndInsertingANewerConflictCannotShiftTheRemainingOriginals()
    {
        await using var fixture = await Fixture.OpenAsync(); var start = DateTimeOffset.UtcNow;
        var records = Enumerable.Range(1, 8).Select(index => Record(index, start.AddTicks(index), remote: false)).ToArray();
        foreach (var record in records) await fixture.SaveAsync(record);
        var first = await fixture.Catalog.ReadPendingConflictPageAsync(3);
        foreach (var record in first.Items) await fixture.Catalog.SetUploadConflictStatusAsync(record.ConflictId, MirrorPulseConflictStatus.Resolved);
        var newer = Record(100, start.AddDays(1), remote: true); await fixture.SaveAsync(newer);
        var remainder = new List<MirrorPulseConflictRecord>(); string? cursor = first.NextCursor;
        do { var page = await fixture.Catalog.ReadPendingConflictPageAsync(3, cursor); remainder.AddRange(page.Items); cursor = page.NextCursor; } while (cursor is not null);
        CollectionAssert.AreEqual(records.Reverse().Skip(3).Select(Key).ToArray(), remainder.Select(Key).ToArray());
        Assert.AreEqual(newer.ConflictId, (await fixture.Catalog.ReadPendingConflictPageAsync(1)).Items[0].ConflictId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1001)]
    public async Task InvalidPageSizesAreRejectedBeforeReadingTheCatalog(int size)
    {
        await using var fixture = await Fixture.OpenAsync();
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.Catalog.ReadPendingConflictPageAsync(size));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("100")]
    [DataRow("2:1:0:00000001-0000-0000-0000-000000000001")]
    [DataRow("1:01:0:00000001-0000-0000-0000-000000000001")]
    [DataRow("1:3155378976000000000:0:00000001-0000-0000-0000-000000000001")]
    [DataRow("1:1:2:00000001-0000-0000-0000-000000000001")]
    [DataRow("1:1:0:00000000-0000-0000-0000-000000000000")]
    public async Task InvalidOrUnsupportedCursorCannotSilentlyRestartTheFirstPage(string cursor)
    {
        await using var fixture = await Fixture.OpenAsync();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => fixture.Catalog.ReadPendingConflictPageAsync(cursor: cursor));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InvalidPersistedTimeCannotDisappearBehindThePagingIndex(bool remote)
    {
        await using var fixture = await Fixture.OpenAsync(); await fixture.SaveAsync(Record(1, DateTimeOffset.UtcNow, remote));
        var connection = Connection(fixture.Catalog); await using var corrupt = connection.CreateCommand();
        corrupt.CommandText = "UPDATE " + (remote ? "remote_conflict_projections" : "upload_conflicts") + " SET detected_utc='invalid';";
        await corrupt.ExecuteNonQueryAsync();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => fixture.Catalog.ReadPendingConflictPageAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ActualContinuedPageQueriesUseRangeIndexesWithoutAFullSort(bool crossesTimestamp)
    {
        await using var fixture = await Fixture.OpenAsync(); var now = DateTimeOffset.UtcNow;
        for (int index = 1; index <= (crossesTimestamp ? 4 : 12); index++)
            await fixture.SaveAsync(Record(index, crossesTimestamp && index == 4 ? now.AddTicks(-1) : now, crossesTimestamp || index % 2 == 0));
        var first = await fixture.Catalog.ReadPendingConflictPageAsync(2); Assert.IsNotNull(first.NextCursor);
        var connection = Connection(fixture.Catalog); var statements = new List<string>();
        SQLitePCL.strdelegate_trace trace = (_, sql) => { if (sql.Contains("ORDER BY", StringComparison.Ordinal) && sql.Contains("LIMIT ", StringComparison.Ordinal)) statements.Add(sql); };
        SQLitePCL.raw.sqlite3_trace(connection.Handle!, trace, null);
        try { Assert.HasCount(2, (await fixture.Catalog.ReadPendingConflictPageAsync(2, first.NextCursor)).Items); }
        finally { SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)null!, null); GC.KeepAlive(trace); }
        Assert.HasCount(crossesTimestamp ? 3 : 2, statements, "At most two range seeks share one family row budget; the other family requires one.");
        var parts = first.NextCursor.Split(':');
        foreach (string statement in statements)
        {
            await using var explain = connection.CreateCommand(); explain.CommandText = "EXPLAIN QUERY PLAN " + statement;
            explain.Parameters.AddWithValue("$order", -long.Parse(parts[1], CultureInfo.InvariantCulture));
            explain.Parameters.AddWithValue("$after", parts[3]); explain.Parameters.AddWithValue("$limit", 3);
            await using var rows = await explain.ExecuteReaderAsync(); var details = new List<string>();
            while (await rows.ReadAsync()) details.Add(rows.GetString(3));
            string plan = string.Join("|", details); StringAssert.Contains(plan, "SEARCH");
            StringAssert.Contains(plan, statement.Contains("FROM upload_conflicts", StringComparison.Ordinal) ? "ix_upload_conflicts_page" : "ix_remote_conflicts_page");
            Console.WriteLine($"ConflictPagePlan: crossesTimestamp={crossesTimestamp}; plan={plan}");
            Assert.IsFalse(plan.Contains("TEMP B-TREE", StringComparison.Ordinal), plan);
        }
    }

    private static string Key(MirrorPulseConflictRecord value) =>
        $"{value.ConflictId:D}|{value.Source}|{value.DetectedAt:O}|{value.RelativePath}|{value.LocalRevision}|{value.RemoteRevision}|{value.Status}";

    private static MirrorPulseConflictRecord Record(int index, DateTimeOffset detected, bool remote) => new(
        Guid.Parse(index.ToString("x8", CultureInfo.InvariantCulture) + "-0000-0000-0000-000000000001"), InstanceId.New(), "change-" + index,
        "Docs/synthetic-" + index + ".txt", MirrorPulseConflictReason.Content, MirrorPulseVersionComparison.Diverged, "local", "remote", detected,
        source: remote ? MirrorPulseConflictSource.CfSharpRemote : MirrorPulseConflictSource.Upload);

    private static SqliteConnection Connection(MirrorPulseProductCatalog catalog) => (SqliteConnection)typeof(MirrorPulseProductCatalog)
        .GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;

    private sealed class Fixture(string root, MirrorPulseStoragePaths paths, MirrorPulseProductCatalog catalog) : IAsyncDisposable
    {
        internal MirrorPulseStoragePaths Paths { get; } = paths;
        internal MirrorPulseProductCatalog Catalog { get; } = catalog;
        internal static async Task<Fixture> OpenAsync()
        {
            string root = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "MirrorPulse-conflict-page-" + Guid.NewGuid().ToString("N"));
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
            return new(root, paths, await MirrorPulseProductCatalog.OpenAsync(paths));
        }
        internal Task SaveAsync(MirrorPulseConflictRecord record) => record.Source == MirrorPulseConflictSource.Upload
            ? Catalog.SaveUploadConflictAsync(record) : Catalog.SaveRemoteConflictProjectionAsync(record);
        public async ValueTask DisposeAsync()
        {
            await Catalog.DisposeAsync();
            string prefix = Path.GetFullPath(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "MirrorPulse-conflict-page-";
            if (!Path.GetFullPath(root).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Owned fixture escaped its temporary parent.");
            Directory.Delete(root, recursive: true);
        }
    }
}
