using Microsoft.Windows.AppNotifications;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Localization;
using Windows.Storage;
using Windows.System.UserProfile;

namespace MirrorPulse.Host;

/// <summary>Publishes conflict notifications even when the WinUI process is not open.</summary>
public sealed class MirrorPulseSystemNotificationPublisher : IDisposable
{
    private bool _registered;
    private bool _disposed;

    public MirrorPulseSystemNotificationPublisher()
    {
        try
        {
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception)
        {
            // Notification support is optional on development and restricted Windows hosts.
        }
    }

    public ValueTask PublishAsync(
        MirrorPulseConflictRecord conflict,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_registered)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            var text = ProductText.Select(ReadLanguagePreference(), GlobalizationPreferences.Languages);
            string xml = ConflictToast.Render(conflict.ConflictId, conflict.RelativePath, text);
            var notification = new AppNotification(xml) { Tag = conflict.ConflictId.ToString("N") };
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A preference, payload or delivery failure must not interrupt conflict persistence.
        }
        return ValueTask.CompletedTask;
    }

    private static string? ReadLanguagePreference()
    {
        string? preferred = null;
        try
        {
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(ProductText.DisplayLanguagePreference, out var value))
                preferred = value as string;
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // A development Host can run without package preferences.
        }
        return preferred;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_registered)
        {
            AppNotificationManager.Default.Unregister();
        }

        _disposed = true;
    }
}
