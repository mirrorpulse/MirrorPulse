using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SyncStatusPageTests
{
    [TestMethod]
    public void SyncStatusPageSurfacesOfflineAndTransferProgressState()
    {
        string repository = FindRepositoryRoot();
        string markup = File.ReadAllText(Path.Combine(repository, "src", "MirrorPulse.App", "SyncStatusPage.xaml"));
        string code = File.ReadAllText(Path.Combine(repository, "src", "MirrorPulse.App", "SyncStatusPage.xaml.cs"));

        StringAssert.Contains(markup, "OfflineNotice");
        StringAssert.Contains(code, "Sync.OfflineCount");
        StringAssert.Contains(ProductText.Select("en-US", []).Format("Sync.OfflineCount", 2), "files remain visible locally");
        StringAssert.Contains(code, "TransferProgress");
        StringAssert.Contains(code, "Sync.BytesTransferred");
        StringAssert.Contains(code, "Sync.BytesTotal");
    }

    private static string FindRepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "MirrorPulse.sln")))
        {
            directory = Directory.GetParent(directory)?.FullName;
        }

        return directory ?? throw new DirectoryNotFoundException("The MirrorPulse repository root was not found.");
    }
}
