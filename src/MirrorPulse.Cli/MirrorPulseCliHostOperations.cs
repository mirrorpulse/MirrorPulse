using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

public interface IMirrorPulseCliHostOperations
{
    Task EnsureStartedAsync(CancellationToken cancellationToken);

    Task<int> RunHostCommandAsync(
        string action,
        bool json,
        TextWriter output,
        TextWriter errorWriter,
        CancellationToken cancellationToken);
}

/// <summary>Executes a parsed non-lifecycle command through the Host control contract.</summary>
public interface IMirrorPulseCliCommandOperations
{
    Task<int> RunCommandAsync(
        MirrorPulseCliCommand command,
        bool json,
        TextWriter output,
        TextWriter errorWriter,
        CancellationToken cancellationToken);
}

public static class MirrorPulseCliHostPathResolver
{
    public static MirrorPulseHostStartupOptions CreateDefault(bool developerMode)
    {
        string siblingHost = Path.Combine(AppContext.BaseDirectory, "MirrorPulse.Host.exe");
        string packagedHost = Path.Combine(AppContext.BaseDirectory, "host", "MirrorPulse.Host.exe");
        string? explicitHost = Environment.GetEnvironmentVariable("MIRRORPULSE_HOST_PATH");
        bool developer = developerMode ||
            string.Equals(Environment.GetEnvironmentVariable("MIRRORPULSE_DEVELOPER_MODE"),
                "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Environment.GetEnvironmentVariable("MIRRORPULSE_DEVELOPER_MODE"),
                "true", StringComparison.OrdinalIgnoreCase);

        return new MirrorPulseHostStartupOptions
        {
            InstalledHostPath = !developer && File.Exists(siblingHost)
                ? siblingHost
                : !developer && File.Exists(packagedHost) ? packagedHost : null,
            DevelopmentHostPath = explicitHost ?? siblingHost,
            DeveloperMode = developer
        };
    }
}

