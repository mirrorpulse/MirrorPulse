using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private sealed class ConflictService(MirrorPulseHostApplication owner)
    {
        internal Task<MirrorPulseControlConflictList> ReadConflictsAsync(
            ConflictListArguments arguments, CancellationToken cancellationToken) =>
            MirrorPulseConflictQueries.ReadAsync(owner._catalog, arguments, cancellationToken, owner._topology, owner._paths, owner._session.ReadRemoteChoicesAsync,
                readUpload: owner._session.ReadUploadEvidenceAsync);

        internal async Task<MirrorPulseAppStatusResponse> SnoozeConflictAsync(
            Guid conflictId,
            CancellationToken cancellationToken)
        {
            if (await owner._catalog.FindPendingConflictAsync(conflictId, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new FileNotFoundException("The pending conflict notification was not found.");
            }

            await owner._catalog.SetConflictSnoozedAsync(conflictId, true, cancellationToken)
                .ConfigureAwait(false);
            return await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        internal async Task<MirrorPulseAppStatusResponse> SubmitConflictAsync(ConflictResolveArguments arguments, CancellationToken token)
        {
            var commandId = arguments.CommandId ?? Guid.NewGuid();
            var retained = await owner._catalog.ReadConflictRequestAsync(commandId, token).ConfigureAwait(false);
            string? snapshot = arguments.ExpectedSnapshot;
            // Existing operations retain their original choice even when the live row is gone.
            // Only new choices are subject to current availability.
            if (retained is null)
            {
                if (arguments.Action is MirrorPulseConflictAction.DeleteLocal or MirrorPulseConflictAction.DeleteRemote &&
                    (!arguments.ConfirmedDeletion || snapshot is null || arguments.CommandId is null))
                    return await RejectAsync("ConflictDeletionConfirmationRequired").ConfigureAwait(false);
                var page = await MirrorPulseConflictQueries.ReadAsync(owner._catalog, new(1, ConflictId: arguments.ConflictId),
                    token, owner._topology, owner._paths, owner._session.ReadRemoteChoicesAsync, includeCopies: false, readUpload: owner._session.ReadUploadEvidenceAsync).ConfigureAwait(false);
                var current = page.Items.SingleOrDefault();
                if (current is null) return await RejectAsync("ConflictNoLongerPending").ConfigureAwait(false);
                if (snapshot is not null && snapshot != current.Snapshot)
                    return await RejectAsync("ConflictSnapshotChanged").ConfigureAwait(false);
                if (current.Actions?.Contains(arguments.Action.ToString(), StringComparer.Ordinal) != true)
                    return await RejectAsync(current.BlockedActions?.GetValueOrDefault(arguments.Action.ToString()) ??
                        current.ActionBlockReason ?? "ConflictNotApplicable").ConfigureAwait(false);
                snapshot = current.Snapshot;
            }
            var side = arguments.PreservedSide;
            if (arguments.Action == MirrorPulseConflictAction.KeepBoth)
            {
                if (retained is null && arguments.PreservedPath is { } destination)
                    new MirrorPulseConflictCopyStore(owner._paths).ValidateExportPath(destination);
                if (side is null)
                {
                    var conflict = retained?.Intent.Original ?? await owner._catalog.FindPendingConflictAsync(arguments.ConflictId, token).ConfigureAwait(false);
                    if (conflict?.Source == MirrorPulseConflictSource.CfSharpRemote &&
                        (retained is null || retained.Intent.Request.Side == MirrorPulseConflictPreservedSide.Remote))
                        side = MirrorPulseConflictPreservedSide.Remote;
                }
            }
            var request = new ConflictRequest(commandId, arguments.ConflictId, arguments.Action, side, arguments.PreservedPath);
            MirrorPulseConflictCommandResult command;
            try
            {
                command = await owner._conflictCommands.SubmitAsync(request, snapshot, token).ConfigureAwait(false);
            }
            catch (ConflictSnapshotChangedException)
            {
                return await RejectAsync("ConflictSnapshotChanged").ConfigureAwait(false);
            }
            catch (ConflictChoiceBusyException)
            {
                return await RejectAsync("ConflictAlreadyOwned").ConfigureAwait(false);
            }
            return (await owner.ReadStatusAsync(token).ConfigureAwait(false)) with { ConflictCommand = command };

            async Task<MirrorPulseAppStatusResponse> RejectAsync(string reason) =>
                (await owner.ReadStatusAsync(token).ConfigureAwait(false)) with
                {
                    ConflictCommand = new(commandId, arguments.ConflictId, "failed", ErrorCode: reason)
                };
        }

        internal async Task<MirrorPulseConflictCommandResult> ResolveConflictCoreAsync(ConflictRequestIntent intent,
            CancellationToken cancellationToken)
        {
            Guid conflictId = intent.Request.ConflictId;
            var action = intent.Request.Action;
            if (intent.Original.Source != MirrorPulseConflictSource.Upload &&
                action is MirrorPulseConflictAction.DeleteRemote or MirrorPulseConflictAction.DeleteLocal or MirrorPulseConflictAction.Retry)
                throw new NotSupportedException("This action requires an original upload journal entry.");
            MirrorPulseConflictCommandResult command;
            if (intent.Original.Source == MirrorPulseConflictSource.Upload)
            {
                MirrorPulseConflictResolution resolution = await owner._session.ApplyUploadConflictAsync(conflictId, action, intent, cancellationToken)
                    .ConfigureAwait(false);
                MirrorPulseUserCommandRecord record = await owner._catalog.ReadUserCommandAsync(resolution.ResolutionId, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The conflict command outcome was not persisted.");
                command = record.State == "preserved"
                    ? new(resolution.ResolutionId, conflictId, "failed", resolution.PreservedPath, "DirectoryPreservedDecisionRequired")
                    : new(resolution.ResolutionId, conflictId, record.State, resolution.PreservedPath);
                if (command.State == "resolved") owner._conflictCenter.Remove(conflictId);
            }
            else
            {
                MirrorPulseRemoteConflictActionOutcome outcome =
                    await owner._session.ApplyRemoteConflictAsync(conflictId, action, owner._catalog,
                        intent, cancellationToken).ConfigureAwait(false);
                if (outcome.Resolved)
                {
                    owner._conflictCenter.Remove(conflictId);
                }
                command = new(outcome.CommandId, conflictId, outcome.Resolved ? "resolved" : outcome.CommandQueued ? "pending" : "failed",
                    outcome.PreservedPath, !outcome.Resolved && !outcome.CommandQueued ? "ConflictApplyFailed" : null);
            }

            return command;
        }
    }
}
