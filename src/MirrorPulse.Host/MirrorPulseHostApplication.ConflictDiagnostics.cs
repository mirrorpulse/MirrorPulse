using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private Task<MirrorPulseAppStatusResponse> ResolveConflictAsync(Guid conflictId, MirrorPulseConflictAction action,
        CancellationToken cancellationToken) => _conflictService.SubmitConflictAsync(new(conflictId, action), cancellationToken);

    private Task<MirrorPulseConflictCommandResult> DispatchConflictAsync(ConflictRequestIntent intent,
        CancellationToken cancellationToken) => MirrorPulseConflictCommandDiagnostics.RunAsync(intent.Request.ConflictId,
            () => _conflictService.ResolveConflictCoreAsync(intent, cancellationToken), async entry =>
            {
                using var log = new LocalRollingLogWriter(Path.Combine(_paths.DataRootPath, "logs", "cloud-files"));
                await log.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
            });
}
