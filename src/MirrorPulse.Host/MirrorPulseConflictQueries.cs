using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Host;

internal static class MirrorPulseConflictQueries
{
    internal static async Task<MirrorPulseControlConflictList> ReadAsync(MirrorPulseProductCatalog catalog,
        ConflictListArguments arguments, CancellationToken token, MirrorPulseAdapterTopology? topology = null,
        MirrorPulseStoragePaths? paths = null,
        Func<MirrorPulseConflictRecord, CancellationToken, ValueTask<(bool CanDismiss, bool CanApplyDelete, bool CanCopyRemote)>>? readChoices = null,
        bool includeCopies = true,
        Func<MirrorPulseConflictRecord, MirrorPulseJournalCoalescingPlan?, CancellationToken, ValueTask<UploadConflictEvidence>>? readUpload = null)
    {
        var roots = topology?.Roots.ToLookup(root => root.InstanceId);
        MirrorPulseControlConflict Project(MirrorPulseConflictRecord record)
        {
            var candidates = roots?[record.InstanceId].Take(2).ToArray();
            var root = candidates is { Length: 1 } ? candidates[0] : null;
            return new(record.ConflictId.ToString("D"), record.InstanceId.ToString(),
                record.RelativePath, record.Reason.ToString(), record.Status.ToString(), record.Source.ToString(),
                record.LocalRevision, record.RemoteRevision, record.DetectedAt)
            {
                Snapshot = MirrorPulseProductCatalog.ConflictSnapshot(record),
                RootId = root?.RootId.ToString(),
                RootLabel = root?.Label,
                Enabled = root?.State == RootRegistrationState.Active &&
                    topology!.Instances.Any(item => item.InstanceId == record.InstanceId && item.Enabled)
            };
        }

        if (arguments.History)
        {
            if (arguments.ConflictId is not null || arguments.OperationId is not null)
                throw new ArgumentException("Select either a history page or an individual operation.");
            var history = await catalog.ReadConflictHistoryAsync(arguments.Limit ?? 100, arguments.Cursor, token).ConfigureAwait(false);
            return new(history.Items.Select(item => Project(item.Intent.Original) with
            {
                Operation = item.Result,
                Status = item.State,
                OperationAction = item.Intent.Request.Action.ToString()
            }).ToArray(), history.NextCursor);
        }
        if (arguments.OperationId is not null && arguments.ConflictId is null)
            throw new ArgumentException("An operation requires its original conflict ID.");
        if (arguments.ConflictId is not { } id)
        {
            var page = await catalog.ReadPendingConflictPageAsync(arguments.Limit ?? 100, arguments.Cursor, token).ConfigureAwait(false);
            return new(page.Items.Select(Project).ToArray(), page.NextCursor);
        }
        if (id == Guid.Empty || arguments.Cursor is not null || arguments.Limit is not (null or 1))
            throw new ArgumentException("Select a single conflict without a cursor.");
        var latest = arguments.OperationId is { } operationId
            ? await catalog.ReadConflictRequestAsync(operationId, token).ConfigureAwait(false)
            : await catalog.ReadLatestConflictRequestAsync(id, token).ConfigureAwait(false);
        if (arguments.OperationId is not null && latest?.Intent.Request.ConflictId != id) return new([]);
        var pending = arguments.OperationId is null ? await catalog.FindPendingConflictAsync(id, token).ConfigureAwait(false) : null;
        var conflict = pending ?? latest?.Intent.Original;
        if (conflict is null) return new([]);
        var detail = Project(conflict);
        var actions = new List<string>();
        bool directory = latest?.Result.ErrorCode == "DirectoryPreservedDecisionRequired";
        bool upload = conflict.Source == MirrorPulseConflictSource.Upload;
        if (detail.Enabled && pending is not null && latest is not { Terminal: false })
        {
            if (!upload)
            {
                if (conflict.Source == MirrorPulseConflictSource.CfSharpRemote && readChoices is not null)
                {
                    try
                    {
                        var choices = await readChoices(conflict, token).ConfigureAwait(false);
                        if (choices.CanDismiss) actions.Add("KeepLocal");
                        if (choices.CanApplyDelete) actions.Add("KeepRemote");
                        if (choices.CanCopyRemote) actions.Add("KeepBoth");
                    }
                    catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException)
                    {
                        // A missing runtime must not hide the product's retained copies.
                        actions.Clear();
                    }
                }
            }
            else if (Guid.TryParse(conflict.ChangeId, out var original) && original != Guid.Empty)
            {
                if (await catalog.ReadConflictDeletionOwnerAsync(original, token).ConfigureAwait(false) is { } owner)
                {
                    if (await catalog.IsCurrentDeletionChoiceAsync(owner, conflict, token).ConfigureAwait(false))
                        actions.Add("DeleteRemote");
                }
                else if (await catalog.ReadConflictLocalRemovalOwnerAsync(original, token).ConfigureAwait(false) is null &&
                    await catalog.ReadConflictKeepRemoteOwnerAsync(original, token).ConfigureAwait(false) is null &&
                    await catalog.ReadConflictKeepBothOwnerAsync(original, token).ConfigureAwait(false) is null)
                {
                    var group = await catalog.ReadJournalCoalescingOwnerAsync(original, token).ConfigureAwait(false);
                    UploadConflictEvidence evidence = default;
                    if (readUpload is not null)
                    {
                        try { evidence = await readUpload(conflict, group, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or
                            UnauthorizedAccessException or KeyNotFoundException)
                        {
                            // Keep retained copies readable when live journal evidence is unavailable.
                        }
                    }
                    directory |= evidence.Directory;
                    if (evidence.Present)
                    {
                        bool versioned = !string.IsNullOrWhiteSpace(conflict.RemoteRevision);
                        if (group is not null || original == id && await catalog.ReadMutationAsync(original, token).ConfigureAwait(false) is null)
                        {
                            actions.Add("Retry");
                            if (!directory && versioned && (group is not null || evidence.ContentUpdate)) actions.Add("KeepLocal");
                        }
                        if (directory)
                        {
                            if (versioned && evidence.Bound) actions.Add("KeepBoth");
                        }
                        else if (evidence.Bound)
                        {
                            if (group is not null && versioned) actions.AddRange(["KeepRemote", "KeepBoth"]);
                            actions.Add("DeleteLocal");
                            if (versioned) actions.Add("DeleteRemote");
                        }
                    }
                }
            }
        }
        // Operation detail projects a historical snapshot. It never queried the current pending row.
        string? blockReason = arguments.OperationId is not null ? "ConflictHistoryReadOnly" :
            pending is null ? "ConflictNoLongerPending" :
            !detail.Enabled ? "ConflictDeploymentUnavailable" :
            latest is { Terminal: false } ? "ConflictAlreadyOwned" :
            actions.Count != 0 ? null : upload ? "ConflictOriginalUnavailable" : "ConflictRemoteEvidenceUnavailable";
        // Only detail resolves capabilities. Paging must never dispatch one Worker
        // request per row or imply that an empty projection permits a choice.
        var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in Enum.GetValues<MirrorPulseConflictAction>())
        {
            string name = action.ToString();
            if (action == MirrorPulseConflictAction.Defer || actions.Contains(name)) continue;
            string? unavailable = blockReason is "ConflictHistoryReadOnly" or "ConflictNoLongerPending" or "ConflictDeploymentUnavailable" or "ConflictAlreadyOwned"
                ? blockReason : null;
            blocked.Add(name, unavailable ?? (action switch
            {
                MirrorPulseConflictAction.Retry or MirrorPulseConflictAction.DeleteLocal or
                    MirrorPulseConflictAction.DeleteRemote when !upload => "ConflictUploadRequired",
                _ when !upload => "ConflictRemoteEvidenceUnavailable",
                MirrorPulseConflictAction.DeleteLocal or MirrorPulseConflictAction.DeleteRemote or
                    MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.KeepRemote when directory => "ConflictDirectoryUnsupported",
                MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.DeleteRemote or
                    MirrorPulseConflictAction.KeepRemote or MirrorPulseConflictAction.KeepBoth
                    when string.IsNullOrWhiteSpace(conflict.RemoteRevision) => "ConflictRemoteRevisionRequired",
                _ => blockReason ?? "ConflictOriginalUnavailable"
            }));
        }
        var copies = new List<MirrorPulseConflictCopyInfo>();
        if (includeCopies && paths is not null)
        {
            var store = new MirrorPulseConflictCopyStore(paths);
            foreach (var side in new[] { MirrorPulseConflictPreservedSide.Local, MirrorPulseConflictPreservedSide.Remote })
            {
                foreach (var scope in new Guid?[] { latest?.CommandId, null }.Distinct())
                {
                    var copy = await store.DescribeAsync(conflict, side, scope, token).ConfigureAwait(false);
                    if (copy is not null) copies.Add(new(side.ToString(), copy.Value.Path, copy.Value.Manifest.Length, copy.Value.Manifest.Sha256!));
                }
            }
        }
        return new([detail with
        {
            Status = pending is not null ? "Pending" : latest!.State,
            CanCancel = latest?.State == "queued", OperationAction = latest?.Intent.Request.Action.ToString(),
            Operation = latest?.Result, Copies = copies.ToArray(), Actions = actions.ToArray(),
            Snoozed = await catalog.IsConflictSnoozedAsync(id, token).ConfigureAwait(false),
            ActionBlockReason = blockReason, BlockedActions = blocked,
            DirectoryArchive = directory,
            PreservedSide = actions.Contains("KeepBoth") ? "Remote" : null,
            PreservedSides = actions.Contains("KeepBoth") ? upload && actions.Contains("KeepRemote") ? ["Remote", "Local"] : ["Remote"] : []
        }]);
    }
}
