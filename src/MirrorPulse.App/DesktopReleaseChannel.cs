namespace MirrorPulse.App;

internal static class DesktopReleaseChannel
{
    private static readonly Uri Standard = new("https://github.com/mirrorpulse/MirrorPulse/releases");

    internal static Uri? ForEdition(string editionId) => editionId == "standard" ? Standard : null;
}
