using Microsoft.Windows.AppNotifications;
using MirrorPulse.Core;
using MirrorPulse.Core.Conflicts;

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

        string target = ConflictNavigation.Create(conflict.ConflictId).AbsoluteUri;
        var notification = new AppNotification($"""
            <toast activationType="protocol" launch="{target}">
              <visual><binding template="ToastGeneric">
                <text>{System.Security.SecurityElement.Escape(ProductInfo.Name)} file conflict</text>
                <text>{System.Security.SecurityElement.Escape(conflict.RelativePath)} needs your attention.</text>
              </binding></visual>
              <actions><action activationType="protocol" arguments="{target}" content="View conflict"/></actions>
            </toast>
            """) { Tag = conflict.ConflictId.ToString("N") };
        try
        {
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception)
        {
            // A toast failure must not interrupt remote synchronization or conflict persistence.
        }

        return ValueTask.CompletedTask;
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
