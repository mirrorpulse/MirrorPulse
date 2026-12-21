using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace MirrorPulse.App;

internal static class LiveRegion
{
    internal static void Announce(FrameworkElement element)
    {
        if (element.IsLoaded && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
