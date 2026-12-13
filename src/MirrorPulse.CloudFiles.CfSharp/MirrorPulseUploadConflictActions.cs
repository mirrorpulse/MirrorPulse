using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Applies explicit upload-conflict decisions while preserving CfSharp's journal authority.</summary>
[SupportedOSPlatform("windows10.0.16299")]
public sealed partial class MirrorPulseUploadConflictActions
{
    private readonly MirrorPulseProductCatalog _catalog;
    private readonly MirrorPulseCfSharpStateSession _state;
    private readonly CloudLocalChangeFeed _feed;
    private readonly MirrorPulseJournalUploadCompletion _completion;
    private readonly string _syncRootPath;
    private readonly MirrorPulseConflictCopyStore _copies;
    private readonly MirrorPulseRootRouter? _router;
    private readonly IMirrorPulseWorkerMutationTransport? _mutations;
    private readonly MirrorPulseConflictCenter? _conflictCenter;
    private readonly MirrorPulseInstanceScheduler? _scheduler;
    private readonly CloudFileSystem? _fileSystem;
    private readonly MirrorPulseNamespaceContentConfirmation? _contentConfirmation;
    private readonly MirrorPulseNamespaceExecutionSession? _namespaceExecution;
    private readonly MirrorPulseNamespaceActor? _namespaceActor;
    private readonly MirrorPulseNamespaceWorkAdmission? _namespaceWork;
    private readonly MirrorPulseConflictDeletionLocalCoordinator? _localDeletion;
    private readonly IMirrorPulseWorkerStatTransport? _stats;
    private readonly Func<InstanceId, bool> _mayDispatch;
    private readonly MirrorPulseConflictNotificationBridge? _conflictNotifications;
    private readonly MirrorPulseConflictRemoteCopyStore? _remoteCopies;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _announcedDeletionConflicts = new();

    public MirrorPulseUploadConflictActions(
        MirrorPulseProductCatalog catalog,
        MirrorPulseCfSharpStateSession state,
        CloudLocalChangeFeed feed,
        BackoffPolicy retryPolicy,
        MirrorPulseStoragePaths paths,
        MirrorPulseRootRouter? router = null,
        IMirrorPulseWorkerMutationTransport? mutations = null,
        MirrorPulseConflictCenter? conflictCenter = null,
        MirrorPulseInstanceScheduler? scheduler = null,
        CloudFileSystem? fileSystem = null,
        MirrorPulseNamespaceActor? namespaceActor = null,
        MirrorPulseNamespaceExecutionSession? namespaceExecution = null,
        MirrorPulseNamespaceWorkAdmission? namespaceWork = null,
        IMirrorPulseWorkerStatTransport? stats = null,
        Func<InstanceId, bool>? mayDispatch = null,
        MirrorPulseConflictNotificationBridge? conflictNotifications = null,
        IMirrorPulseWorkerRangeTransport? remoteRanges = null,
        IMirrorPulseWorkerDirectoryPageSource? remoteDirectories = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _completion = new MirrorPulseJournalUploadCompletion(feed, state, retryPolicy);
        _syncRootPath = Path.GetFullPath(paths.SyncRootPath);
        _copies = new MirrorPulseConflictCopyStore(paths);
        _router = router;
        _mutations = mutations;
        _conflictCenter = conflictCenter;
        _scheduler = scheduler;
        _fileSystem = fileSystem;
        _namespaceExecution = namespaceExecution;
        _namespaceActor = namespaceActor;
        _namespaceWork = namespaceWork;
        _stats = stats;
        _mayDispatch = mayDispatch ?? (_ => true);
        _conflictNotifications = conflictNotifications;
        if (stats is not null && remoteRanges is not null && remoteDirectories is not null)
            _remoteCopies = new(_copies, stats, remoteRanges, remoteDirectories);
        _contentConfirmation = router is null ? null : new(catalog, router, namespaceActor, namespaceExecution);
        if (fileSystem is not null && router is not null && namespaceActor is not null && namespaceExecution is not null &&
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            _localDeletion = new(fileSystem, catalog, router, namespaceActor, namespaceExecution, _copies);
    }

    public async ValueTask<MirrorPulseConflictResolution> ApplyAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        CancellationToken cancellationToken = default)
    {
        await using var admission = await RetainRootAsync(conflictId, action, cancellationToken).ConfigureAwait(false);
        return await RetryKeepRemoteProtectionLossAsync(ApplyOnceAsync).ConfigureAwait(false);

        ValueTask<MirrorPulseConflictResolution> ApplyOnceAsync() => _scheduler is null ?
            ApplyRetainedAsync(admission, action, null, cancellationToken) :
            _scheduler.RunAsync(admission.Conflict.InstanceId, token => ApplyRetainedAsync(admission, action, null, token), cancellationToken);
    }

