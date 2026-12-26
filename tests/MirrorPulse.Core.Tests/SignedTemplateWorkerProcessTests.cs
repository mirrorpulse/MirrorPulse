using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SignedTemplateWorkerProcessTests
{
    [TestMethod]
    [TestCategory("TemplatePackage")]
    public async Task SignedV2TemplateInstallsAndRunsThroughProductionSupervisor()
    {
        string? package = Environment.GetEnvironmentVariable("MP_TEMPLATE_PACKAGE");
        string? publicKey = Environment.GetEnvironmentVariable("MP_TEMPLATE_PUBLIC_KEY");
        bool official = Environment.GetEnvironmentVariable("MP_TEMPLATE_OFFICIAL_SIGNED") == "true";
        if (string.IsNullOrEmpty(package) || (!official && string.IsNullOrEmpty(publicKey)))
            Assert.Inconclusive("Requires the independent template package gate.");
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-template-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        string runtime = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
        try
        {
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            if (!official)
            {
                // Only the disposable catalog of the isolated build fixture trusts this test key.
                string pem = await File.ReadAllTextAsync(publicKey!);
                using RSA publisher = AdapterPublisherTrust.Import(pem);
                var review = await catalog.ReviewAdapterAsync(package!, runtime, pem, CancellationToken.None);
                Assert.IsFalse(review.Trusted);
                Assert.IsTrue(review.Identity.Signer is "MirrorPulse Dry Run" || review.Identity.Signer == review.Identity.Publisher);
                await catalog.TrustAdapterPublisherAsync(package!, runtime, pem, review,
                    AdapterPublisherTrust.Fingerprint(publisher), CancellationToken.None);
            }
            InstalledAdapter installed = await catalog.InstallSignedAdapterAsync(package!, package! + ".signature.json",
                Path.Combine(directory, "installed"), runtime);
            Assert.AreEqual(!official, installed.PublisherKeySha256 is not null);
            Assert.IsTrue(installed.IsSigned);
            Assert.AreEqual(2, installed.Manifest.Protocol.Minimum);
            Assert.AreEqual(2, installed.Manifest.Protocol.Maximum);
            AdapterInstance instance = await catalog.CreateInstanceAsync(installed.InstallId, "Memory",
                new Dictionary<string, string>(), [], Path.Combine(directory, "files"), Path.Combine(directory, "transfers"));
            InstanceId instanceId = instance.InstanceId;
            MirrorPulseAdapterTopology topology = await catalog.ReadAdapterTopologyAsync();
            AdapterManifest retained = topology.Installations.Single().Manifest;
            if (retained.SchemaVersion == 2)
            {
                Assert.HasCount(1, retained.RootDefinitions);
                Assert.HasCount(1, topology.Roots);
                AdapterPackagePresentation presentation = retained.Presentation ?? throw new InvalidDataException("Package presentation was lost.");
                Assert.AreEqual("assets/logo.png", presentation.LogoPath);
                AdapterPackageLocale english = presentation.Resolve("en-US");
                Assert.AreEqual("Sample storage Adapter", english.Title);
                Assert.AreEqual(english.Title, presentation.Resolve("de-DE").Title);
                if (presentation.Locales.TryGetValue("es-es", out var spanish))
                {
                    Assert.AreNotEqual(english.Title, spanish.Title);
                    Assert.AreEqual(spanish, presentation.Resolve("es-ES"));
                    Assert.AreEqual(spanish, presentation.Resolve("es-MX"));
                }
                else
                    Assert.AreEqual(english.Title, presentation.Resolve("es-ES").Title);
                foreach (var locale in presentation.Locales)
                {
                    Assert.AreEqual(locale.Value, presentation.Resolve(locale.Key));
                    Assert.HasCount(english.Controls.Count, locale.Value.Controls);
                    if (locale.Key is not "en-us") Assert.AreNotEqual(english.Title, locale.Value.Title);
                }
                Assert.AreEqual(AdapterPackageFormKind.Heading, english.Controls[0].Kind);
            }

            string[] roots = retained.RootDefinitions.Select(root => root.Key).ToArray();
            string sourceRoot = roots[0];
            string destinationRoot = roots[^1];
            await using var supervisor = new AdapterInstanceProcessSupervisor(catalog, new WindowsCredentialManagerStore());
            await supervisor.StartAsync(topology);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while ((await catalog.ReadInstanceRuntimeStateAsync(instanceId, timeout.Token))?.Phase != "Connected")
                await Task.Delay(25, timeout.Token);
            foreach (string root in roots)
            {
                MirrorPulseWorkerDirectoryPage page = await supervisor.ReadDirectoryPageAsync(new(instanceId, "", ReadOnlyMemory<byte>.Empty, 1, root), timeout.Token);
                Assert.HasCount(1, page.Entries);
                string expected = "Memory source: " + root + "\n";
                await using Stream content = await supervisor.ReadRangeAsync(new(instanceId, "readme.txt", ReadOnlyMemory<byte>.Empty, 0,
                    System.Text.Encoding.UTF8.GetByteCount(expected), root), timeout.Token);
                using var reader = new StreamReader(content);
                Assert.AreEqual(expected, await reader.ReadToEndAsync(timeout.Token));
            }
            using var upload = new MemoryStream(new byte[] { 4, 5, 6 });
            string revision = await supervisor.UploadAsync(new(instanceId, "upload.bin", null, upload, upload.Length, Guid.NewGuid(), RootKey: sourceRoot), timeout.Token);
            if (sourceRoot != destinationRoot)
            {
                Assert.IsNull(await supervisor.StatAsync(new(instanceId, "upload.bin", destinationRoot), timeout.Token));
            }
            Guid operation = Guid.NewGuid();
            var move = new MirrorPulseWorkerMoveRequest(instanceId, "upload.bin", "moved.bin", revision, false, operation, sourceRoot, destinationRoot);
            Assert.AreEqual(revision, await supervisor.MoveAsync(move, timeout.Token));
            Assert.AreEqual(revision, await supervisor.MoveAsync(move, timeout.Token));
            Assert.AreEqual("directory", await supervisor.CreateDirectoryAsync(new(instanceId, sourceRoot, "empty", Guid.NewGuid()), timeout.Token));
            await supervisor.DeleteAsync(new(instanceId, "moved.bin", revision, false, Guid.NewGuid(), destinationRoot), timeout.Token);
            Assert.IsNull(await supervisor.StatAsync(new(instanceId, "moved.bin", destinationRoot), timeout.Token));
            Assert.IsEmpty(Directory.EnumerateFiles(instance.TransferCacheDirectory));
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            using var interrupted = new InterruptAfterFirstChunk(canceled);
            await Assert.ThrowsAsync<OperationCanceledException>(() => supervisor.UploadAsync(new(instanceId,
                "canceled.bin", null, interrupted, interrupted.Length, Guid.NewGuid(), RootKey: sourceRoot), canceled.Token).AsTask());
            Assert.IsNull(await supervisor.StatAsync(new(instanceId, "canceled.bin", sourceRoot), timeout.Token));
            Assert.IsEmpty(Directory.EnumerateFiles(instance.TransferCacheDirectory), "CancelAck follows lease removal.");
            using var nextUpload = new MemoryStream(new byte[] { 7 });
            await supervisor.UploadAsync(new(instanceId, "after-cancel.bin", null, nextUpload, 1, Guid.NewGuid(), RootKey: destinationRoot), timeout.Token);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private sealed class InterruptAfterFirstChunk(CancellationTokenSource cancellation) : MemoryStream(new byte[1024 * 1024 + 1], false)
    {
        private int _reads;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 2) cancellation.Cancel();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
