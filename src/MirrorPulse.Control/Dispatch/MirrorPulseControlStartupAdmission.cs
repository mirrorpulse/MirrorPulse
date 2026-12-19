using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Control.Dispatch;

/// <summary>Keeps SDK-dependent requests closed while exposing lifecycle observation and cancellation.</summary>
public static class MirrorPulseControlStartupAdmission
{
    public static ControlResponseEnvelope? Reject(MirrorPulseLifecycleState state, ControlRequestEnvelope request, bool registrationSuspended = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (registrationSuspended && state == MirrorPulseLifecycleState.Degraded &&
            request.Command == MirrorPulseControlCommands.SettingsGet) return null;
        if (registrationSuspended && state == MirrorPulseLifecycleState.Degraded &&
            request.Command == MirrorPulseControlCommands.SettingsSet)
        {
            try
            {
                var update = MirrorPulseControlJsonCodec.Deserialize<MirrorPulseSettingsUpdateArguments>(
                    System.Text.Encoding.UTF8.GetBytes(request.Arguments.GetRawText()));
                if (update == new MirrorPulseSettingsUpdateArguments(Confirmed: true, Remount: true) ||
                    update == new MirrorPulseSettingsUpdateArguments(PreviewRemoval: true)) return null;
            }
            catch (InvalidDataException) { /* Keep malformed requests outside the management boundary. */ }
        }
        if (!registrationSuspended && state is (MirrorPulseLifecycleState.Running or MirrorPulseLifecycleState.Degraded) ||
            request.Command is MirrorPulseControlCommands.HostStatus or MirrorPulseControlCommands.HostStart or
                MirrorPulseControlCommands.HostStop or MirrorPulseControlCommands.HostRestart) return null;
        return ControlResponseEnvelope.Failure(request.RequestId, new ControlError(MirrorPulseControlErrorCodes.HostBusy,
            "The Host has not completed initialization or is stopping.", ErrorCategory.Native, retryable: true));
    }
}
