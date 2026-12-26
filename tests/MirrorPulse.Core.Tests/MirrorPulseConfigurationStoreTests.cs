using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class MirrorPulseConfigurationStoreTests
{
    [TestMethod]
    public async Task StoreRoundTripsConfigurationAndUsesAtomicReplacement()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mirrorpulse-config-{Guid.NewGuid():N}");
        try
        {
            var path = Path.Combine(root, "config.json");
            var store = new MirrorPulseConfigurationStore(path);
            var installation = InstallId.New();
            var configuration = new MirrorPulseConfiguration(
                MirrorPulseConfiguration.CurrentSchemaVersion,
                "zh-CN",
                true,
                false,
                new[] { installation }, theme: "Dark");

            await store.SaveAsync(configuration);
            var loaded = await store.LoadAsync();

            Assert.IsNotNull(loaded);
            Assert.AreEqual(configuration.Locale, loaded.Locale);
            Assert.AreEqual("Dark", loaded.Theme);
            Assert.ThrowsExactly<ArgumentException>(() =>
                new MirrorPulseConfiguration(1, "en-US", false, false, [], theme: "Unsupported"));
            Assert.AreEqual(configuration.DeveloperMode, loaded.DeveloperMode);
            Assert.AreEqual(installation, loaded.EnabledInstallations.Single());
            Assert.IsFalse(Directory.EnumerateFiles(root, "*.tmp").Any());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task HostOnlyDefaultsMissingSettingsAndCanRetryAfterRepair()
    {
        using var root = new TemporarySettingsDirectory();
        var store = new MirrorPulseConfigurationStore(Path.Combine(root.Path, "config.json"));
        Assert.IsNull(await store.LoadForHostAsync());
        Directory.CreateDirectory(store.FilePath);
        var denied = await Assert.ThrowsExactlyAsync<ConfigurationReadException>(() => store.LoadForHostAsync());
        Assert.IsFalse(denied.Message.Contains(root.Path, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(store.FilePath);
        const string broken = "{invalid";
        await File.WriteAllTextAsync(store.FilePath, broken);
        await Assert.ThrowsExactlyAsync<ConfigurationReadException>(() => store.LoadForHostAsync());
        Assert.AreEqual(broken, await File.ReadAllTextAsync(store.FilePath));
        var error = MirrorPulseHostStartupCoordinator.StartupExit(ConfigurationReadException.HostExitCode);
        Assert.AreEqual(ConfigurationReadException.Code, error.Code);
        Assert.IsTrue(error.Retryable);
        foreach (var locale in ProductText.Languages)
            StringAssert.Contains(ControlMessageText.Describe(error.Code, ProductText.Select(locale.Value, [])), "config.json");
        await store.SaveAsync(new MirrorPulseConfiguration(1, "fr-FR", false, false, []));
        Assert.AreEqual("fr-FR", (await store.LoadForHostAsync())?.Locale);
    }

    private sealed class TemporarySettingsDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("mp-settings-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [TestMethod]
    public async Task StoreReturnsNullForMissingFileAndRejectsCorruptDocument()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mirrorpulse-config-{Guid.NewGuid():N}");
        try
        {
            var path = Path.Combine(root, "config.json");
            var store = new MirrorPulseConfigurationStore(path);

            Assert.IsNull(await store.LoadAsync());
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(path, "{\"schemaVersion\":999}");

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.LoadAsync());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