public sealed partial class MirrorPulseCliHostOperations : IMirrorPulseCliHostOperations,
    IMirrorPulseCliCommandOperations, IAsyncDisposable
{
    private static readonly ProductText EnglishText = ProductText.Select("en-US", []);
    private readonly TextReader? _input;
    private readonly Func<CancellationToken, Task<MirrorPulseCliSecret>>? _prompt;
    private readonly TimeSpan _exitTimeout;
    private readonly MirrorPulseHostStartupCoordinator _startup;
    private readonly MirrorPulseControlClient _client;

    public MirrorPulseCliHostOperations(MirrorPulseHostStartupOptions options, MirrorPulseControlClient? client = null,
        TimeSpan? requestTimeout = null, TextReader? input = null,
        Func<CancellationToken, Task<MirrorPulseCliSecret>>? prompt = null)
    {
        _input = input;
        _prompt = prompt;
        _exitTimeout = requestTimeout ?? TimeSpan.FromSeconds(30);
        _startup = new MirrorPulseHostStartupCoordinator(options: requestTimeout is { } start
            ? options with { StartTimeout = start } : options);
        var settings = new MirrorPulseControlClientOptions { GetExpectedHostExecutablePath = _startup.ResolveExecutablePath };
        _client = client ?? new MirrorPulseControlClient(requestTimeout is { } timeout
            ? settings with { RequestTimeout = timeout, ConnectTimeout = TimeSpan.FromMilliseconds(Math.Min(timeout.TotalMilliseconds, int.MaxValue)) } : settings);
    }

    public async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        await _startup.EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        _ = await _client.WaitForHostReadyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> RunHostCommandAsync(
        string action,
        bool json,
        TextWriter output,
        TextWriter errorWriter,
        CancellationToken cancellationToken)
    {
        try
        {
            ProductText text = (output as LocalizedOutput)?.Text ?? EnglishText;
            if (action.Equals("backup", StringComparison.OrdinalIgnoreCase))
            {
                await _startup.BackupCatalogAsync(cancellationToken).ConfigureAwait(false);
                await MirrorPulseCliOutputFormatter.WriteDataAsync(new { CatalogBackupVerified = true },
                    text.Locale.Value == "en-US" ? MirrorPulseHostStartupCoordinator.BackupComplete :
                        text.Get("Startup.BackupComplete") + " " + text.LeftToRight("product.db.recovery-*.backup"),
                    json, output, cancellationToken).ConfigureAwait(false);
                return MirrorPulseControlExitCodes.Success;
            }
            MirrorPulseHostStatus status = action.ToLowerInvariant() switch
            {
                "status" => await _client.GetHostStatusAsync(cancellationToken).ConfigureAwait(false),
                "start" => await StartAsync(cancellationToken).ConfigureAwait(false),
                "stop" => await _client.StopHostAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false),
                "restart" => await RestartAsync(cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown Host action '{action}'.")
            };
            if (action.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                await MirrorPulseHostExit.WaitAsync(status.ProcessId, _exitTimeout, cancellationToken).ConfigureAwait(false);
            }

            string human = text.Format("Cli.HostProcess", text.LeftToRight(status.State.ToString()), status.ProcessId, text.LeftToRight(status.ControlPipeName));
            await MirrorPulseCliOutputFormatter.WriteDataAsync(
                status, human, json, output, cancellationToken).ConfigureAwait(false);
            return MirrorPulseControlExitCodes.Success;
        }
        catch (MirrorPulseControlException exception)
        {
            return await MirrorPulseCliHostOperationsError.WriteAsync(exception.Error, json, errorWriter, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            await MirrorPulseCliOutputFormatter.WriteErrorAsync(
                MirrorPulseControlExitCodes.Validation, "mp.cli.validation", "Invalid command arguments. See mp --help.",
                json, errorWriter, cancellationToken).ConfigureAwait(false);
            return MirrorPulseControlExitCodes.Validation;
        }
    }

    private async Task<MirrorPulseHostStatus> RestartAsync(CancellationToken cancellationToken)
    {
        var previous = await _client.RestartHostAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await MirrorPulseHostExit.WaitAsync(previous.ProcessId, _exitTimeout, cancellationToken).ConfigureAwait(false);
        await _startup.EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        var current = await _client.WaitForHostReadyAsync(cancellationToken).ConfigureAwait(false);
        if (current.ProcessId == previous.ProcessId || !current.CanRestart)
        {
            throw new MirrorPulseControlException(new ControlError(
                MirrorPulseControlErrorCodes.HostStartFailed,
                "Restart did not return a different Host process ready to handle commands.",
                MirrorPulse.Core.Contracts.ErrorCategory.Native, retryable: true));
        }
        return current;
    }

    public async ValueTask DisposeAsync() => await _startup.DisposeAsync().ConfigureAwait(false);

    public async Task<int> RunCommandAsync(
        MirrorPulseCliCommand command,
        bool json,
        TextWriter output,
        TextWriter errorWriter,
        CancellationToken cancellationToken)
    {
        try
        {
            ProductText text = (output as LocalizedOutput)?.Text ?? EnglishText;
            if (command.Name.ToLowerInvariant() is "sync pin" or "sync free-space")
                return await RunBackgroundAsync(command, text, json, output, cancellationToken).ConfigureAwait(false);
            if (command.Name.ToLowerInvariant() is "sync refresh" or "adapter install" or "adapter update" or "diagnostics" &&
                !HasFlag(command.Arguments, "preview") &&
                (HasFlag(command.Arguments, "wait") || HasFlag(command.Arguments, "detach") ||
                    GetOptionalOption(command.Arguments, "operation-id") is not null))
                return await RunBackgroundAsync(command, text, json, output, cancellationToken).ConfigureAwait(false);

            object result;
            string human;
            int exitCode = MirrorPulseControlExitCodes.Success;
            switch (command.Path[0].ToLowerInvariant(),
                command.Path.Count > 1 ? command.Path[1].ToLowerInvariant() : string.Empty)
            {
                case ("status", _):
                case ("sync", "status"):
                    result = await _client.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                    human = FormatStatus((MirrorPulseAppStatusResponse)result, text);
                    break;
                case ("sync", "blocked"):
                    if (!int.TryParse(GetOptionalOption(command.Arguments, "limit") ?? "50",
                            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int blockedLimit) ||
                        blockedLimit is < 1 or > 100)
                        throw new ArgumentException("The page size must be between 1 and 100.");
                    var blockedPage = await _client.GetBlockedOperationsAsync(
                        new(blockedLimit, GetOptionalOption(command.Arguments, "cursor")), cancellationToken).ConfigureAwait(false);
                    result = blockedPage;
                    human = text.Format("Cli.BlockedTotal", blockedPage.Total) +
                        string.Concat(blockedPage.Items.Select(row => Environment.NewLine +
                            $"{text.LeftToRight(row.OperationId.ToString("D"))} · {row.Reason} · {text.LeftToRight(row.RelativePath)}")) +
                        (blockedPage.NextCursor is { } nextBlocked ?
                            Environment.NewLine + text.Format("Cli.NextCursor", text.LeftToRight(nextBlocked)) : string.Empty);
                    break;
                case ("sync", "refresh"):
                    result = await _client.RefreshAsync(HasFlag(command.Arguments, "force"), cancellationToken)
                        .ConfigureAwait(false);
                    human = FormatStatus((MirrorPulseAppStatusResponse)result, text);
                    break;
                case ("adapter", "list"):
                    result = await _client.GetAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
                    result = FilterTopology((MirrorPulseControlTopology)result, command.Arguments);
                    human = FormatTopology((MirrorPulseControlTopology)result, text);
                    break;
                case ("adapter", "review"):
                case ("adapter", "trust"):
                case ("adapter", "publishers"):
                case ("adapter", "revoke"):
                    (result, human) = await RunPublisherCommandAsync(command, text, cancellationToken).ConfigureAwait(false);
                    break;
                case ("adapter", "install"):
                case ("adapter", "update"):
                    string packagePath = Path.GetFullPath(GetRequiredValue(command.Arguments, "package", 0,
                        "Supply an Adapter package path."));
                    var packageReview = await _client.ReviewAdapterAsync(new(packagePath), cancellationToken).ConfigureAwait(false);
                    result = await _client.InstallReviewedAsync(packagePath, packageReview.PackageSha256, cancellationToken).ConfigureAwait(false);
                    human = text.Format(command.Name == "adapter update" ? "Cli.AdapterUpdated" : "Cli.AdapterInstalled",
                        text.LeftToRight(((MirrorPulseAppStatusResponse)result).InstalledAdapterId ?? string.Empty));
                    break;
                case ("adapter", "remove"):
                case ("adapter", "uninstall"):
                    string adapterId = GetRequiredOption(command.Arguments, "adapter-id");
                    result = await _client.RemoveAdapterAsync(adapterId,
                        GetOptionalOption(command.Arguments, "install-id"),
                        HasFlag(command.Arguments, "purge"), cancellationToken).ConfigureAwait(false);
                    human = text.Format("Cli.AdapterRemoved", text.LeftToRight(adapterId));
                    break;
                case ("instance", "list"):
                    result = await _client.GetInstancesAsync(cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    result = FilterTopology((MirrorPulseControlTopology)result, command.Arguments);
                    human = FormatTopology((MirrorPulseControlTopology)result, text);
                    break;
                case ("root", "list"):
                    if (command.Arguments.Count != 0) throw new ArgumentException("root list does not accept command arguments.");
                    IReadOnlyList<MirrorPulseControlRootStatus> roots = await _client.GetRootsAsync(cancellationToken).ConfigureAwait(false);
                    result = roots;
                    human = roots.Count == 0 ? text.Get("Cli.NoRoots") : string.Join(Environment.NewLine,
                        roots.Select(root => $"{root.Root.Label} · {root.SyncState} · {root.Root.RootId}" +
                            (root.PendingRename is { } pending ? $" · {pending.SourceName} -> {pending.TargetName} ({pending.Phase}) · {pending.OperationId}" : string.Empty) +
                            (root.NamespaceReady == false ? $" · {root.NamespaceRecoveryCode ?? "NamespaceRecoveryRequired"}" +
                                (root.NamespaceRecoveryOperationId is { } recoveryOperation ? $" · {recoveryOperation:D}" : string.Empty) : string.Empty)));
                    break;
                case ("root", "prepare-rename"):
                    if (command.Arguments.Count != 2 || !Guid.TryParse(command.Arguments[0], out Guid rootId) || rootId == Guid.Empty)
                        throw new ArgumentException("root prepare-rename requires a root ID and one Label.");
                    var rootRename = await _client.PrepareRootRenameAsync(rootId, command.Arguments[1], cancellationToken).ConfigureAwait(false);
                    result = rootRename;
                    human = text.Format("Cli.RootRenamePrepared", text.LeftToRight(rootRename.OperationId.ToString()),
                        rootRename.SourceName, rootRename.TargetName);
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("inspect", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count is < 1 or > 2 ||
                        command.Arguments.Count == 2 && !command.Arguments[1].Equals("--directory", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("namespace member inspect requires a relative path and optional --directory.");
                    var inspection = await _client.InspectNamespaceMemberAsync(command.Arguments[0],
                        command.Arguments.Count == 2, cancellationToken).ConfigureAwait(false);
                    result = inspection;
                    human = text.Format("Cli.MemberInspection", text.LeftToRight(inspection.MemberId.ToString("D")),
                        text.LeftToRight(inspection.RelativePath), text.LeftToRight(inspection.ActualParentMemberId?.ToString("D") ?? ""),
                        text.LeftToRight(inspection.ContentAvailability ?? ""), text.LeftToRight(inspection.PinState ?? ""));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("tree", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid treeMember) || treeMember == Guid.Empty)
                        throw new ArgumentException("namespace member tree requires one non-empty member ID.");
                    var tree = await _client.GetNamespaceMemberTreeAsync(treeMember, cancellationToken).ConfigureAwait(false);
                    result = tree;
                    human = text.Format("Cli.MemberSubtree", tree.Count);
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("prepare-move", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count is not (3 or 5) ||
                        !Guid.TryParse(command.Arguments[0], out Guid sourceMember) || sourceMember == Guid.Empty ||
                        !Guid.TryParse(command.Arguments[1], out Guid targetParent) || targetParent == Guid.Empty ||
                        string.IsNullOrWhiteSpace(command.Arguments[2]) || command.Arguments[2].Contains('/') || command.Arguments[2].Contains('\\'))
                        throw new ArgumentException("namespace member prepare-move requires member ID, parent ID and one child name, with optional --operation-id GUID.");
                    Guid prepareOperation = Guid.NewGuid();
                    if (command.Arguments.Count == 5 &&
                        (!command.Arguments[3].Equals("--operation-id", StringComparison.OrdinalIgnoreCase) ||
                        !Guid.TryParse(command.Arguments[4], out prepareOperation) || prepareOperation == Guid.Empty))
                        throw new ArgumentException("--operation-id requires a non-empty GUID.");
                    var preparation = await _client.PrepareNamespaceMemberMoveAsync(prepareOperation, sourceMember,
                        targetParent, command.Arguments[2], cancellationToken).ConfigureAwait(false);
                    result = preparation;
                    human = text.Format("Cli.MemberMovePrepared", text.LeftToRight(preparation.OperationId.ToString("D")),
                        text.LeftToRight(preparation.SourceRelativePath), text.LeftToRight(preparation.TargetRelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("move", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid moveOperation) || moveOperation == Guid.Empty)
                        throw new ArgumentException("namespace member move requires one non-empty operation ID.");
                    MirrorPulseControlNamespaceMemberMoveResult move = await _client.ExecuteNamespaceMemberMoveAsync(
                        moveOperation, cancellationToken).ConfigureAwait(false);
                    result = move;
                    human = text.Format("Cli.MemberMoveCommitted", text.LeftToRight(move.OperationId.ToString("D")), text.LeftToRight(move.RelativePath)) +
                        (move.RequiresSubtreeReconciliation ? " · " + text.Get("Cli.SubtreePending") : string.Empty);
                    break;
                case ("namespace", "transfer") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("prepare", StringComparison.OrdinalIgnoreCase) || command.Path[2].Equals("move", StringComparison.OrdinalIgnoreCase)):
                    var (transferId, transferSource, transferParent, transferName) = MirrorPulseTransferCliArguments.ParsePlacement(command.Arguments);
                    var placement = await (command.Path[2].Equals("prepare", StringComparison.OrdinalIgnoreCase)
                        ? _client.PrepareNamespaceTransferAsync(transferId, transferSource, transferParent, transferName, cancellationToken)
                        : _client.MoveNamespaceTransferAsync(transferId, transferSource, transferParent, transferName, cancellationToken)).ConfigureAwait(false);
                    result = placement; human = MirrorPulseTransferCliArguments.Format(placement, text);
                    break;
                case ("namespace", "transfer") when command.Path.Count > 2 && command.Path[2].Equals("resume", StringComparison.OrdinalIgnoreCase):
                    var resumedTransfer = await _client.ResumeNamespaceTransferAsync(MirrorPulseTransferCliArguments.ParseId(command.Arguments, "operation"),
                        cancellationToken).ConfigureAwait(false);
                    result = resumedTransfer; human = MirrorPulseTransferCliArguments.Format(resumedTransfer, text);
                    break;
                case ("namespace", "transfer") when command.Path.Count > 2 && command.Path[2].Equals("status", StringComparison.OrdinalIgnoreCase):
                    Guid transferOperation = MirrorPulseTransferCliArguments.ParseId(command.Arguments, "operation");
                    var transferStatus = await _client.GetNamespaceTransferStatusAsync(transferOperation, cancellationToken).ConfigureAwait(false);
                    result = transferStatus; human = MirrorPulseTransferCliArguments.Format(transferStatus, text);
                    break;
                case ("namespace", "transfer") when command.Path.Count > 2 && command.Path[2].Equals("list", StringComparison.OrdinalIgnoreCase):
                    Guid transferRoot = MirrorPulseTransferCliArguments.ParseId(command.Arguments, "root");
                    var transfers = await _client.GetNamespaceTransfersAsync(transferRoot, cancellationToken).ConfigureAwait(false);
                    result = transfers; human = transfers.Entries.Count == 0 ? text.Get("Cli.NoTransfers") :
                        string.Join(Environment.NewLine, transfers.Entries.Select(entry => MirrorPulseTransferCliArguments.Format(entry, text)));
                    break;
                case ("namespace", "remote") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("delete-status", StringComparison.OrdinalIgnoreCase) ||
                    command.Path[2].Equals("recover-delete", StringComparison.OrdinalIgnoreCase)):
                    Guid deleteCommand = MirrorPulseRemoteDeleteCliArguments.ParseCommand(command.Arguments);
                    var deleteStatus = command.Path[2].Equals("recover-delete", StringComparison.OrdinalIgnoreCase)
                        ? await _client.RecoverNamespaceRemoteDeleteAsync(deleteCommand, cancellationToken).ConfigureAwait(false)
                        : await _client.GetNamespaceRemoteDeleteStatusAsync(deleteCommand, cancellationToken).ConfigureAwait(false);
                    result = deleteStatus; human = MirrorPulseRemoteDeleteCliArguments.Format(deleteStatus, text);
                    break;
                case ("namespace", "remote") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("update-status", StringComparison.OrdinalIgnoreCase) ||
                    command.Path[2].Equals("recover-update", StringComparison.OrdinalIgnoreCase)):
                    Guid updateOperation = MirrorPulseRemoteUpdateCliArguments.ParseId(command.Arguments, "operation");
                    var updateStatus = command.Path[2].Equals("recover-update", StringComparison.OrdinalIgnoreCase)
                        ? await _client.RecoverNamespaceRemoteUpdateAsync(updateOperation, cancellationToken).ConfigureAwait(false)
                        : await _client.GetNamespaceRemoteUpdateStatusAsync(updateOperation, cancellationToken).ConfigureAwait(false);
                    result = updateStatus; human = MirrorPulseRemoteUpdateCliArguments.Format(updateStatus, text); break;
                case ("namespace", "remote") when command.Path.Count > 2 && command.Path[2].Equals("updates", StringComparison.OrdinalIgnoreCase):
                    Guid updateRoot = MirrorPulseRemoteUpdateCliArguments.ParseId(command.Arguments, "root");
                    var updates = await _client.GetNamespaceRemoteUpdatesAsync(updateRoot, cancellationToken).ConfigureAwait(false);
                    result = updates; human = updates.Entries.Count == 0 ? text.Get("Cli.NoRemoteUpdates") :
                        string.Join(Environment.NewLine, updates.Entries.Select(entry => MirrorPulseRemoteUpdateCliArguments.Format(entry, text)));
                    break;
                case ("namespace", "remote") when command.Path.Count > 2 &&
                    command.Path[2].Equals("deletes", StringComparison.OrdinalIgnoreCase):
                    var deletePageArguments = MirrorPulseRemoteDeleteCliArguments.ParsePage(command.Arguments);
                    var deletePage = await _client.GetNamespaceRemoteDeletesAsync(deletePageArguments.RootId, deletePageArguments.AfterCommandId,
                        deletePageArguments.Limit, cancellationToken).ConfigureAwait(false);
                    result = deletePage; human = deletePage.Entries.Count == 0 ? text.Get("Cli.NoRemoteDeletes") :
                        string.Join(Environment.NewLine, deletePage.Entries.Select(entry => MirrorPulseRemoteDeleteCliArguments.Format(entry, text)));
                    if (deletePage.NextCommandId is { } nextDelete) human += Environment.NewLine + text.Format("Cli.NextCommand", text.LeftToRight(nextDelete.ToString("D")));
                    break;
                case ("namespace", "remote") when command.Path.Count > 2 &&
                    command.Path[2].Equals("retirement-status", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid remoteStatusOperation) || remoteStatusOperation == Guid.Empty)
                        throw new ArgumentException("namespace remote retirement-status requires one non-empty operation ID.");
                    var remoteStatus = await _client.GetNamespaceRemoteRetirementStatusAsync(remoteStatusOperation, cancellationToken).ConfigureAwait(false);
                    result = remoteStatus; human = MirrorPulseRemoteRetirementCliArguments.FormatStatus(remoteStatus, text);
                    break;
                case ("namespace", "remote") when command.Path.Count > 2 &&
                    command.Path[2].Equals("retirements", StringComparison.OrdinalIgnoreCase):
                    var remotePageArguments = MirrorPulseRemoteRetirementCliArguments.ParsePage(command.Arguments);
                    var remotePage = await _client.GetNamespaceRemoteRetirementsAsync(remotePageArguments.RootId,
                        remotePageArguments.AfterOperationId, remotePageArguments.Limit, cancellationToken).ConfigureAwait(false);
                    result = remotePage;
                    human = remotePage.Entries.Count == 0 ? text.Get("Cli.NoRemoteRetirements") :
                        string.Join(Environment.NewLine, remotePage.Entries.Select(entry => MirrorPulseRemoteRetirementCliArguments.FormatStatus(entry, text)));
                    if (remotePage.NextOperationId is { } continuation) human += Environment.NewLine + text.Format("Cli.NextOperation", text.LeftToRight(continuation.ToString("D")));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("move-status", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid moveStatusOperation) || moveStatusOperation == Guid.Empty)
                        throw new ArgumentException("namespace member move-status requires one non-empty operation ID.");
                    var moveStatus = await _client.GetNamespaceMemberMoveStatusAsync(moveStatusOperation, cancellationToken).ConfigureAwait(false);
                    result = moveStatus;
                    human = text.Format("Cli.MemberMoveStatus", text.LeftToRight(moveStatus.Phase), text.LeftToRight(moveStatus.OperationId.ToString("D")),
                        text.LeftToRight(moveStatus.SourceRelativePath), text.LeftToRight(moveStatus.TargetRelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("create", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count < 2 || !Guid.TryParse(command.Arguments[0], out Guid createParent) ||
                        createParent == Guid.Empty || string.IsNullOrWhiteSpace(command.Arguments[1]) ||
                        command.Arguments[1] is "." or ".." || command.Arguments[1].Contains('/') || command.Arguments[1].Contains('\\'))
                        throw new ArgumentException("namespace member create requires a parent ID and one child name.");
                    Guid createOperation = Guid.NewGuid(); bool createDirectory = false; bool operationSpecified = false;
                    for (int option = 2; option < command.Arguments.Count; option++)
                    {
                        string value = command.Arguments[option];
                        if (value.Equals("--directory", StringComparison.OrdinalIgnoreCase) && !createDirectory) createDirectory = true;
                        else if (value.Equals("--operation-id", StringComparison.OrdinalIgnoreCase) && !operationSpecified &&
                            ++option < command.Arguments.Count && Guid.TryParse(command.Arguments[option], out createOperation) && createOperation != Guid.Empty)
                            operationSpecified = true;
                        else throw new ArgumentException("Creation accepts --directory and --operation-id GUID once each.");
                    }
                    var creation = await _client.CreateNamespaceMemberAsync(createOperation, createParent, command.Arguments[1],
                        createDirectory, cancellationToken).ConfigureAwait(false);
                    result = creation;
                    human = text.Format("Cli.LocalMemberCreated", text.LeftToRight(creation.OperationId.ToString("D")), text.LeftToRight(creation.RelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("prepare-retire", StringComparison.OrdinalIgnoreCase):
                    var retireOptions = ParseRetirementOptions(command.Arguments, preparation: true);
                    var retirementPreparation = await _client.PrepareNamespaceMemberRetirementAsync(retireOptions.OperationId,
                        retireOptions.Id, retireOptions.Recursive, cancellationToken).ConfigureAwait(false);
                    result = retirementPreparation;
                    human = text.Format("Cli.MemberRetirementPrepared", text.LeftToRight(retirementPreparation.OperationId.ToString("D")), text.LeftToRight(retirementPreparation.RelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("retire", StringComparison.OrdinalIgnoreCase):
                    var retireExecution = ParseRetirementOptions(command.Arguments, preparation: false);
                    var retirement = await _client.ExecuteNamespaceMemberRetirementAsync(retireExecution.Id,
                        retireExecution.Recursive, cancellationToken).ConfigureAwait(false);
                    result = retirement;
                    human = text.Format("Cli.MemberRetirementStatus", text.LeftToRight(retirement.Phase), text.LeftToRight(retirement.OperationId.ToString("D")), text.LeftToRight(retirement.RelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("retirement-status", StringComparison.OrdinalIgnoreCase):
                    var retirementStatus = ParseRetirementOptions(command.Arguments, preparation: false);
                    var retirementReceipt = await _client.GetNamespaceMemberRetirementAsync(retirementStatus.Id,
                        retirementStatus.Recursive, cancellationToken).ConfigureAwait(false);
                    result = retirementReceipt;
                    human = text.Format("Cli.MemberRetirementStatus", text.LeftToRight(retirementReceipt.Phase), text.LeftToRight(retirementReceipt.OperationId.ToString("D")), text.LeftToRight(retirementReceipt.RelativePath));
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("prepare-import", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count is not (3 or 5) || !Guid.TryParse(command.Arguments[0], out Guid importParent) ||
                        importParent == Guid.Empty || string.IsNullOrWhiteSpace(command.Arguments[1]) ||
                        command.Arguments[1] is "." or ".." || command.Arguments[1].Contains('/') || command.Arguments[1].Contains('\\') ||
                        string.IsNullOrWhiteSpace(command.Arguments[2]))
                        throw new ArgumentException("namespace member prepare-import requires a parent ID, one child name and a source file path.");
                    Guid importOperation = Guid.NewGuid();
                    if (command.Arguments.Count == 5 && (!command.Arguments[3].Equals("--operation-id", StringComparison.OrdinalIgnoreCase) ||
                        !Guid.TryParse(command.Arguments[4], out importOperation) || importOperation == Guid.Empty))
                        throw new ArgumentException("Import preparation accepts --operation-id GUID once.");
                    var import = await _client.PrepareNamespaceImportAsync(importOperation, importParent, command.Arguments[1],
                        Path.GetFullPath(command.Arguments[2]), cancellationToken).ConfigureAwait(false);
                    result = import;
                    human = text.Format("Cli.LocalImportPrepared", text.LeftToRight(import.OperationId.ToString("D")), text.LeftToRight(import.Name), import.Length);
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    command.Path[2].Equals("prepare-replace", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count is not (2 or 4) || !Guid.TryParse(command.Arguments[0], out Guid replaceMember) ||
                        replaceMember == Guid.Empty || string.IsNullOrWhiteSpace(command.Arguments[1]))
                        throw new ArgumentException("namespace member prepare-replace requires a member ID and source file path.");
                    Guid replaceOperation = Guid.NewGuid();
                    if (command.Arguments.Count == 4 && (!command.Arguments[2].Equals("--operation-id", StringComparison.OrdinalIgnoreCase) ||
                        !Guid.TryParse(command.Arguments[3], out replaceOperation) || replaceOperation == Guid.Empty))
                        throw new ArgumentException("Replacement preparation accepts --operation-id GUID once.");
                    var replacement = await _client.PrepareNamespaceReplacementAsync(replaceOperation, replaceMember,
                        Path.GetFullPath(command.Arguments[1]), cancellationToken).ConfigureAwait(false);
                    result = replacement;
                    human = text.Format("Cli.LocalReplacePrepared", text.LeftToRight(replacement.OperationId.ToString("D")), text.LeftToRight(replacement.RelativePath), replacement.Length);
                    break;
                case ("namespace", "protection") when command.Path.Count > 2 &&
                    command.Path[2].Equals("captures", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count is not (1 or 3) || !Guid.TryParse(command.Arguments[0], out Guid captureRoot) || captureRoot == Guid.Empty)
                        throw new ArgumentException("namespace protection captures requires a stable root ID and optional --after manifest ID.");
                    Guid? afterCapture = null;
                    if (command.Arguments.Count == 3)
                    {
                        if (!command.Arguments[1].Equals("--after", StringComparison.OrdinalIgnoreCase) ||
                            !Guid.TryParse(command.Arguments[2], out Guid cursor) || cursor == Guid.Empty)
                            throw new ArgumentException("Permission capture paging accepts --after MANIFEST_ID once.");
                        afterCapture = cursor;
                    }
                    var captures = await _client.GetNamespacePermissionCapturesAsync(captureRoot, afterCapture, cancellationToken: cancellationToken).ConfigureAwait(false);
                    result = captures;
                    human = captures.Count == 0 ? text.Get("Cli.NoCaptures") : string.Join(Environment.NewLine,
                        captures.Select(tree => $"{text.LeftToRight(tree.ManifestId.ToString("D"))} · {text.LeftToRight(tree.Phase)} · {tree.CapturedMembers}/{tree.ExpectedMembers}"));
                    break;
                case ("namespace", "protection") when command.Path.Count > 2 &&
                    command.Path[2].Equals("initializations", StringComparison.OrdinalIgnoreCase):
                    Guid? afterInitialization = null;
                    if (command.Arguments.Count != 0)
                    {
                        if (command.Arguments.Count != 2 || !command.Arguments[0].Equals("--after", StringComparison.OrdinalIgnoreCase) ||
                            !Guid.TryParse(command.Arguments[1], out Guid initializationCursor) || initializationCursor == Guid.Empty)
                            throw new ArgumentException("Initialization discovery accepts --after OPERATION_ID once.");
                        afterInitialization = initializationCursor;
                    }
                    var initializations = await _client.GetNamespaceInitializationsAsync(afterInitialization, cancellationToken: cancellationToken).ConfigureAwait(false);
                    result = initializations;
                    human = initializations.Count == 0 ? text.Get("Cli.NoInitializations") : string.Join(Environment.NewLine,
                        initializations.Select(attempt => text.Format("Cli.InitializationEntry", text.LeftToRight(attempt.OperationId.ToString("D")),
                            text.LeftToRight(attempt.Phase), attempt.RootIds.Count)));
                    break;
                case ("namespace", "protection") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("initialize", StringComparison.OrdinalIgnoreCase) || command.Path[2].Equals("recover-current", StringComparison.OrdinalIgnoreCase) ||
                     command.Path[2].Equals("recover-root", StringComparison.OrdinalIgnoreCase)):
                    bool currentInventory = command.Path[2].Equals("recover-current", StringComparison.OrdinalIgnoreCase);
                    bool scopedInventory = command.Path[2].Equals("recover-root", StringComparison.OrdinalIgnoreCase);
                    Guid recoveryRoot = Guid.Empty;
                    if (scopedInventory && (command.Arguments.Count == 0 ||
                        !Guid.TryParse(command.Arguments[0], out recoveryRoot) || recoveryRoot == Guid.Empty))
                        throw new ArgumentException("Selected-root recovery requires one nonempty root ID.");
                    int optionStart = scopedInventory ? 1 : 0;
                    Guid initializationId = Guid.NewGuid();
                    if (command.Arguments.Count != optionStart && (command.Arguments.Count != optionStart + 2 ||
                        !command.Arguments[optionStart].Equals("--operation-id", StringComparison.OrdinalIgnoreCase) ||
                        !Guid.TryParse(command.Arguments[optionStart + 1], out initializationId) || initializationId == Guid.Empty))
                        throw new ArgumentException("Namespace initialization accepts --operation-id GUID once.");
                    MirrorPulseControlNamespaceInitialization initialized;
                    try
                    {
                        initialized = scopedInventory ? await _client.RecoverNamespaceRootAsync(initializationId, recoveryRoot, cancellationToken).ConfigureAwait(false)
                            : currentInventory ? await _client.RecoverNamespaceCurrentTreeAsync(initializationId, cancellationToken).ConfigureAwait(false)
                            : await _client.InitializeNamespaceProtectionAsync(initializationId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (MirrorPulseControlException exception)
                    {
                        var problem = exception.Error;
                        if (!json)
                        {
                            string id = text.LeftToRight(initializationId.ToString("D"));
                            string reason = ControlMessageText.Describe(problem.Code, text);
                            await errorWriter.WriteLineAsync($"{reason} {text.Format("Operation.CompletionUnconfirmed", id)}")
                                .ConfigureAwait(false);
                            return MirrorPulseCliExitCodeMapper.From(problem);
                        }
                        throw new MirrorPulseControlException(new(problem.Code,
                            $"{problem.Message} Initialization operation: {initializationId:D}.", problem.Category,
                            problem.Retryable, problem.DiagnosticId), exception.RequestId);
                    }
                    result = initialized;
                    string initializationLabel = scopedInventory ? text.Format("Cli.RootRecovery", text.LeftToRight(recoveryRoot.ToString("D"))) :
                        text.Get(currentInventory ? "Cli.NamespaceRecovery" : "Cli.OriginalInitialization");
                    string memberCount = initialized.MemberCount is { } auditedCount ? text.Format("Cli.MemberCount", auditedCount) : text.Get("Cli.MemberCountPending");
                    human = $"{initializationLabel} {text.LeftToRight(initialized.Phase)} · {text.LeftToRight(initialized.OperationId.ToString("D"))} · {memberCount}";
                    exitCode = initialized.Phase == "Completed" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("namespace", "protection") when command.Path.Count > 2 &&
                    command.Path[2].Equals("initialization-status", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid initializationStatusId) || initializationStatusId == Guid.Empty)
                        throw new ArgumentException("Namespace initialization status requires one operation ID.");
                    var initializationStatus = await _client.GetNamespaceInitializationStatusAsync(initializationStatusId, cancellationToken).ConfigureAwait(false);
                    result = initializationStatus;
                    human = text.Format("Cli.InitializationStatus", text.LeftToRight(initializationStatus.Phase), text.LeftToRight(initializationStatus.OperationId.ToString("D")));
                    exitCode = initializationStatus.Phase == "Completed" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("namespace", "protection") when command.Path.Count > 2 &&
                    command.Path[2].Equals("recover-tree", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid manifestId) || manifestId == Guid.Empty)
                        throw new ArgumentException("namespace protection recover-tree requires one sealed original manifest ID.");
                    var restoredTree = await _client.RecoverNamespaceOriginalTreeAsync(manifestId, cancellationToken).ConfigureAwait(false);
                    result = restoredTree;
                    human = text.Format("Cli.OriginalCapture", text.LeftToRight(restoredTree.Outcome), text.LeftToRight(restoredTree.ManifestId.ToString("D")),
                        text.Format("Cli.MemberCount", restoredTree.CompletedMembers));
                    exitCode = restoredTree.Outcome == "Verified" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("replace", StringComparison.OrdinalIgnoreCase) || command.Path[2].Equals("replace-recover", StringComparison.OrdinalIgnoreCase) ||
                     command.Path[2].Equals("replacement-status", StringComparison.OrdinalIgnoreCase)):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid replaceId) || replaceId == Guid.Empty)
                        throw new ArgumentException("Replacement execution, recovery and status require one non-empty operation ID.");
                    if (command.Path[2].Equals("replacement-status", StringComparison.OrdinalIgnoreCase))
                    {
                        var status = await _client.GetNamespaceReplacementStatusAsync(replaceId, cancellationToken).ConfigureAwait(false);
                        result = status;
                        human = text.Format("Cli.LocalReplaceStatus", text.LeftToRight(status.Phase), text.LeftToRight(status.OperationId.ToString("D")), text.LeftToRight(status.RelativePath));
                        exitCode = status.RequiresRecovery ? MirrorPulseControlExitCodes.Pending : MirrorPulseControlExitCodes.Success;
                    }
                    else
                    {
                        var saved = await _client.ExecuteNamespaceReplacementAsync(replaceId, cancellationToken).ConfigureAwait(false);
                        result = saved;
                        human = text.Format("Cli.LocalReplaceCompleted", text.LeftToRight(saved.OperationId.ToString("D")), text.LeftToRight(saved.RelativePath));
                    }
                    break;
                case ("namespace", "member") when command.Path.Count > 2 &&
                    (command.Path[2].Equals("import", StringComparison.OrdinalIgnoreCase) || command.Path[2].Equals("import-status", StringComparison.OrdinalIgnoreCase)):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid importId) || importId == Guid.Empty)
                        throw new ArgumentException("Import execution and status require one non-empty operation ID.");
                    if (command.Path[2].Equals("import-status", StringComparison.OrdinalIgnoreCase))
                    {
                        var status = await _client.GetNamespaceImportStatusAsync(importId, cancellationToken).ConfigureAwait(false);
                        result = status;
                        human = text.Format("Cli.LocalImportStatus", text.LeftToRight(status.Phase), text.LeftToRight(status.OperationId.ToString("D")), text.LeftToRight(status.RelativePath));
                        exitCode = status.RequiresRecovery ? MirrorPulseControlExitCodes.Pending : MirrorPulseControlExitCodes.Success;
                    }
                    else
                    {
                        var imported = await _client.ExecuteNamespaceImportAsync(importId, cancellationToken).ConfigureAwait(false);
                        result = imported;
                        human = text.Format("Cli.LocalImported", text.LeftToRight(imported.OperationId.ToString("D")), text.LeftToRight(imported.RelativePath));
                    }
                    break;
                case ("namespace", "birth") when command.Path.Count > 2 &&
                    command.Path[2].Equals("recover", StringComparison.OrdinalIgnoreCase):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid birthRecoveryId) || birthRecoveryId == Guid.Empty)
                        throw new ArgumentException("namespace birth recover requires one non-empty recovery action ID.");
                    var birthRecovery = await _client.ExecuteNamespaceBirthRecoveryAsync(birthRecoveryId, cancellationToken).ConfigureAwait(false);
                    result = birthRecovery;
                    human = text.Format("Cli.BirthRecovery", text.LeftToRight(birthRecovery.Outcome), text.LeftToRight(birthRecovery.RecoveryId.ToString("D")),
                        text.Get(birthRecovery.VerificationRecorded ? "Cli.True" : "Cli.False"));
                    exitCode = birthRecovery.VerificationRecorded ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("root", "execute-rename"):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid executeRootOperation) || executeRootOperation == Guid.Empty)
                        throw new ArgumentException("root execute-rename requires one non-empty root rename operation ID.");
                    var execution = await _client.ExecuteRootRenameAsync(executeRootOperation, cancellationToken).ConfigureAwait(false);
                    result = execution;
                    human = text.Format("Cli.RootLabelStatus", text.LeftToRight(execution.Phase), text.LeftToRight(execution.OperationId.ToString("D")), execution.CurrentDirectoryName);
                    exitCode = execution.Phase == "Completed" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("root", "cancel-rename"):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid cancelRootOperation) || cancelRootOperation == Guid.Empty)
                        throw new ArgumentException("root cancel-rename requires one non-empty original root rename operation ID.");
                    var cancellation = await _client.CancelRootRenameAsync(cancelRootOperation, cancellationToken).ConfigureAwait(false);
                    result = cancellation;
                    human = text.Format("Cli.RootLabelStatus", text.LeftToRight(cancellation.Phase), text.LeftToRight(cancellation.OperationId.ToString("D")), cancellation.CurrentDirectoryName);
                    exitCode = cancellation.Phase == "Cancelled" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("root", "recover"):
                    if (command.Arguments.Count != 1 || !Guid.TryParse(command.Arguments[0], out Guid renameOperation) || renameOperation == Guid.Empty)
                    {
                        await MirrorPulseCliOutputFormatter.WriteErrorAsync(MirrorPulseControlExitCodes.Validation,
                            MirrorPulseControlErrorCodes.InvalidRequest, "root recover requires one non-empty root rename operation ID.",
                            json, errorWriter, cancellationToken).ConfigureAwait(false);
                        return MirrorPulseControlExitCodes.Validation;
                    }
                    MirrorPulseControlRootRecovery recovery = await _client.RecoverRootRenameAsync(renameOperation, cancellationToken).ConfigureAwait(false);
                    result = recovery;
                    human = text.Format("Cli.RootRenameStatus", text.LeftToRight(recovery.Phase), text.LeftToRight(recovery.OperationId.ToString("D"))) +
                        (recovery.Outcome is { } renameOutcome ? $" · {text.LeftToRight(renameOutcome)} ({text.LeftToRight(recovery.Stage ?? "")})" : string.Empty);
                    exitCode = recovery.Phase switch
                    {
                        "Completed" => MirrorPulseControlExitCodes.Success,
                        "Cancelled" => MirrorPulseControlExitCodes.Cancelled,
                        _ => MirrorPulseControlExitCodes.Pending,
                    };
                    break;
                case ("credential", "set"):
                case ("credential", "remove"):
                    var deploymentId = GetRequiredOption(command.Arguments, "instance-id");
                    var inventory = await _client.GetAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
                    var deployment = inventory.Instances.SingleOrDefault(item => item.InstanceId == deploymentId)
                        ?? throw new ArgumentException("The deployment does not exist.");
                    bool remove = command.Path[1] == "remove";
                    var rotation = await ReadCredentialAsync(command.Arguments, true, remove, cancellationToken).ConfigureAwait(false);
                    result = await _client.ConfigureInstanceAsync(new(deploymentId, deployment.DisplayName,
                        new Dictionary<string, string>(), new Dictionary<string, string>(), rotation.Secret,
                        remove && rotation.Fields is null, rotation.Fields, ParseConfigurationRevision(command.Arguments),
                        InputReference: rotation.Reference), cancellationToken).ConfigureAwait(false);
                    human = text.Get(remove ? "Cli.CredentialRemoved" : "Cli.CredentialUpdated");
                    break;
                case ("instance", "create"):
                    var creationInput = await ReadCredentialAsync(command.Arguments, false, false, cancellationToken).ConfigureAwait(false);
                    result = await _client.CreateInstanceAsync(new InstanceCreateArguments(
                        GetRequiredOption(command.Arguments, "install-id"),
                        GetRequiredOption(command.Arguments, "name"),
                        ParseMap(command.Arguments, "config"),
                        ParseMap(command.Arguments, "root"),
                        creationInput.Secret,
                        !HasFlag(command.Arguments, "disabled"),
                        creationInput.Fields,
                        ParseAuthorizationIds(command.Arguments), creationInput.Reference,
                        FirstDeploymentOnly: HasFlag(command.Arguments, "first-deployment-only")), cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Format("Cli.InstanceCreated",
                        text.LeftToRight(((MirrorPulseAppStatusResponse)result).CreatedInstanceId ?? ""));
                    break;
                case ("instance", "configure"):
                    var editInput = await ReadCredentialAsync(command.Arguments, true, false, cancellationToken).ConfigureAwait(false);
                    string instanceId = GetRequiredOption(command.Arguments, "instance-id");
                    result = await _client.ConfigureInstanceAsync(new InstanceConfigureArguments(
                        instanceId,
                        GetRequiredOption(command.Arguments, "name"),
                        ParseMap(command.Arguments, "config"),
                        ParseMap(command.Arguments, "root"),
                        editInput.Secret,
                        HasFlag(command.Arguments, "remove-credential"),
                        editInput.Fields,
                        ParseConfigurationRevision(command.Arguments), ParseAuthorizationIds(command.Arguments), editInput.Reference), cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Format("Cli.InstanceConfigured", text.LeftToRight(instanceId));
                    break;
                case ("instance", "auth-start"):
                case ("instance", "auth-poll"):
                case ("instance", "auth-cancel"):
                    AdapterAuthorizationStatus authorization = await RunAuthorizationCommandAsync(command, cancellationToken).ConfigureAwait(false);
                    result = authorization;
                    string authorizationState = text.Get(authorization.Phase switch
                    {
                        AdapterAuthorizationPhase.Pending => "Authorization.Pending",
                        AdapterAuthorizationPhase.ReadyToSave => "Authorization.Ready",
                        AdapterAuthorizationPhase.Cancelled => "Authorization.Cancelled",
                        AdapterAuthorizationPhase.Expired => "Authorization.Expired",
                        _ => "Authorization.Failed",
                    });
                    human = text.Format("Cli.AuthorizationDetail", authorizationState,
                        text.LeftToRight(authorization.AuthorizationId.ToString("D")), text.LeftToRight(authorization.DeploymentId));
                    if (authorization.InteractionUri is not null)
                        human += Environment.NewLine + text.LeftToRight(authorization.InteractionUri.AbsoluteUri);
                    exitCode = authorization.Phase switch
                    {
                        AdapterAuthorizationPhase.Pending => MirrorPulseControlExitCodes.Pending,
                        AdapterAuthorizationPhase.Cancelled => MirrorPulseControlExitCodes.Cancelled,
                        AdapterAuthorizationPhase.Failed or AdapterAuthorizationPhase.Expired => MirrorPulseControlExitCodes.Validation,
                        _ => MirrorPulseControlExitCodes.Success,
                    };
                    break;
                case ("instance", "remove"):
                    instanceId = GetRequiredOption(command.Arguments, "instance-id");
                    bool previewRemoval = HasFlag(command.Arguments, "preview");
                    if (HasFlag(command.Arguments, "confirm") == previewRemoval)
                        throw new ArgumentException("Choose --preview to check or --confirm to remove a paused deployment and its credentials. Local folders stay offline, online-only files become unavailable and remote data is retained.");
                    var removal = (await _client.GetAdapterTopologyAsync(cancellationToken).ConfigureAwait(false)).Instances
                        .SingleOrDefault(item => item.InstanceId == instanceId)
                        ?? throw new ArgumentException("The deployment does not exist.");
                    if (previewRemoval)
                    {
                        await _client.PreviewInstanceRemovalAsync(removal, cancellationToken).ConfigureAwait(false);
                        result = new { instanceId, removal.InstallId, eligible = true, localFilesRetained = true, onlineOnlyUnavailable = true };
                        human = text.Get("Cli.RemovalEligible");
                        break;
                    }
                    result = await _client.RemoveInstanceAsync(removal, true, cancellationToken).ConfigureAwait(false);
                    human = text.Get("Adapters.DeleteComplete") + " · " + text.LeftToRight(instanceId);
                    break;
                case ("instance", "retry"):
                    instanceId = GetRequiredOption(command.Arguments, "instance-id");
                    result = await _client.RetryInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
                    human = text.Get("Adapters.RetryRequested") + " · " + text.LeftToRight(instanceId);
                    break;
                case ("instance", "enable"):
                case ("instance", "disable"):
                    instanceId = GetRequiredOption(command.Arguments, "instance-id");
                    bool enabled = command.Path[1].Equals("enable", StringComparison.OrdinalIgnoreCase);
                    result = await _client.SetInstanceEnabledAsync(instanceId, enabled, cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Get(enabled ? "Adapters.SyncOn" : "Adapters.SyncOff") + " · " + text.LeftToRight(instanceId);
                    break;
                case ("instance", "check-update"):
                    AdapterUpdateCheck update = await _client.CheckInstanceUpdateAsync(
                        GetRequiredOption(command.Arguments, "instance-id"), cancellationToken).ConfigureAwait(false);
                    result = update;
                    human = update.Availability switch
                    {
                        AdapterUpdateAvailability.Available => AdapterReviewText.DescribeUpdate(update, text) +
                            text.Format("Cli.UpdateAvailable", text.LeftToRight(update.AvailableVersion ?? ""),
                                text.LeftToRight(update.Source ?? ""), text.LeftToRight($"instance install-update {update.OfferId:D}")),
                        AdapterUpdateAvailability.AlreadyInstalled => text.Format("Adapters.UpdateInstalled", text.LeftToRight(update.AvailableVersion ?? "")) +
                            " " + text.Format("Cli.UpdateSelectCommand", text.LeftToRight("instance select-version")),
                        AdapterUpdateAvailability.Current => text.Format("Adapters.UpdateCurrent", text.LeftToRight(update.CurrentVersion)),
                        AdapterUpdateAvailability.Offline => text.Get("Adapters.UpdateOffline"),
                        _ => text.Get("Adapters.UpdateUnsupported"),
                    };
                    break;
                case ("instance", "install-update"):
                    if (command.Arguments.Count != 1 || !Guid.TryParseExact(command.Arguments[0], "D", out Guid offerId) || offerId == Guid.Empty)
                        throw new ArgumentException("instance install-update requires the offer ID from instance check-update.");
                    AdapterUpdateInstallation updateInstallation = await _client.InstallInstanceUpdateAsync(offerId,
                        cancellationToken).ConfigureAwait(false);
                    result = updateInstallation;
                    human = text.Format("Adapters.UpdateInstalled", text.LeftToRight(updateInstallation.Version)) + " · " +
                        text.LeftToRight(updateInstallation.InstallId) + Environment.NewLine +
                        text.Format("Cli.UpdateSelectCommand", text.LeftToRight("instance select-version"));
                    break;
                case ("instance", "select-version"):
                    instanceId = GetRequiredOption(command.Arguments, "instance-id");
                    string installId = GetRequiredOption(command.Arguments, "install-id");
                    result = await _client.SelectInstallationAsync(instanceId, installId, cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Get("Adapters.SwitchComplete") + " · " + text.LeftToRight(installId);
                    break;
                case ("conflict", "list"):
                    var conflictPage = ParseConflictListArguments(command.Arguments);
                    result = await _client.QueryConflictsAsync(conflictPage, cancellationToken).ConfigureAwait(false);
                    human = text.Format("Cli.ConflictCount", ((MirrorPulseControlConflictList)result).Items.Count);
                    foreach (var row in ((MirrorPulseControlConflictList)result).Items)
                        human += $"\n{text.LeftToRight(row.ConflictId)}  {row.RootLabel ?? text.LeftToRight(row.InstanceId)}  {text.LeftToRight(row.RelativePath)}  " +
                            $"{ConflictChoiceText.DescribeSource(row.Source, text)}  {ConflictChoiceText.DescribeKind(row.Reason, text)}" +
                            (row.Operation is { } op ? $"  {text.LeftToRight(op.CommandId.ToString("D"))}  {text.LeftToRight(row.OperationAction ?? "")}  {ConflictChoiceText.DescribeStatus(row.Status, text)}" : "");
                    if (((MirrorPulseControlConflictList)result).NextCursor is { } nextConflictCursor)
                        human += Environment.NewLine + text.Format("Cli.NextCursor", text.LeftToRight(nextConflictCursor));
                    break;
                case ("conflict", "show"):
                    string conflictId = GetRequiredOption(command.Arguments, "conflict-id");
                    MirrorPulseControlConflict selected = await FindConflictAsync(conflictId, cancellationToken, GetOptionalOption(command.Arguments, "operation-id")).ConfigureAwait(false);
                    result = selected;
                    human = text.Format("Cli.ConflictDetail", text.LeftToRight(selected.ConflictId), text.LeftToRight(selected.RelativePath),
                        ConflictChoiceText.DescribeSource(selected.Source, text)) + Environment.NewLine +
                        $"{text.LeftToRight(selected.InstanceId)}  {selected.RootLabel}  {text.LeftToRight(selected.RootId ?? "")}  " +
                        $"{ConflictChoiceText.DescribeStatus(selected.Status, text)}  {ConflictChoiceText.DescribeKind(selected.Reason, text)}\n" +
                        ConflictChoiceText.Revisions(selected, text).ReplaceLineEndings(Environment.NewLine) + Environment.NewLine +
                        text.Format("Cli.ConflictAvailableActions", string.Join(", ", ConflictChoiceText.AvailableActions(selected).Select(text.LeftToRight)));
                    if (selected.Snapshot is { } snapshot) human += Environment.NewLine + text.Format("Cli.ConflictSnapshot", text.LeftToRight(snapshot));
                    foreach (string choice in ConflictChoiceText.DescribeUploadChoices(selected, text))
                        human += Environment.NewLine + choice;
                    foreach (string reason in ConflictChoiceText.DescribeUnavailable(selected, text))
                        human += $"\n{reason}";
                    if (selected.DirectoryArchive)
                        human += Environment.NewLine + text.Get("Cli.ConflictArchiveTrees");
                    else if (selected.PreservedSides is { Length: > 0 } sides)
                        human += Environment.NewLine + text.Format("Cli.ConflictArchiveSide", string.Join(", ", sides.Select(text.LeftToRight)));
                    if (selected.Operation is { } decision)
                    {
                        human += Environment.NewLine + text.Format("Operation.Summary", text.LeftToRight(decision.CommandId.ToString("D")),
                            ControlMessageText.DescribeOperationState(decision.State, text));
                        if (decision.PreservedPath is { } preserved)
                            human += Environment.NewLine + text.Format("Conflict.SavedTo", text.LeftToRight(preserved));
                        if (decision.ErrorCode is { } reasonCode) human += $"\n{ConflictChoiceText.Explain(reasonCode, text)}";
                    }
                    foreach (var copy in selected.Copies ?? [])
                        human += Environment.NewLine + text.Format("Conflict.CopyDetails",
                            ConflictChoiceText.DescribeSide(copy.Side, text), text.LeftToRight(copy.Path), copy.Length, text.LeftToRight(copy.Sha256));
                    break;
                case ("conflict", "snooze"):
                    conflictId = GetRequiredOption(command.Arguments, "conflict-id");
                    result = await _client.SnoozeConflictAsync(Guid.Parse(conflictId), cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Format("Cli.ConflictSnoozed", text.LeftToRight(conflictId));
                    break;
                case ("conflict", "refresh-version"):
                    var refresh = ParseConflictRefreshArguments(command.Arguments);
                    var refreshed = await _client.RefreshConflictVersionAsync(refresh.CommandId, refresh.ConflictId, cancellationToken).ConfigureAwait(false);
                    ValidateConflictRefreshOutcome(refresh, refreshed);
                    result = refreshed;
                    human = refreshed.State == "resolved"
                        ? text.Format("Cli.ConflictVersionRefreshed", text.LeftToRight(refreshed.ConflictId.ToString("D")))
                        : text.Format("Cli.ConflictVersionPending", text.LeftToRight(refreshed.ConflictId.ToString("D")), text.LeftToRight(refreshed.CommandId.ToString("D")));
                    exitCode = refreshed.State == "resolved" ? MirrorPulseControlExitCodes.Success : MirrorPulseControlExitCodes.Pending;
                    break;
                case ("conflict", "resolve"):
                    int confirmations = command.Arguments.Count(arg => arg == "--confirm");
                    var options = ParseConflictOptions(command.Arguments.Where(arg => arg is not ("--wait" or "--confirm")).ToArray());
                    conflictId = GetRequiredOption(command.Arguments, "conflict-id");
                    if (!Enum.TryParse(GetRequiredOption(command.Arguments, "action"), true,
                            out MirrorPulse.Core.Conflicts.MirrorPulseConflictAction action) ||
                        !Enum.IsDefined(action) || action == MirrorPulse.Core.Conflicts.MirrorPulseConflictAction.Defer)
                        throw new ArgumentException("The conflict action is invalid.");
                    if (!action.ToString().Equals(options["--action"], StringComparison.OrdinalIgnoreCase) ||
                        !Guid.TryParse(conflictId, out var selectedId) || selectedId == Guid.Empty)
                        throw new ArgumentException("Select a conflict and a named action.");
                    MirrorPulse.Core.Conflicts.MirrorPulseConflictPreservedSide? side =
                        options.GetValueOrDefault("--preserved-side")?.ToLowerInvariant() switch
                        {
                            "local" => MirrorPulse.Core.Conflicts.MirrorPulseConflictPreservedSide.Local,
                            "remote" => MirrorPulse.Core.Conflicts.MirrorPulseConflictPreservedSide.Remote,
                            null => null,
                            _ => throw new ArgumentException("Choose local or remote.")
                        };
                    string? destination = options.GetValueOrDefault("--preserved-path");
                    if (action != MirrorPulse.Core.Conflicts.MirrorPulseConflictAction.KeepBoth && (side.HasValue || destination is not null))
                        throw new ArgumentException("Only KeepBoth accepts preservation options.");
                    string? requestedCommand = options.GetValueOrDefault("--operation-id");
                    Guid resolveId = requestedCommand is null ? Guid.NewGuid() : Guid.Parse(requestedCommand);
                    if (resolveId == Guid.Empty) throw new ArgumentException("A non-empty operation ID is required.");
                    string? expectedSnapshot = options.GetValueOrDefault("--snapshot");
                    if (expectedSnapshot is not null && (expectedSnapshot.Length != 64 || !expectedSnapshot.All(char.IsAsciiHexDigitUpper)))
                        throw new ArgumentException("Use the exact snapshot returned by conflict show.");
                    bool deletion = action is MirrorPulse.Core.Conflicts.MirrorPulseConflictAction.DeleteLocal or
                        MirrorPulse.Core.Conflicts.MirrorPulseConflictAction.DeleteRemote;
                    if (deletion && (confirmations != 1 || expectedSnapshot is null || requestedCommand is null))
                        throw new ArgumentException("Review conflict show, then specify --snapshot, --operation-id and --confirm for deletion.");
                    if (!deletion && confirmations != 0)
                        throw new ArgumentException("Only DeleteLocal and DeleteRemote accept --confirm.");
                    result = await _client.ResolveConflictAsync(new ConflictResolveArguments(selectedId, action,
                        destination, resolveId, side)
                    { ExpectedSnapshot = expectedSnapshot, ConfirmedDeletion = deletion }, cancellationToken)
                        .ConfigureAwait(false);
                    MirrorPulse.Core.Conflicts.MirrorPulseConflictCommandResult? outcome =
                        ((MirrorPulse.Core.Host.MirrorPulseAppStatusResponse)result).ConflictCommand;
                    if (outcome is not null && (outcome.CommandId != resolveId || outcome.ConflictId != selectedId) ||
                        requestedCommand is not null && outcome is null)
                        throw new InvalidDataException("The Host did not return the original operation ID.");
                    if (outcome?.State == "pending" && HasFlag(command.Arguments, "wait"))
                    {
                        await foreach (var observed in _client.ObserveOperationAsync(resolveId, token: cancellationToken))
                        {
                            if (observed.Terminal)
                            {
                                var final = await FindConflictAsync(conflictId, cancellationToken, resolveId.ToString("D"))
                                    .ConfigureAwait(false);
                                if (final.Operation?.State != observed.State)
                                    throw new InvalidDataException("The conflict outcome does not match its terminal event.");
                                outcome = final.Operation;
                                result = ((MirrorPulseAppStatusResponse)result) with { ConflictCommand = outcome };
                            }
                        }
                    }
                    if (outcome is null)
                    {
                        human = text.Format("Cli.ConflictActionAccepted", text.LeftToRight(conflictId));
                        exitCode = MirrorPulseControlExitCodes.Pending;
                    }
                    else
                    {
                        human = outcome.State == "resolved"
                            ? text.Format("Cli.ConflictResolved", text.LeftToRight(conflictId), text.LeftToRight(outcome.CommandId.ToString("D")))
                            : text.Format("Cli.ConflictOutcome", ControlMessageText.DescribeOperationState(outcome.State, text),
                                text.LeftToRight(conflictId), text.LeftToRight(outcome.CommandId.ToString("D")));
                        if (outcome.PreservedPath is not null) human += Environment.NewLine + text.Format("Conflict.SavedTo", text.LeftToRight(outcome.PreservedPath));
                        if (outcome.ErrorCode is { } outcomeCode) human += $"\n{ConflictChoiceText.Explain(outcomeCode, text)}";
                        exitCode = outcome.State == "resolved" ? MirrorPulseControlExitCodes.Success :
                            outcome.State == "pending" ? MirrorPulseControlExitCodes.Pending : MirrorPulseControlExitCodes.Conflict;
                    }
                    break;
                case ("operation", "get"):
                case ("operation", "watch"):
                    string operationId = GetRequiredOption(command.Arguments, "operation-id");
                    if (command.Path[1].Equals("watch", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!Guid.TryParse(operationId, out var watchId) || watchId == Guid.Empty ||
                            !long.TryParse(GetOptionalOption(command.Arguments, "cursor") ?? "0",
                                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long cursor))
                            throw new ArgumentException("Supply an operation ID and an optional non-negative cursor.");
                        await foreach (var observed in _client.ObserveOperationAsync(watchId, cursor, cancellationToken))
                        {
                            await MirrorPulseCliOutputFormatter.WriteDataAsync(observed,
                                text.Format("Operation.Progress", text.LeftToRight(watchId.ToString("D")),
                                    (object?)observed.Cursor ?? "—", ControlMessageText.DescribeOperationState(observed.State, text)) +
                                (observed.Reset ? " " + text.Get("Operation.EventsExpired") : string.Empty),
                                json, output, cancellationToken).ConfigureAwait(false);
                            if (observed.Terminal) return OperationExitCode(observed);
                        }
                        // The provided cursor already includes the terminal event.
                        return OperationExitCode(await _client.GetOperationAsync(operationId, cancellationToken).ConfigureAwait(false));
                    }
                    result = await _client.GetOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
                    human = FormatOperation((MirrorPulseControlOperation)result, text);
                    break;
                case ("operation", "cancel"):
                    operationId = GetRequiredOption(command.Arguments, "operation-id");
                    result = await _client.CancelOperationAsync(operationId, cancellationToken)
                        .ConfigureAwait(false);
                    var cancelResponse = (MirrorPulseControlOperation)result;
                    human = FormatOperation(cancelResponse, text) + (cancelResponse.Cancellation switch
                    {
                        "too-late" => " " + text.Get("Operation.CancelTooLate"),
                        { } code => " · " + text.LeftToRight(code),
                        _ => string.Empty,
                    });
                    if (cancelResponse.Cancellation == "too-late") exitCode = MirrorPulseControlExitCodes.Conflict;
                    break;
                case ("config", _):
                    if (command.Arguments.Count == 0)
                    {
                        result = await _client.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
                        human = FormatSettings((MirrorPulseControlSettings)result, text);
                    }
                    else
                    {
                        result = await _client.SetSettingsAsync(new MirrorPulseSettingsUpdateArguments(
                            GetOptionalOption(command.Arguments, "locale"),
                            StartWithWindows: ParseNullableBool(command.Arguments, "start-with-windows"),
                            Theme: GetOptionalOption(command.Arguments, "theme"),
                            ResetPreferences: HasFlag(command.Arguments, "reset-preferences"),
                            RemovalDigest: GetOptionalOption(command.Arguments, "remove-placeholders"),
                            ReleaseOnline: HasFlag(command.Arguments, "release-online"),
                            Remount: HasFlag(command.Arguments, "remount"),
                            PreviewRemoval: HasFlag(command.Arguments, "preview-removal"),
                            UnregisterEmptyRoot: HasFlag(command.Arguments, "unregister-empty-root"),
                            Confirmed: HasFlag(command.Arguments, "confirm")),
                            cancellationToken).ConfigureAwait(false);
                        if (((MirrorPulseControlSettings)result).UnregisteredHostProcessId is int stoppedHost)
                        {
                            await MirrorPulseHostExit.WaitAsync(stoppedHost, _exitTimeout, cancellationToken).ConfigureAwait(false);
                            human = HasFlag(command.Arguments, "remount") ? text.Get("Cli.Remounted") :
                                ((MirrorPulseControlSettings)result).RemovalState == "Disconnected" ?
                                text.Format(HasFlag(command.Arguments, "release-online") ? "Cli.DisconnectedReleased" : "Cli.Disconnected",
                                    text.LeftToRight("config --remount --confirm")) :
                                text.Get("Cli.DisconnectedEmpty");
                        }
                        else if (((MirrorPulseControlSettings)result).DetachedReview is { } review)
                            human = DetachedReviewText.Format(review, text);
                        else if (((MirrorPulseControlSettings)result).RemovalPreview is { } removalPreview)
                            human = text.Format("Maintenance.Inventory", removalPreview.Resident, removalPreview.OnlineOnly,
                                removalPreview.Partial, removalPreview.Unknown, removalPreview.Unsynced) + " " +
                                (removalPreview.HydrationUpperBoundBytes is long bytes
                                    ? text.Format("Maintenance.Space", bytes) : text.Get("Maintenance.SpaceUnknown")) +
                                (removalPreview.InventorySha256 is string digest && removalPreview.Unsynced == 0 ?
                                    " " + text.Format("Cli.DownloadCommand", text.LeftToRight($"config --remove-placeholders {digest} --confirm")) : string.Empty) +
                                (removalPreview is { ReleaseHydrationUpperBoundBytes: long partial, OnlineOnly: > 0, Unknown: 0, Unsynced: 0 }
                                    ? " " + text.Format("Cli.ReleaseOption", text.LeftToRight("--release-online"), partial) : string.Empty);
                        else if (HasFlag(command.Arguments, "preview-removal"))
                            throw new NotSupportedException("This Host did not return a removal preview.");
                        else human = FormatSettings((MirrorPulseControlSettings)result, text);
                    }
                    break;
                case ("developer-mode", _):
                    result = await _client.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
                    human = text.Get("Cli.UnsignedDisabled");
                    break;
                case ("startup", _):
                    result = command.Arguments.Count == 0
                        ? await _client.GetSettingsAsync(cancellationToken).ConfigureAwait(false)
                        : await _client.SetSettingsAsync(new MirrorPulseSettingsUpdateArguments(
                            StartWithWindows: ParseRequiredBool(command.Arguments, "start-with-windows")),
                            cancellationToken).ConfigureAwait(false);
                    var startup = (MirrorPulseControlSettings)result;
                    human = text.Format("Cli.StartupSummary", text.Get(startup.StartWithWindows ? "Deployment.Enabled" : "Deployment.Disabled")) + " " +
                        (text.Strings.GetValueOrDefault("Settings.SignIn." + startup.StartupState) ??
                            text.Format("Settings.SignInUnknown", text.LeftToRight(startup.StartupState)));
                    break;
                case ("diagnostics", _) when HasFlag(command.Arguments, "preview"):
                    var previewId = GetOptionalOption(command.Arguments, "operation-id");
                    Guid parsedId = Guid.NewGuid();
                    if (previewId is not null && (!Guid.TryParse(previewId, out parsedId) || parsedId == Guid.Empty))
                        throw new ArgumentException("An operation ID must be a non-empty GUID.");
                    var preview = await _client.PreviewDiagnosticsAsync(new(parsedId,
                        HasFlag(command.Arguments, "include-logs")), cancellationToken).ConfigureAwait(false);
                    result = preview;
                    human = text.Get("Settings.DiagnosticsExplain") + " " +
                        text.Get(preview.IncludeLogs ? "Settings.DiagnosticsWithLogs" : "Settings.DiagnosticsNoLogs") + Environment.NewLine +
                        text.Format("Cli.DiagnosticsPreview", text.LeftToRight(preview.PackagePath), text.LeftToRight(preview.OperationId.ToString("D")));
                    break;
                case ("diagnostics", _):
                    result = await _client.CollectDiagnosticsAsync(new DiagnosticsArguments(
                        HasFlag(command.Arguments, "include-logs"),
                        GetOptionalOption(command.Arguments, "output")), cancellationToken)
                        .ConfigureAwait(false);
                    human = text.Format("Cli.DiagnosticsResult", text.LeftToRight(((MirrorPulseControlDiagnosticsResult)result).PackagePath));
                    break;
                default:
                    await MirrorPulseCliOutputFormatter.WriteErrorAsync(
                        MirrorPulseControlExitCodes.Unsupported,
                        "mp.control.unsupported",
                        $"Command '{command.Name}' is recognized but is not available in this milestone.",
                        json, errorWriter, cancellationToken).ConfigureAwait(false);
                    return MirrorPulseControlExitCodes.Unsupported;
            }

            await MirrorPulseCliOutputFormatter.WriteDataAsync(
                result, human, json, output, cancellationToken).ConfigureAwait(false);
            return exitCode;
        }
        catch (ArgumentException)
        {
            await MirrorPulseCliOutputFormatter.WriteErrorAsync(MirrorPulseControlExitCodes.Validation,
                MirrorPulseControlErrorCodes.InvalidRequest, "Invalid command arguments. See mp --help.", json, errorWriter, cancellationToken).ConfigureAwait(false);
            return MirrorPulseControlExitCodes.Validation;
        }
        catch (MirrorPulseControlException exception)
        {
            return await MirrorPulseCliHostOperationsError.WriteAsync(exception.Error, json, errorWriter, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<int> RunBackgroundAsync(MirrorPulseCliCommand command, ProductText text, bool json, TextWriter output,
        CancellationToken token)
    {
        var args = command.Arguments;
        bool wait = HasFlag(args, "wait");
        if (wait && HasFlag(args, "detach")) throw new ArgumentException("Choose either --wait or --detach.");
        string? raw = GetOptionalOption(args, "operation-id");
        Guid id = Guid.NewGuid();
        if (raw is not null && (!Guid.TryParse(raw, out id) || id == Guid.Empty))
            throw new ArgumentException("An operation ID must be a non-empty GUID.");
        OperationStartArguments request = command.Name.ToLowerInvariant() switch
        {
            "sync pin" => new(id, MirrorPulseControlCommands.PinFile, RelativePath: GetOptionalOption(args, "path")),
            "sync free-space" => new(id, MirrorPulseControlCommands.FreeSpace, RelativePath: GetOptionalOption(args, "path")),
            "sync refresh" => new(id, MirrorPulseControlCommands.SyncRefresh, Force: HasFlag(args, "force")),
            "diagnostics" when GetOptionalOption(args, "output") is null =>
                new(id, MirrorPulseControlCommands.DiagnosticsCollect, IncludeLogs: HasFlag(args, "include-logs")),
            "diagnostics" => throw new ArgumentException("Detached exports use the edition diagnostics directory."),
            _ => new(id, MirrorPulseControlCommands.AdapterInstall,
                Path.GetFullPath(GetRequiredValue(args, "package", 0, "Supply a package path.")))
        };
        if (request.Action == MirrorPulseControlCommands.AdapterInstall)
        {
            var review = await _client.ReviewAdapterAsync(new(request.PackagePath!), token).ConfigureAwait(false);
            request = request with { PackageSha256 = review.PackageSha256 };
        }
        var receipt = await _client.StartOperationAsync(request, token).ConfigureAwait(false);
        if (wait) receipt = await _client.WaitForOperationAsync(receipt, token: token).ConfigureAwait(false);
        await MirrorPulseCliOutputFormatter.WriteDataAsync(receipt,
            FormatOperation(receipt, text) +
            (receipt.ResultReference is { } path ? " · " + text.LeftToRight(path) : string.Empty),
            json, output, token).ConfigureAwait(false);
        return OperationExitCode(receipt);
    }

    private static string FormatOperation(MirrorPulseControlOperation operation, ProductText text) =>
        text.Format("Operation.Summary", text.LeftToRight(operation.OperationId), ControlMessageText.DescribeOperationState(operation.State, text));

    private static int OperationExitCode(MirrorPulseControlOperation operation) => operation.State switch
    {
        "completed" or "resolved" => MirrorPulseControlExitCodes.Success,
        "cancelled" => MirrorPulseControlExitCodes.Cancelled,
        "failed" or "interrupted" or "superseded" => MirrorPulseControlExitCodes.Conflict,
        _ => MirrorPulseControlExitCodes.Pending
    };

    private static string FormatStatus(MirrorPulseAppStatusResponse status, ProductText text) =>
        text.Format("Cli.StatusSummary", status.PendingUploads, status.PendingRemoteConflicts,
            status.BlockedOperationCount ?? status.BlockedLocalOperations?.Count ?? 0, status.PendingUploadConflicts,
            status.Instances.Count, status.Instances.Count(item => AdapterDeploymentGroup.RequiresAttention(item.Deployment, item.HealthIssues))) +
        FormatDeployments(status.Instances.Select(item => (item.DisplayName, item.Deployment)), text) +
        (status.BackgroundFailures is { Count: > 0 } errors ? Environment.NewLine + string.Join(", ", errors) : string.Empty) +
        FormatHealth(status.Instances.Select(item => (item.DisplayName, item.InstanceId, item.HealthIssues)), text) +
        string.Concat(status.Instances.SelectMany(instance => (instance.RemotePolling ?? []).Select(poll =>
            Environment.NewLine + text.Format("Cli.RemoteScan", instance.DisplayName, text.LeftToRight(poll.RootId),
                text.LeftToRight(poll.Phase)) +
            (poll.Reason is null ? string.Empty : $" ({text.LeftToRight(poll.Reason)})") +
            (poll.NextAttemptAt is { } retry ? " · " + text.Format("Cli.NextRemoteScan",
                text.LeftToRight(retry.ToString("O", System.Globalization.CultureInfo.InvariantCulture))) : string.Empty))));

    private static MirrorPulseControlTopology FilterTopology(MirrorPulseControlTopology topology, IReadOnlyList<string> arguments)
    {
        string? search = GetOptionalOption(arguments, "search");
        string? sort = GetOptionalOption(arguments, "sort");
        if (search is null && sort is null) return topology;
        var order = sort?.ToLowerInvariant() switch
        {
            null or "name" => AdapterGroupSort.Name,
            "version" => AdapterGroupSort.Version,
            "maintenance" => AdapterGroupSort.Maintenance,
            _ => throw new ArgumentException("Choose name, version or maintenance for --sort.")
        };
        var packages = AdapterDeploymentGroup.Read(topology, search, order);
        var instances = packages.SelectMany(group => group.Deployments).ToArray();
        var selected = instances.Select(instance => instance.InstanceId).ToHashSet();
        return new(packages.SelectMany(group => group.Versions).ToArray(), instances,
            topology.Roots.Where(root => selected.Contains(root.InstanceId)).ToArray(),
            topology.RuntimeStates.Where(state => selected.Contains(state.InstanceId)).ToArray());
    }

    private static string FormatTopology(MirrorPulseControlTopology topology, ProductText text) =>
        text.Format("Cli.TopologySummary", topology.Installations.Count, topology.Instances.Count, topology.Roots.Count) +
        FormatDeployments(topology.Instances.Select(item => (item.DisplayName, item.Deployment)), text) +
        FormatHealth(topology.Instances.Select(item => (item.DisplayName, item.InstanceId, item.HealthIssues)), text);

    private static string FormatDeployments(IEnumerable<(string Name, MirrorPulseDeploymentRuntime? State)> deployments, ProductText text)
    {
        return string.Concat(deployments.Where(item => item.State is not null).Select(item =>
            Environment.NewLine + ControlMessageText.FormatDeployment(item.Name, item.State!, text)));
    }

    private static string FormatHealth(IEnumerable<(string Name, string Id, IReadOnlyList<MirrorPulseAdapterHealthIssue>? Issues)> deployments, ProductText text)
    {
        return string.Concat(deployments.Where(item => item.Issues is { Count: > 0 }).Select(item =>
            $"{Environment.NewLine}{item.Name} ({text.LeftToRight(item.Id)}) · " +
            string.Join(", ", item.Issues!.Select(issue =>
            {
                string label = ControlMessageText.DescribeAdapterHealth(issue.Reason, text);
                return issue.FieldKey is { } key ? $"{label} [{text.LeftToRight(key)}]" : label;
            }))));
    }

    private static string FormatSettings(MirrorPulseControlSettings settings, ProductText text) =>
        text.Format("Cli.SettingsSummary", text.LeftToRight(settings.Locale), text.LeftToRight(settings.Theme),
            settings.UploadBudgetBytes, settings.MinimumFreeBytes, settings.StartWithWindows, text.LeftToRight(settings.StartupState)) +
        (settings.RemovalState is { } state ? text.Format("Cli.SettingsRegistration", text.LeftToRight(state),
            text.LeftToRight("config --remount --confirm")) : string.Empty);

    private static string GetRequiredValue(
        IReadOnlyList<string> arguments,
        string option,
        int positionalIndex,
        string error)
    {
        for (int index = 0; index < arguments.Count; index++)
        {
            if (!arguments[index].Equals("--" + option, StringComparison.OrdinalIgnoreCase))
                continue;
            if (index + 1 >= arguments.Count || string.IsNullOrWhiteSpace(arguments[index + 1]))
                throw new ArgumentException(error);
            return arguments[index + 1];
        }

        string[] positional = arguments.Where(item => !item.StartsWith("--", StringComparison.Ordinal))
            .ToArray();
        if (positionalIndex < positional.Length && !string.IsNullOrWhiteSpace(positional[positionalIndex]))
            return positional[positionalIndex];
        throw new ArgumentException(error);
    }

    private static string GetRequiredOption(IReadOnlyList<string> arguments, string name) =>
        GetOptionalOption(arguments, name) ??
        throw new ArgumentException($"The --{name} option is required.");

    internal static string? GetOptionalOption(IReadOnlyList<string> arguments, string name)
    {
        string prefix = "--" + name + "=";
        for (int index = 0; index < arguments.Count; index++)
        {
            string value = arguments[index];
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return value[prefix.Length..];
            if (value.Equals("--" + name, StringComparison.OrdinalIgnoreCase))
                return index + 1 < arguments.Count ? arguments[index + 1] : null;
        }

        return null;
    }

    private static bool HasFlag(IReadOnlyList<string> arguments, string name) =>
        arguments.Any(value => value.Equals("--" + name, StringComparison.OrdinalIgnoreCase));

    private static bool? ParseNullableBool(IReadOnlyList<string> arguments, string name)
    {
        string? value = GetOptionalOption(arguments, name);
        return value is null ? null : ParseBool(value, name);
    }

    private static bool ParseRequiredBool(IReadOnlyList<string> arguments, string name) =>
        ParseBool(GetRequiredOption(arguments, name), name);

    private static bool ParseBool(string value, string name) =>
        bool.TryParse(value, out bool parsed)
            ? parsed
            : throw new ArgumentException($"The --{name} value must be true or false.");

    private static Dictionary<string, string> ParseMap(
        IReadOnlyList<string> arguments, string option)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < arguments.Count; index++)
        {
            if (!arguments[index].Equals("--" + option, StringComparison.OrdinalIgnoreCase))
                continue;
            if (++index >= arguments.Count)
                throw new ArgumentException($"The --{option} option requires key=value.");
            string item = arguments[index];
            int separator = item.IndexOf('=');
            if (separator <= 0)
                throw new ArgumentException($"The --{option} option requires key=value.");
            if (!map.TryAdd(item[..separator], item[(separator + 1)..]))
                throw new ArgumentException("Supply each configuration key only once.");
        }

        return map;
    }

    private async Task<(string? Secret, Dictionary<string, string?>? Fields, CredentialInputReference? Reference)>
        ReadCredentialAsync(IReadOnlyList<string> args, bool editing, bool remove, CancellationToken token)
    {
        var fields = ParseSecretFields(args, editing);
        string? field = GetOptionalOption(args, "field");
        if (field is not null && fields?.ContainsKey(field) == true)
            throw new ArgumentException("Supply each password field only once.");
        if (GetOptionalOption(args, "credential-ref") is { } reference)
        {
            if (!Guid.TryParseExact(reference, "D", out var id) || id == Guid.Empty)
                throw new ArgumentException("Supply a valid credential reference.");
            return (null, fields, new(id, field));
        }

        using var credentials = await MirrorPulseCliCredentialInput.ResolveAsync(args, _input, hiddenPrompt: _prompt, cancellationToken: token)
            .ConfigureAwait(false);
        string? value = credentials.Password?.Reveal() ?? credentials.Token?.Reveal() ?? GetOptionalOption(args, "secret");
        if (field is null) return (value, fields, null);
        if (!remove && string.IsNullOrEmpty(value)) throw new ArgumentException("A password source is required.");
        fields ??= new(StringComparer.Ordinal);
        fields.Add(field, value);
        return (null, fields, null);
    }

    private static Dictionary<string, string?>? ParseSecretFields(
        IReadOnlyList<string> arguments, bool allowRemoval)
    {
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int index = 0; index < arguments.Count; index++)
        {
            bool clear = arguments[index].Equals("--clear-secret-field", StringComparison.OrdinalIgnoreCase);
            if (!clear && !arguments[index].Equals("--secret-field", StringComparison.OrdinalIgnoreCase)) continue;
            if (++index >= arguments.Count || (clear && !allowRemoval))
                throw new ArgumentException("Use --secret-field KEY=VALUE to supply a named password, or --clear-secret-field KEY when editing.");
            string entry = arguments[index];
            int separator = clear ? entry.Length : entry.IndexOf('=');
            if (separator <= 0 || entry.StartsWith("--", StringComparison.Ordinal) ||
                !changes.TryAdd(entry[..separator], clear ? null : entry[(separator + 1)..]))
            {
                throw new ArgumentException("Supply each named password field once with a valid key.");
            }
        }

        return changes.Count == 0 ? null : changes;
    }

    private static Guid? ParseConfigurationRevision(IReadOnlyList<string> arguments)
    {
        string? revision = GetOptionalOption(arguments, "revision");
        if (revision is null) return null;
        return Guid.TryParseExact(revision, "D", out Guid value) ? value
            : throw new ArgumentException("The --revision option requires a configuration revision from instance list --json.");
    }

    private Task<AdapterAuthorizationStatus> RunAuthorizationCommandAsync(MirrorPulseCliCommand command, CancellationToken token)
    {
        IReadOnlyList<string> args = command.Arguments;
        if (command.Path[1].Equals("auth-start", StringComparison.OrdinalIgnoreCase))
            return _client.StartInstanceAuthorizationAsync(new(GetRequiredOption(args, "install-id"),
                GetRequiredOption(args, "callback"), ParseMap(args, "config"), GetOptionalOption(args, "instance-id"),
                ParseConfigurationRevision(args), GetOptionalOption(args, "draft-id")), token);

        if (args.Count != 1 || !Guid.TryParseExact(args[0], "D", out Guid id) || id == Guid.Empty)
            throw new ArgumentException("Provide one authorization ID returned by instance auth-start.");
        return command.Path[1].Equals("auth-cancel", StringComparison.OrdinalIgnoreCase)
            ? _client.CancelInstanceAuthorizationAsync(id, token) : _client.PollInstanceAuthorizationAsync(id, token);
    }

    private static Guid[]? ParseAuthorizationIds(IReadOnlyList<string> arguments)
    {
        var ids = new List<Guid>();
        for (int index = 0; index < arguments.Count; index++)
        {
            if (!arguments[index].Equals("--authorization", StringComparison.OrdinalIgnoreCase)) continue;
            if (++index >= arguments.Count || !Guid.TryParseExact(arguments[index], "D", out Guid id) || id == Guid.Empty)
                throw new ArgumentException("The --authorization option requires an ID returned by instance auth-start.");
            ids.Add(id);
        }
        return ids.Count == 0 ? null : ids.ToArray();
    }

    private static (Guid Id, Guid OperationId, bool Recursive) ParseRetirementOptions(IReadOnlyList<string> arguments, bool preparation)
    {
        if (arguments.Count == 0 || !Guid.TryParse(arguments[0], out Guid id) || id == Guid.Empty)
            throw new ArgumentException("Retirement requires one non-empty member or operation ID.");
        Guid operationId = Guid.NewGuid();
        bool recursive = false, operationSpecified = false;
        for (int index = 1; index < arguments.Count; index++)
        {
            if (arguments[index].Equals("--recursive", StringComparison.OrdinalIgnoreCase) && !recursive) recursive = true;
            else if (preparation && arguments[index].Equals("--operation-id", StringComparison.OrdinalIgnoreCase) && !operationSpecified &&
                ++index < arguments.Count && Guid.TryParse(arguments[index], out operationId) && operationId != Guid.Empty) operationSpecified = true;
            else throw new ArgumentException("Retirement accepts --recursive once and preparation also accepts --operation-id GUID once.");
        }
        return (id, operationId, recursive);
    }

    private async Task<MirrorPulseHostStatus> StartAsync(CancellationToken cancellationToken)
    {
        await _startup.EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        // A verified running Host is the result. A second start RPC can race
        // other simultaneous clients after the readiness observation.
        return await _client.WaitForHostReadyAsync(cancellationToken).ConfigureAwait(false);
    }

}

public static class MirrorPulseCliExitCodeMapper
{
    public static int From(ControlError error) => error switch
    {
        _ when error.Code == MirrorPulseControlErrorCodes.RequestTimeout ||
                error.Code == MirrorPulseControlErrorCodes.HostStartTimeout =>
            MirrorPulseControlExitCodes.Timeout,
        { Code: MirrorPulseControlErrorCodes.RootLabelPendingRemoteBatch } => MirrorPulseControlExitCodes.Pending,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Validation } => MirrorPulseControlExitCodes.Validation,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Authentication } => MirrorPulseControlExitCodes.Authentication,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Authorization } => MirrorPulseControlExitCodes.Authorization,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Network } => MirrorPulseControlExitCodes.Unavailable,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Conflict } => MirrorPulseControlExitCodes.Conflict,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Unsupported } => MirrorPulseControlExitCodes.Unsupported,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Storage } => MirrorPulseControlExitCodes.Storage,
        { Category: MirrorPulse.Core.Contracts.ErrorCategory.Cancelled } => MirrorPulseControlExitCodes.Cancelled,
        _ => MirrorPulseControlExitCodes.Internal
    };
}

public static class MirrorPulseCliHostOperationsError
{
    public static async Task<int> WriteAsync(
        ControlError error,
        bool json,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        int exitCode = MirrorPulseCliExitCodeMapper.From(error);
        if (!json)
        {
            var text = output is LocalizedOutput selected ? selected.Text : ProductText.Select("en-US", []);
            await output.WriteLineAsync(ControlMessageText.Describe(error.Code, text)).ConfigureAwait(false);
            return exitCode;
        }
        await MirrorPulseCliOutputFormatter.WriteErrorAsync(
            exitCode,
            error.Code,
            error.Message,
            json,
            output,
            cancellationToken).ConfigureAwait(false);
        return exitCode;
    }
}