    internal sealed class RootAdmission(MirrorPulseConflictRecord conflict, RootId? rootId,
        MirrorPulseNamespaceWorkAdmission.WorkLease? work, IAsyncDisposable? recovery) : IAsyncDisposable
    {
        internal MirrorPulseConflictRecord Conflict { get; } = conflict;
        internal RootId? RootId { get; } = rootId;
        public async ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref work, null)?.Dispose();
            var owned = Interlocked.Exchange(ref recovery, null);
            if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    // This phase uses only the Host catalog and root owner, never a captured SDK object.
    // Runtime may rotate the SDK while this admission waits for earlier root work.
    internal async ValueTask<RootAdmission> RetainRootAsync(Guid conflictId, MirrorPulseConflictAction action, CancellationToken token)
    {
        if (!Enum.IsDefined(action) || action == MirrorPulseConflictAction.Defer) throw new ArgumentOutOfRangeException(nameof(action));
        var conflict = await _catalog.ReadUploadConflictAsync(conflictId, token).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The upload conflict was not found.");
        Guid? keepRemote = Guid.TryParse(conflict.ChangeId, out var originalId) ?
            await _catalog.ReadConflictKeepRemoteOwnerAsync(originalId, token).ConfigureAwait(false) : null;
        if (!conflict.IsPending && (action != MirrorPulseConflictAction.KeepRemote || keepRemote is null))
            throw new InvalidOperationException("The upload conflict has already been resolved.");
        if (_router is null)
        {
            if (_namespaceWork is not null) throw new InvalidOperationException("Root admission requires the Host router.");
            return new(conflict, null, null, null);
        }
        var route = _router.ResolvePath(conflict.RelativePath);
        if (route.InstanceId != conflict.InstanceId) throw new InvalidDataException("The conflict route belongs to another instance.");
        var root = _router.GetRegistration(route.InstanceId, route.RootKey);
        if (_namespaceWork is null) return new(conflict, root.RootId, null, null);
        bool keepRemoteStarted = keepRemote is { } command &&
            await _catalog.ReadConflictKeepRemoteFileStartAsync(command, token).ConfigureAwait(false) is not null;
        bool pending = keepRemoteStarted || action == MirrorPulseConflictAction.Retry || Guid.TryParse(conflict.ChangeId, out var original) &&
            (await _catalog.ReadConflictDeletionOwnerAsync(original, token).ConfigureAwait(false) is not null ||
             await _catalog.ReadConflictLocalRemovalOwnerAsync(original, token).ConfigureAwait(false) is not null ||
             await _catalog.ReadConflictKeepBothOwnerAsync(original, token).ConfigureAwait(false) is not null);
        return pending ? new(conflict, root.RootId, null, await _namespaceWork.EnterPendingOperationAsync(root.RootId, token).ConfigureAwait(false)) :
            new(conflict, root.RootId, _namespaceWork.Enter([root.RootId]), null);
    }

    internal ValueTask<MirrorPulseConflictResolution> ApplyRetainedAsync(RootAdmission admission,
        MirrorPulseConflictAction action, ConflictRequestIntent? intent, CancellationToken token) =>
        ApplyAdmittedAsync(admission.Conflict, action, admission.RootId, intent, token);

