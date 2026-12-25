using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class AccessibilityResourceTests
{
    private static readonly string[] RequiredKeys = [
        "Accessibility.AppShell.Name",
        "Accessibility.Navigation.Name",
        "Accessibility.AdapterList.Name",
        "Accessibility.InstallButton.Name",
        "Accessibility.SyncStatus.Name",
    ];

    [TestMethod]
    public void AccessibilityKeysExistInEverySupportedLocale()
    {
        foreach (var locale in ProductText.Languages)
        {
            var resources = ProductText.Select(locale.Value, []).Strings;

            foreach (var key in RequiredKeys)
            {
                Assert.IsTrue(resources.TryGetValue(key, out var value));
                Assert.IsFalse(string.IsNullOrWhiteSpace(value));
            }
        }
    }
}
