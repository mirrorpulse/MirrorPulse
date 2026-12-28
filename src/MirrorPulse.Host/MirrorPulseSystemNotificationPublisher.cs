using Microsoft.Win32;
using MirrorPulse.Core;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Localization;
using Windows.Data.Xml.Dom;
using Windows.System.UserProfile;
using Windows.UI.Notifications;

namespace MirrorPulse.Host;

/// <summary>Publishes conflict notifications even when the WinUI process is not open.</summary>
public sealed class MirrorPulseSystemNotificationPublisher : IDisposable
{
    private readonly ToastNotifier? _notifier;
    private bool _disposed;

    public MirrorPulseSystemNotificationPublisher()
    {
        try
        {
            // The MSI shortcut owns this stable ID. Notification actions use
            // the edition protocol, even when the Host has since exited.
            _notifier = ToastNotificationManager.CreateToastNotifier(ProductInfo.Edition.IdentityPrefix + ".Desktop");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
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
        if (_notifier is null)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            var text = ProductText.Select(ReadLanguagePreference(), GlobalizationPreferences.Languages);
            string xml = ConflictToast.Render(conflict.ConflictId, conflict.RelativePath, text);
            var document = new XmlDocument();
            document.LoadXml(xml);
            _notifier.Show(new ToastNotification(document) { Tag = conflict.ConflictId.ToString("N") });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A preference, payload or delivery failure must not interrupt conflict persistence.
        }
        return ValueTask.CompletedTask;
    }

    private static string? ReadLanguagePreference()
    {
        using var preferences = Registry.CurrentUser.OpenSubKey(ProductInfo.Edition.UserRegistryKey);
        return preferences?.GetValue(ProductText.DisplayLanguagePreference) as string;
    }

    public void Dispose() => _disposed = true;
}
