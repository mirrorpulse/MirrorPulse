using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private readonly BackgroundCommandRegistry _background;

    private MirrorPulseControlOperation BackgroundReceipt(MirrorPulseUserCommandRecord record)
    {
        string? result = record.State == "completed" ? record.Action switch
        {
            MirrorPulseControlCommands.DiagnosticsCollect => _catalog.DiagnosticDestination(record.CommandId),
            MirrorPulseControlCommands.AdapterInstall => new InstallId(record.CommandId).ToString(),
            _ => null
        } : null;
        return new(record.CommandId.ToString("D"), record.Action, record.TargetId, record.State, ResultReference: result);
    }

    private async Task<MirrorPulseControlOperation> StartBackgroundAsync(OperationStartArguments request, CancellationToken token)
    {
        Guid id = request.OperationId;
        Func<BackgroundCommandRegistry.Execution, Task> execute;
        string intent;
        if (request.RelativePath is not null && request.Action is not (MirrorPulseControlCommands.PinFile or MirrorPulseControlCommands.FreeSpace))
            throw new ArgumentException("This action does not accept a file path.");
        switch (request.Action)
        {
            case MirrorPulseControlCommands.PinFile or MirrorPulseControlCommands.FreeSpace
                when !request.Force && !request.IncludeLogs && request.PackagePath is null &&
                     request.RelativePath is { Length: > 0 and <= 32767 } path && !Path.IsPathRooted(path) &&
                     !path.Contains(':') && !path.Replace('\\', '/').Split('/').Any(segment =>
                         string.IsNullOrWhiteSpace(segment) || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ')):
                intent = path;
                execute = run => _session.ChangeFileAvailabilityAsync(path, request.Action == MirrorPulseControlCommands.PinFile,
                    run.BeginCommit, run.Token).AsTask();
                break;
            case MirrorPulseControlCommands.AdapterInstall when !request.Force && !request.IncludeLogs &&
                request.PackagePath is { } source && Path.IsPathFullyQualified(source) &&
                string.Equals(Path.GetExtension(source), ".mpadapter", StringComparison.OrdinalIgnoreCase):
                intent = Path.GetFullPath(source);
                execute = run => _catalog.InstallSignedAdapterAsync(intent, intent + ".signature.json",
                    Path.Combine(_paths.DataRootPath, "adapters", "installed"), GetAdapterRuntimeIdentifier(),
                    id, run.BeginCommit, run.Token);
                break;
            case MirrorPulseControlCommands.SyncRefresh when request.PackagePath is null && !request.IncludeLogs:
                intent = request.Force ? "force" : "normal";
                execute = run => RefreshAsync(new(request.Force), true, run.Token);
                break;
            case MirrorPulseControlCommands.DiagnosticsCollect when request.PackagePath is null && !request.Force:
                intent = request.IncludeLogs ? "logs" : "snapshot";
                execute = run => CollectDiagnosticsAsync(new(request.IncludeLogs, _catalog.DiagnosticDestination(id)),
                    async (temporary, token) =>
                    {
                        await _catalog.PrepareDiagnosticPublicationAsync(id, temporary, token).ConfigureAwait(false);
                        run.BeginCommit();
                    }, run.Token);
                break;
            default:
                throw new ArgumentException("Invalid operation arguments.");
        }
        return BackgroundReceipt(await _background.StartAsync(id, request.Action, intent, execute, token).ConfigureAwait(false));
    }
}
