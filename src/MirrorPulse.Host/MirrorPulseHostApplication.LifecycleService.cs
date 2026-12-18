using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private sealed class LifecycleService(MirrorPulseHostApplication owner)
    {
        internal async Task<MirrorPulseHostStatus> StartRequestedAsync(
            HostLifecycleArguments arguments,
            CancellationToken cancellationToken)
        {
            if (owner._state == MirrorPulseLifecycleState.Created)
            {
                await owner.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (owner._state == MirrorPulseLifecycleState.Failed)
            {
                throw new InvalidOperationException("The MirrorPulse Host failed during startup and must be restarted.");
            }

            return owner.GetHostStatus();
        }

        internal Task<MirrorPulseHostStatus> StopRequestedAsync(
            HostLifecycleArguments arguments,
            CancellationToken cancellationToken) =>
            RequestStopAsync("stop", arguments, cancellationToken);

        internal Task<MirrorPulseHostStatus> RestartRequestedAsync(
            HostLifecycleArguments arguments,
            CancellationToken cancellationToken) =>
            RequestStopAsync("restart", arguments, cancellationToken);

        private Task<MirrorPulseHostStatus> RequestStopAsync(
            string action,
            HostLifecycleArguments arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!owner.IsRunning && owner._state is not (MirrorPulseLifecycleState.Starting or MirrorPulseLifecycleState.Stopping))
            {
                throw new InvalidOperationException("The MirrorPulse Host is not running.");
            }

            owner._requestedAction = action;
            owner._state = MirrorPulseLifecycleState.Stopping;
            _ = CancelAfterResponseAsync();
            return Task.FromResult(owner.GetHostStatus());
        }

        internal async Task CancelAfterResponseAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
                owner._shutdown.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