    private async ValueTask<MirrorPulseConflictResolution> ApplyAdmittedAsync(MirrorPulseConflictRecord conflict,
        MirrorPulseConflictAction action, RootId? admittedRoot, ConflictRequestIntent? intent, CancellationToken cancellationToken)
    {
        Guid conflictId = conflict.ConflictId;
        var originalInstance = conflict.InstanceId;
        conflict = await _catalog.ReadUploadConflictAsync(conflictId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The admitted upload conflict disappeared.");
        if (intent is not null && (intent.Request.Action != action || conflict != intent.Original))
            throw new InvalidDataException("The upload conflict epoch changed after command admission.");
        if (action == MirrorPulseConflictAction.KeepBoth && intent?.Request.Side == MirrorPulseConflictPreservedSide.Local)
            action = MirrorPulseConflictAction.KeepRemote;
        if (conflict.InstanceId != originalInstance)
            throw new InvalidDataException("The conflict changed its admitted instance or root.");
        if (admittedRoot is { } retained)
        {
            var route = _router!.ResolvePath(conflict.RelativePath);
            if (route.InstanceId != originalInstance || _router.GetRegistration(route.InstanceId, route.RootKey).RootId != retained)
                throw new InvalidDataException("The conflict changed its admitted instance or root.");
        }
        if (Guid.TryParse(conflict.ChangeId, out Guid originalId) &&
            await _catalog.ReadConflictKeepRemoteOwnerAsync(originalId, cancellationToken).ConfigureAwait(false) is { } keepRemoteOwner)
        {
            if (intent is not null && intent.Request.CommandId != keepRemoteOwner) throw new ConflictChoiceBusyException();
            if (action != MirrorPulseConflictAction.KeepRemote)
                throw new InvalidOperationException("This original group already belongs to a retained KeepRemote decision.");
            return await ExecuteKeepRemoteOrReportPendingAsync(keepRemoteOwner, conflictId, admittedRoot, cancellationToken).ConfigureAwait(false);
        }
        if (!conflict.IsPending)
        {
            throw new InvalidOperationException("The upload conflict has already been resolved.");
        }
        var group = originalId != Guid.Empty ?
            await _catalog.ReadJournalCoalescingOwnerAsync(originalId, cancellationToken).ConfigureAwait(false) : null;
        if (originalId != Guid.Empty && await _catalog.ReadConflictKeepBothOwnerAsync(originalId, cancellationToken).ConfigureAwait(false) is { } bothOwner)
        {
            if (intent is not null && intent.Request.CommandId != bothOwner) throw new ConflictChoiceBusyException();
            if (action != MirrorPulseConflictAction.KeepBoth)
                throw new InvalidOperationException("This original group already belongs to a retained preservation decision.");
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
            return await ExecuteKeepBothAdmittedAsync(bothOwner, admittedRoot, cancellationToken).ConfigureAwait(false);
        }
        if (originalId != Guid.Empty && await _catalog.ReadConflictLocalRemovalOwnerAsync(originalId, cancellationToken).ConfigureAwait(false) is { } localOwner)
        {
            if (intent is not null && intent.Request.CommandId != localOwner) throw new ConflictChoiceBusyException();
            if (action != MirrorPulseConflictAction.DeleteLocal)
                throw new InvalidOperationException("This conflict already belongs to a retained local-only choice.");
            return await ExecuteLocalRemovalAdmittedAsync(localOwner, admittedRoot, cancellationToken).ConfigureAwait(false);
        }
        if (Guid.TryParse(conflict.ChangeId, out Guid deletionOriginal) &&
            await _catalog.ReadConflictDeletionOwnerAsync(deletionOriginal, cancellationToken).ConfigureAwait(false) is { } deletionOwner)
        {
            if (action != MirrorPulseConflictAction.DeleteRemote)
                throw new ConflictChoiceBusyException();
            return await ApplyExistingDeletionAsync(deletionOwner, conflict, admittedRoot, intent?.Request.CommandId, cancellationToken).ConfigureAwait(false);
        }
        if (intent is not null && action == MirrorPulseConflictAction.KeepBoth && _router is not null &&
            Directory.Exists(_router.ResolveUploadPath(conflict.InstanceId, _router.ResolvePath(conflict.RelativePath).RootKey,
                _router.ResolvePath(conflict.RelativePath).RelativePath)))
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
            var route = _router.ResolvePath(conflict.RelativePath);
            if (route.RelativePath.Length == 0 || route.InstanceId != conflict.InstanceId)
                throw new InvalidDataException("A snapshot requires an original child directory.");
            RequireKeepBothService();
            RequireKeepBothRoot(_router.GetRegistration(route.InstanceId, route.RootKey), admittedRoot);
            var request = intent.Request;
            string snapshot = await _namespaceExecution!.RunNormalUserOperationAsync(async () =>
            {
                string path = await _remoteCopies!.PreserveTreesAsync(request.CommandId, conflict, route.RootKey,
                    route.RelativePath, cancellationToken).ConfigureAwait(false);
                if (request.Destination is null) return path;
                await _copies.ExportAsync(conflict, MirrorPulseConflictPreservedSide.Remote,
                    path, request.Destination, cancellationToken).ConfigureAwait(false);
                return request.Destination;
            }).ConfigureAwait(false);
            // This archive proves preservation only. A directory still needs a namespace decision.
            await _catalog.SaveUserCommandAsync(new(request.CommandId, "keepboth", conflictId.ToString("D"), "preserved"),
                cancellationToken).ConfigureAwait(false);
            return new(request.CommandId, conflictId, action, snapshot, DateTimeOffset.UtcNow);
        }
        if (group is not null && action == MirrorPulseConflictAction.KeepRemote)
            return await PrepareKeepRemoteAdmittedAsync(conflict, group, admittedRoot, intent?.Request.CommandId, cancellationToken).ConfigureAwait(false);
        if (group is not null && action is not (MirrorPulseConflictAction.Retry or MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.KeepBoth or MirrorPulseConflictAction.DeleteRemote or MirrorPulseConflictAction.DeleteLocal))
            throw new NotSupportedException("This coalesced decision requires a complete local group operation; no original journal ID was acknowledged.");

        if (intent is not null && group is null &&
            action is MirrorPulseConflictAction.KeepBoth or MirrorPulseConflictAction.KeepRemote)
            throw new NotSupportedException("This decision requires a protected upload group.");
        if (intent is not null && group is null && action is MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.Retry)
        {
            if (originalId != conflictId || await _catalog.ReadMutationAsync(originalId, cancellationToken).ConfigureAwait(false) is not null ||
                action == MirrorPulseConflictAction.KeepLocal && string.IsNullOrWhiteSpace(conflict.RemoteRevision))
                throw new NotSupportedException("The selected upload requires an uncommitted original journal operation.");
            await using var read = await _state.OpenStore.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var original = await read.Operations.GetAsync(originalId, cancellationToken).ConfigureAwait(false);
            await read.RollbackAsync(cancellationToken).ConfigureAwait(false);
            if (original is null || action == MirrorPulseConflictAction.KeepLocal && original.Kind != CloudStateOperationKind.ContentUpdate)
                throw new NotSupportedException("KeepLocal needs the original pending file update.");
        }
        if (intent is not null && action == MirrorPulseConflictAction.DeleteLocal && _localDeletion is null)
            throw new NotSupportedException("A caller-owned local removal requires the protected deletion service.");
        string? preservedPath = null;
        if (!Enum.IsDefined(action) || action == MirrorPulseConflictAction.Defer)
            throw new ArgumentOutOfRangeException(nameof(action));
        Guid commandId = intent?.Request.CommandId ?? Guid.NewGuid();
        string actionName = action.ToString().ToLowerInvariant();
        await _catalog.SaveUserCommandAsync(new(commandId, actionName, conflictId.ToString("D"), "pending"), cancellationToken).ConfigureAwait(false);
        try
        {
            if (group is not null && action == MirrorPulseConflictAction.KeepBoth)
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                await PrepareKeepBothAdmittedAsync(commandId, conflict, group, admittedRoot, cancellationToken).ConfigureAwait(false);
                return await ExecuteKeepBothAdmittedAsync(commandId, admittedRoot, cancellationToken).ConfigureAwait(false);
            }
            if (action == MirrorPulseConflictAction.DeleteLocal && (_localDeletion is not null || group is not null))
            {
                await PrepareDeletionAdmittedAsync(commandId, conflict, group, admittedRoot, true, cancellationToken).ConfigureAwait(false);
                return await ExecuteLocalRemovalAdmittedAsync(commandId, admittedRoot, cancellationToken).ConfigureAwait(false);
            }
            if (action == MirrorPulseConflictAction.DeleteRemote)
            {
                await PrepareDeletionAdmittedAsync(commandId, conflict, group, admittedRoot, false, cancellationToken).ConfigureAwait(false);
                return await ExecuteDeletionAdmittedAsync(commandId, admittedRoot, cancellationToken).ConfigureAwait(false);
            }
            if (group is not null)
            {
                var originalExecution = await _catalog.ReadJournalCoalescingExecutionAsync(group.PlanId, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The original conflict group lost its execution.");
                if (action == MirrorPulseConflictAction.KeepLocal &&
                    (originalExecution.IsMoveOnly || originalExecution.Steps.Any(step => step.Kind == MirrorPulseCoalescingStepKind.VerifyUnchanged)))
                {
                    var content = await CaptureGroupKeepLocalContentAsync(group, admittedRoot, cancellationToken).ConfigureAwait(false);
                    _ = await _catalog.AuthorizeJournalCoalescingKeepLocalContentAsync(commandId, conflict.ConflictId,
                        content, cancellationToken).ConfigureAwait(false);
                }
                else
                    _ = await _catalog.AuthorizeJournalCoalescingRetryAsync(commandId, conflict.ConflictId,
                        action == MirrorPulseConflictAction.KeepLocal, cancellationToken).ConfigureAwait(false);
                if (_conflictCenter is not null)
                    await foreach (var resolved in ReadOriginalConflictEpochsAsync(conflict.InstanceId,
                        group.Members.Select(member => member.OperationId), cancellationToken).ConfigureAwait(false))
                        if (!resolved.IsPending)
                            _conflictCenter.Remove(resolved.ConflictId);
                foreach (var member in group.Members)
                    await _completion.PrepareRetryAsync(member.OperationId, cancellationToken).ConfigureAwait(false);
                return new(commandId, conflictId, action, null, DateTimeOffset.UtcNow);
            }
            switch (action)
            {
                case MirrorPulseConflictAction.KeepLocal:
                    if (intent is null) await AlignAcknowledgedRevisionAsync(conflict, cancellationToken).ConfigureAwait(false);
                    await _completion.PrepareRetryAsync(Guid.Parse(conflict.ChangeId), cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case MirrorPulseConflictAction.Retry:
                    await _completion.PrepareRetryAsync(Guid.Parse(conflict.ChangeId), cancellationToken)
                        .ConfigureAwait(false);
                    break;
                case MirrorPulseConflictAction.KeepBoth:
                    preservedPath = await PreserveLocalCopyAsync(conflict, cancellationToken)
                        .ConfigureAwait(false);
                    await _feed.AcknowledgeAsync(
                        [new CloudLocalChangeAcknowledgement(Guid.Parse(conflict.ChangeId), null)],
                        cancellationToken).ConfigureAwait(false);
                    break;
                case MirrorPulseConflictAction.KeepRemote:
                case MirrorPulseConflictAction.DeleteLocal:
                    DeleteLocalCopy(conflict);
                    await _feed.AcknowledgeAsync(
                        [new CloudLocalChangeAcknowledgement(Guid.Parse(conflict.ChangeId), null)],
                        cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action), action, null);
            }

            if (intent is not null && action is MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.Retry)
                return new(commandId, conflictId, action, null, DateTimeOffset.UtcNow);
            await _catalog.SetUploadConflictStatusAsync(conflictId, MirrorPulseConflictStatus.Resolved,
                cancellationToken).ConfigureAwait(false);
            string commandState = action is MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.Retry
                ? "pending" : "resolved";
            await _catalog.SaveUserCommandAsync(new(commandId, actionName, conflictId.ToString("D"), commandState), cancellationToken).ConfigureAwait(false);
            return new MirrorPulseConflictResolution(commandId, conflictId, action,
                preservedPath, DateTimeOffset.UtcNow);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await _catalog.SaveUserCommandAsync(new(commandId, actionName, conflictId.ToString("D"), "failed"), cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<MirrorPulseCoalescingContent> CaptureGroupKeepLocalContentAsync(MirrorPulseJournalCoalescingPlan group,
        RootId? admittedRoot, CancellationToken token)
    {
        if (_fileSystem is null || _router is null || _contentConfirmation is null)
            throw new NotSupportedException("Keeping local verification content requires the active Cloud Files owner.");
        var root = _router.GetRegistration(group.InstanceId, group.RootKey);
        using var admission = admittedRoot == root.RootId ? null : _namespaceWork?.Enter([root.RootId]);
        if (_namespaceExecution is null) return await CaptureAsync().ConfigureAwait(false);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            throw new PlatformNotSupportedException("Protected content capture requires Windows 11 version 24H2 or later.");
        return await _namespaceExecution.RunNormalUserOperationAsync(CaptureAsync).ConfigureAwait(false);

        async Task<MirrorPulseCoalescingContent> CaptureAsync()
        {
            string path = _router.ResolveUploadPath(group.InstanceId, group.RootKey, group.FinalPath);
            string relative = Path.GetRelativePath(_syncRootPath, path).Replace(Path.DirectorySeparatorChar, '/');
            var file = _fileSystem.GetFile(relative);
            var before = await file.InspectAsync(token).ConfigureAwait(false);
            if (!before.Exists || before.IsTombstone || before.ItemId != group.ItemId ||
                before.IsPlaceholder && before.ContentAvailability != CloudContentAvailability.FullyAvailable)
                throw new InvalidOperationException("Keeping local content requires the original logical item with resident local bytes.");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            var binding = await _contentConfirmation.CaptureUploadBindingAsync(file, await file.InspectAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            var content = new MirrorPulseCoalescingContent(stream.Length,
                Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), binding);
            var after = await file.InspectAsync(token).ConfigureAwait(false);
            if (after.ItemId != group.ItemId || after.Length != content.Length ||
                await _contentConfirmation.CaptureUploadBindingAsync(file, after, token).ConfigureAwait(false) != binding)
                throw new InvalidDataException("The authorized local object changed during content capture.");
            return content;
        }
    }

    private async ValueTask AlignAcknowledgedRevisionAsync(
        MirrorPulseConflictRecord conflict,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(conflict.RemoteRevision))
        {
            throw new InvalidOperationException("Keep-local requires a current remote revision.");
        }

        await using ICloudStateTransaction transaction = await _state.OpenStore
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        CloudItemState item = await transaction.Items.GetByRelativePathAsync(
            conflict.RelativePath, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The CfSharp item for the conflict was not found.");
        await transaction.Items.UpsertAsync(new CloudItemState(item.ItemId, item.RemoteId,
            item.RelativePath, item.Kind, conflict.RemoteRevision, item.LocalFileId,
            item.IsTombstone, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private ValueTask<string> PreserveLocalCopyAsync(
        MirrorPulseConflictRecord conflict,
        CancellationToken cancellationToken) => new(_copies.PreserveAsync(conflict,
            MirrorPulseConflictPreservedSide.Local, token => _copies.OpenLocalAsync(conflict, token), cancellationToken));

    private void DeleteLocalCopy(MirrorPulseConflictRecord conflict)
    {
        string path = ResolveLocalPath(conflict.RelativePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string ResolveLocalPath(string relativePath)
    {
        string candidate = Path.GetFullPath(Path.Combine(_syncRootPath,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = _syncRootPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The conflict path escaped the sync root.");
        }

        return candidate;
    }
}
