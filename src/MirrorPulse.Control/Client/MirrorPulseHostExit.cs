using System.Diagnostics;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Control.Client;

public static class MirrorPulseHostExit
{
    public static async Task WaitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Process process;
        try { process = Process.GetProcessById(processId); }
        catch (ArgumentException) { return; }

        using (process)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(timeout);
            try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new MirrorPulseControlException(new ControlError(
                    MirrorPulseControlErrorCodes.RequestTimeout,
                    "The MirrorPulse Host did not exit after its lifecycle command.",
                    ErrorCategory.Native, retryable: true));
            }
        }
    }
}
