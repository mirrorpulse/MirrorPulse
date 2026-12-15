using Windows.ApplicationModel;

namespace MirrorPulse.Host;

internal static class EditionStartup
{
    internal static async Task<StartupTaskState?> ReadAsync(bool? requested = null)
    {
        StartupTask? task;
        try
        {
            _ = Package.Current.Id.Name;
            task = await StartupTask.GetAsync("MirrorPulseStartup");
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException)
        {
            task = null;
        }

        if (task is null)
        {
            if (requested.HasValue)
                throw new InvalidOperationException("Startup requires an installed edition with a registered sign-in task.");
            return null;
        }

        if (requested is not bool enable) return task.State;
        if (task.State == StartupTaskState.Disabled && enable)
            await task.RequestEnableAsync();
        else if (task.State == StartupTaskState.Enabled && !enable)
            task.Disable();

        var state = (await StartupTask.GetAsync("MirrorPulseStartup")).State;
        if (IsEnabled(state) != enable)
            throw new InvalidOperationException($"Windows controls the startup task ({state}).");
        return state;
    }

    internal static bool IsEnabled(StartupTaskState? state) =>
        state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
}
