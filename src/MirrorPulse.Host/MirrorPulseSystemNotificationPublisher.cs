using Microsoft.Windows.AppNotifications;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Localization;
using Windows.Storage;
using Windows.System.UserProfile;
using static System.Security.SecurityElement;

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
        var text = ProductText.Select(preferred, GlobalizationPreferences.Languages);
        string title = Escape(text.Get("Notice.Title"))!;
        string body = Escape(text.Format("Notice.Body", text.LeftToRight(conflict.RelativePath)))!;
        string open = Escape(text.Get("Notice.Open"))!;
        var notification = new AppNotification($"""
            <toast activationType="protocol" launch="{target}">
              <visual><binding template="ToastGeneric">
                <text lang="{text.Locale.Value}">{title}</text>
                <text lang="{text.Locale.Value}">{body}</text>
              </binding></visual>
              <actions><action activationType="protocol" arguments="{target}" content="{open}"/></actions>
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
