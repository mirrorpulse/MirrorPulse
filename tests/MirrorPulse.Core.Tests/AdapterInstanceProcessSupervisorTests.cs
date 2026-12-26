using System.Text.Json;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Worker.ProtocolFixture;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class AdapterInstanceProcessSupervisorTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnabledInstanceChecksInventoryBeforeLaunchAndDisabledInstanceStaysOffline(bool changed)
    {
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        string executable = Path.ChangeExtension(typeof(ProtocolFixtureMarker).Assembly.Location, ".exe");
        AdapterId adapterId = AdapterId.Parse("example.drive");
        InstallId installId = InstallId.New();
        InstanceId enabledId = InstanceId.New();
        InstanceId disabledId = InstanceId.New();
        var manifest = new AdapterManifest(1, adapterId, "Example", "1.0.0",
            new ProtocolVersionRange(1, 1), new Dictionary<string, string>
            {
                ["win-x64"] = Path.GetFileName(executable),
                ["win-arm64"] = Path.GetFileName(executable),
            }, new AdapterInstallPolicy(null), new AdapterInstancePolicy(null, null),
            new AdapterCapabilities(true, false, true, true), ["en-US"], "1.0.0");
        var installation = WorkerFixtureInstallation.Create(manifest, installId, executable);
        AdapterInstance MakeInstance(InstanceId id, bool enabled) => new(adapterId, installId, id,
            enabled ? "Enabled" : "Disabled", new Dictionary<string, string>(), [],
            Path.Combine(root, id.ToString(), "files"), Path.Combine(root, id.ToString(), "transfers"),
            enabled, enabled ? AdapterLifecycleState.Enabled : AdapterLifecycleState.Disabled,
            null, DateTimeOffset.UtcNow);
        AdapterInstance enabledInstance = MakeInstance(enabledId, true);
        AdapterInstance disabledInstance = MakeInstance(disabledId, false);
        var topology = new MirrorPulseAdapterTopology([installation], [enabledInstance, disabledInstance], []);
        try
        {
            Directory.CreateDirectory(enabledInstance.TransferCacheDirectory);
            await File.WriteAllTextAsync(Path.Combine(enabledInstance.TransferCacheDirectory, ".mp-startup-fixture-mode"),
                "RejectConfiguration");
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            await catalog.SaveAdapterTopologyAsync(topology);
            if (changed)
                await File.AppendAllTextAsync(Path.Combine(installation.InstallationDirectory,
                    "MirrorPulse.Worker.ProtocolFixture.runtimeconfig.json"), " ");
            await using (var supervisor = new AdapterInstanceProcessSupervisor(catalog,
                new WindowsCredentialManagerStore(), diagnosticsDirectory: Path.Combine(root, "diagnostics")))
            {
                await supervisor.StartAsync(topology);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (true)
                {
                    MirrorPulseInstanceRuntimeState? state = await catalog.ReadInstanceRuntimeStateAsync(
                        enabledId, timeout.Token);
                    if (changed ? state?.Phase == "Worker failed" && state.LastErrorCode == nameof(InvalidDataException)
                        : state?.Phase == "Worker error" && state.LastErrorCode == "InvalidConfiguration")
                    {
                        break;
                    }

                    await Task.Delay(50, timeout.Token);
                }

                MirrorPulseInstanceRuntimeState? offline = await catalog.ReadInstanceRuntimeStateAsync(disabledId);
                Assert.AreEqual("Offline", offline?.Phase);
                Assert.IsFalse(supervisor.IsConnected(disabledId));
                string retained = await WorkerFailureTestDiagnostics.ReadAsync(Path.Combine(root, "diagnostics"));
                SafeLogEntry entry = JsonSerializer.Deserialize<SafeLogEntry[]>(retained)!.Single();
                if (changed)
                {
                    Assert.AreEqual("False", entry.Fields["workerProcessStarted"]);
                    Assert.AreEqual("False", entry.Fields["workerPipeConnected"]);
                    return;
                }
                Assert.AreEqual("ReceiveFrames", entry.Fields["workerStage"]);
                Assert.AreEqual("True", entry.Fields["workerProcessStarted"]);
                Assert.AreEqual("True", entry.Fields["workerPipeConnected"]);
                Assert.AreEqual("False", entry.Fields["workerDeadlineExpired"]);
                Assert.AreEqual("InvalidConfiguration", entry.Fields["workerFailureCode"]);
                Assert.IsFalse(retained.Contains("secret", StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
