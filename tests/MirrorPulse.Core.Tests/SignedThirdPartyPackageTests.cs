using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Workers;
using MirrorPulse.Worker.ProtocolFixture;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SignedThirdPartyPackageTests
{
    [TestMethod]
    [DataRow("1.0.0", 1, true, "1.0.0")]
    [DataRow("999.0.0", 1, false, "1.0.0")]
    [DataRow("1.0.0", 2, true, "1.0.0")]
    [DataRow("1.0.0", 3, false, "1.0.0")]
    [DataRow("1.0.0", 2, true, "1.0.0-preview.1")]
    [DataRow("1.0.0", 2, true, "1.0.0.0")]
    [DataRow("1.0.0", 2, false, "1.0.0-preview.0")]
    [DataRow("1.0.0", 2, false, "1.0.0-rc.1")]
    [DataRow("1.0.0", 2, false, "01.0.0")]
    public async Task ExplicitlyTrustedPublisherCanInstallOnlyCompatibleStandalonePackage(
        string minimumProductVersion, int workerProtocol, bool compatible, string packageVersion)
    {
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-third-party", Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source");
        string packagePath = Path.Combine(root, "example.mpadapter");
        Directory.CreateDirectory(source);
        try
        {
            string adapterId = "com.example.cloud";
            string worker = "worker/win-x64/Example.Worker.exe";
            foreach (string runtime in new[] { "win-x64", "win-arm64" })
            {
                string path = Path.Combine(source, "worker", runtime, "Example.Worker.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                byte[] image = await File.ReadAllBytesAsync(Path.ChangeExtension(
                    typeof(ProtocolFixtureMarker).Assembly.Location, ".exe"));
                using (var reader = new PEReader(new MemoryStream(image)))
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(reader.PEHeaders.CoffHeaderStartOffset),
                        (ushort)(runtime == "win-x64" ? Machine.Amd64 : Machine.Arm64));
                }
                await File.WriteAllBytesAsync(path, image);
            }

            string localePath = Path.Combine(source, "locales", "en-US.json");
            Directory.CreateDirectory(Path.GetDirectoryName(localePath)!);
            await File.WriteAllTextAsync(localePath, "{\"displayName\":\"Example cloud\"}");
            await File.WriteAllTextAsync(Path.Combine(source, "manifest.json"), JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                adapterId,
                publisher = "Example Publisher",
                version = packageVersion,
                protocol = new { minimum = workerProtocol, maximum = workerProtocol },
                entrypoints = new Dictionary<string, string>
                {
                    ["win-x64"] = worker,
                    ["win-arm64"] = "worker/win-arm64/Example.Worker.exe",
                },
                installPolicy = new { maximumInstallations = (int?)null },
                instancePolicy = new
                {
                    maximumInstances = (int?)null,
                    maximumRootDefinitions = (int?)null
                },
                rootDefinitions = new[]
                {
                    new { key = "cloud", label = "Example cloud", directoryName = "Example cloud",
                        customEntry = false },
                },
                capabilities = new
                {
                    network = true,
                    sourceDirectory = false,
                    remoteChanges = true,
                    rangeRead = true
                },
                locales = new List<string> { "en-US" },
                localeMetadata = new Dictionary<string, object>
                {
                    ["en-US"] = new
                    {
                        displayName = "Example cloud",
                        resourcePath = "locales/en-US.json"
                    },
                },
                configurationFields = new List<object>
                {
                    new { key = "endpoint", label = "Server endpoint", kind = "Text",
                        required = true },
                    new { key = "credentialReference", label = "Password", kind = "Secret",
                        required = false },
                },
                minimumMirrorPulseVersion = minimumProductVersion,
            }));

            AdapterPackageBuildResult package = await AdapterPackageBuilder.BuildAsync(source, packagePath);
            using RSA publisherKey = RSA.Create(2048);
            byte[] signature = publisherKey.SignData(
                PackageManifestHasher.Canonicalize(package.FileManifest),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
            {
                ZipArchiveEntry metadata = archive.CreateEntry(
                    SignedProcessAdapterInstaller.EmbeddedSignaturePath);
                await using Stream output = metadata.Open();
                await JsonSerializer.SerializeAsync(output, new
                {
                    algorithm = RsaPackageSignatureVerifier.Algorithm,
                    signer = "Example Publisher",
                    signature = Convert.ToBase64String(signature),
                    files = package.FileManifest.Files.Select(file => new
                    {
                        path = file.Path,
                        length = file.Length,
                        sha256 = file.Sha256.ToString(),
                    }),
                });
            }

            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"),
                Path.Combine(root, "data"));
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            if (!compatible)
            {
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(packagePath,
                    Path.Combine(root, "missing.signature.json"), Path.Combine(root, "installed"),
                    "win-x64", publisherKey, "Example Publisher"));
                Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync()).Installations);
                Assert.IsFalse(Directory.Exists(Path.Combine(root, "installed")));
                return;
            }
            InstalledAdapter? installed = null;
            if (workerProtocol == 2 && packageVersion == "1.0.0")
            {
                await VerifyScopedPublisherLifecycleAsync(root, packagePath, package.FileManifest, publisherKey);
                string installationRoot = Path.Combine(root, "installed");
                string sidecar = Path.Combine(root, "missing.signature.json");
                using (var archive = ZipFile.OpenRead(packagePath))
                {
                    await using Stream stream = archive.GetEntry(SignedProcessAdapterInstaller.EmbeddedSignaturePath)!.Open();
                    using var metadata = await JsonDocument.ParseAsync(stream);
                    string envelope = metadata.RootElement.GetRawText();
                    foreach (string invalid in new[]
                    {
                        envelope.Replace("Example Publisher", "Other Publisher", StringComparison.Ordinal),
                        envelope.Insert(1, "\"signer\":\"Example Publisher\","),
                        new string(' ', 1024 * 1024 + 1),
                    })
                    {
                        await File.WriteAllTextAsync(sidecar, invalid);
                        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(
                            packagePath, sidecar, installationRoot, "win-x64", publisherKey, "Example Publisher"));
                        Assert.IsFalse(Directory.Exists(installationRoot));
                        Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync()).Installations);
                    }
                    await File.WriteAllTextAsync(sidecar, "  " + envelope);
                }
                var binding = new MirrorPulseProductCatalog.AdapterUpdateBinding(InstanceId.New(), InstallId.New(),
                    new(adapterId, "1.0.1"), AdapterInstallSource.LocalFile, packagePath);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(packagePath,
                    sidecar, installationRoot, "win-x64", publisherKey, "Example Publisher", binding, CancellationToken.None));
                Assert.IsFalse(Directory.Exists(installationRoot));
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(packagePath,
                    sidecar, installationRoot, "win-x64", publisherKey, "Example Publisher",
                    binding with { Identity = new(adapterId, packageVersion) }, CancellationToken.None));
                Assert.IsEmpty(Directory.EnumerateFileSystemEntries(installationRoot));
                Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync()).Installations);

                var previousManifest = new AdapterManifest(1, AdapterId.Parse(adapterId), "Example Publisher", "0.9.0", new(2, 2),
                    new Dictionary<string, string> { ["win-x64"] = worker, ["win-arm64"] = "worker/win-arm64/Example.Worker.exe" },
                    new(null), new(null, 1), new(true, false, true, true), ["en-US"], "1.0.0",
                    [new("cloud", "Example cloud", "Example cloud", false)]);
                var previous = new InstalledAdapter(previousManifest, binding.CurrentInstallId, source, new(new string('A', 64)),
                    AdapterInstallSource.LocalFile, null, true, DateTimeOffset.UtcNow, AdapterLifecycleState.Installed);
                var first = new AdapterInstance(previous.AdapterId, previous.InstallId, binding.InstanceId, "First",
                    new Dictionary<string, string>(), [], root, root, true, AdapterLifecycleState.Installed, null, DateTimeOffset.UtcNow);
                var second = new AdapterInstance(previous.AdapterId, previous.InstallId, InstanceId.New(), "Second",
                    new Dictionary<string, string>(), [], root, root, true, AdapterLifecycleState.Installed, null, DateTimeOffset.UtcNow);
                await catalog.SaveAdapterTopologyAsync(new([previous], [first, second], []));
                var currentBinding = binding with { Identity = new(adapterId, packageVersion) };
                installed = await catalog.InstallSignedAdapterAsync(packagePath, sidecar, installationRoot, "win-x64", publisherKey,
                    "Example Publisher", currentBinding, CancellationToken.None);
                var topology = await catalog.ReadAdapterTopologyAsync();
                Assert.HasCount(2, topology.Installations);
                Assert.HasCount(2, topology.Instances);
                Assert.IsTrue(topology.Instances.All(instance => instance.InstallId == previous.InstallId));
            }
            installed ??= await catalog.InstallSignedAdapterAsync(packagePath,
                Path.Combine(root, "missing.signature.json"), Path.Combine(root, "installed"),
                "win-x64", publisherKey, "Example Publisher");
            Assert.AreEqual(adapterId, installed.AdapterId.ToString());
            Assert.AreEqual(packageVersion, installed.Version);
            byte[] verifiedBytes = await File.ReadAllBytesAsync(packagePath);
            Assert.AreEqual(new Sha256Digest(Convert.ToHexString(SHA256.HashData(verifiedBytes))), installed.PackageSha256);
            Assert.IsTrue(installed.IsSigned);
            Assert.AreEqual("cloud", installed.Manifest.RootDefinitions.Single().Key);
            Assert.AreEqual("endpoint", installed.Manifest.ConfigurationFields[0].Key);
            Assert.AreEqual(AdapterConfigurationFieldKind.Secret,
                installed.Manifest.ConfigurationFields[1].Kind);
            Assert.IsTrue(File.Exists(Path.Combine(installed.InstallationDirectory,
                worker.Replace('/', Path.DirectorySeparatorChar))));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task VerifyInterruptedPublicationAsync(MirrorPulseProductCatalog catalog, string root,
        InstalledAdapter committed, CancellationToken token)
    {
        void LeaveReceipt(Guid id) => File.WriteAllBytes(Path.Combine(root, $".publishing-{id:N}"), id.ToByteArray());
        LeaveReceipt(Guid.ParseExact(Path.GetFileName(committed.InstallationDirectory), "N"));
        var partial = Guid.NewGuid();
        var promoted = Guid.NewGuid();
        LeaveReceipt(partial);
        LeaveReceipt(promoted);
        string[] incomplete = [$".staging-{partial:N}", promoted.ToString("N")];
        foreach (string name in incomplete)
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, name)).FullName, "content"), name);
        var foreign = Directory.CreateDirectory(Path.Combine(root, $".staging-{Guid.NewGuid():N}"));
        using (var active = new AdapterPublication(root))
        {
            string staging = Directory.CreateDirectory(Path.Combine(root, $".staging-{active.Begin():N}")).FullName;
            Assert.AreEqual(1, await catalog.RecoverInstallationCleanupAsync(root, cancellationToken: token));
            Assert.IsTrue(Directory.Exists(staging));
        }
        Assert.AreEqual(0, await catalog.RecoverInstallationCleanupAsync(root, cancellationToken: token));
        Assert.IsTrue(Directory.Exists(committed.InstallationDirectory));
        Assert.IsTrue(Directory.Exists(foreign.FullName));
        foreach (string name in incomplete)
        {
            Assert.IsFalse(Directory.Exists(Path.Combine(root, name)));
            Assert.AreEqual(name, File.ReadAllText(Path.Combine(root, ".interrupted-" + name, "content")));
        }
        Assert.AreEqual(committed.InstallId, (await catalog.ReadAdapterTopologyAsync(token)).Installations.Single().InstallId);
    }

    private static async Task VerifyScopedPublisherLifecycleAsync(string root, string path, PackageFileManifest inventory, RSA publisher)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "scope-sync"), Path.Combine(root, "scope-data"));
        string destination = Path.Combine(root, "scope-installed");
        const string runtime = "win-x64";
        string pem = publisher.ExportSubjectPublicKeyInfoPem();
        string pin = Convert.ToHexString(SHA256.HashData(publisher.ExportSubjectPublicKeyInfo()));
        AdapterPackageReview reviewed;
        await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, token))
        {
            await Assert.ThrowsExactlyAsync<CryptographicException>(() => catalog.ReviewAdapterAsync(path, runtime, null, token));
            reviewed = await catalog.ReviewAdapterAsync(path, runtime, pem, token);
            Assert.IsFalse(reviewed.Official);
            Assert.IsFalse(reviewed.Trusted);
            Assert.AreEqual(pin, reviewed.Identity.KeySha256);
            Assert.ThrowsExactly<InvalidDataException>(() => AdapterPublisherTrust.ValidateScope(
                reviewed.Identity with { AdapterId = "com.mirrorpulse.adapter.local" }));
            Assert.ThrowsExactly<InvalidDataException>(() => AdapterPublisherTrust.ValidateScope(
                reviewed.Identity with { Signer = "MirrorPulse Team" }));
            Assert.IsEmpty(catalog.ListAdapterPublishers());
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.TrustAdapterPublisherAsync(
                path, runtime, pem, reviewed, new string('0', 64), token));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.TrustAdapterPublisherAsync(
                path, runtime, pem, reviewed with { PackageSha256 = new string('F', 64) }, pin, token));
            Assert.IsEmpty(catalog.ListAdapterPublishers());
            await catalog.TrustAdapterPublisherAsync(path, runtime, pem, reviewed, pin, token);
            Assert.IsTrue((await catalog.ReviewAdapterAsync(path, runtime, null, token)).Trusted);
            Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync(token)).Installations);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(
                path, path + ".signature.json", destination, runtime, (Guid?)null, null, token, new string('F', 64)));
            Assert.IsFalse(Directory.Exists(destination));
            foreach (string fault in new[] { "missing", "duplicate", "traversal", "damaged" })
            {
                string candidate = Path.Combine(root, fault + ".mpadapter");
                File.Copy(path, candidate);
                using (var archive = ZipFile.Open(candidate, ZipArchiveMode.Update))
                {
                    var entry = archive.GetEntry("worker/win-x64/Example.Worker.exe")!;
                    if (fault == "missing") entry.Delete();
                    else if (fault == "duplicate") archive.CreateEntry(entry.FullName);
                    else if (fault == "traversal") archive.CreateEntry("../outside");
                    else
                    {
                        using var content = entry.Open();
                        int first = content.ReadByte();
                        content.Position = 0;
                        content.WriteByte((byte)(first ^ 1));
                    }
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(
                    candidate, candidate + ".signature.json", destination, runtime, token));
                Assert.IsFalse(Directory.Exists(destination));
                Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync(token)).Installations);
            }
            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => catalog.InstallSignedAdapterAsync(
                    path, path + ".signature.json", destination, runtime, null, cancellation.Cancel, cancellation.Token,
                    reviewed.PackageSha256));
                Assert.IsTrue(cancellation.IsCancellationRequested);
                Assert.IsEmpty(Directory.EnumerateFileSystemEntries(destination));
                Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync(token)).Installations);
            }
            var installed = await catalog.InstallSignedAdapterAsync(path, path + ".signature.json", destination,
                runtime, (Guid?)null, null, token, reviewed.PackageSha256);
            Assert.AreEqual(pin, installed.PublisherKeySha256);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.InstallSignedAdapterAsync(
                path, path + ".signature.json", destination, runtime, token));
            Assert.HasCount(1, Directory.GetDirectories(destination));
        }

        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths, token);
        Assert.AreEqual(reviewed.Identity, reopened.ListAdapterPublishers().Single());
        var retained = (await reopened.ReadAdapterTopologyAsync(token)).Installations.Single();
        Assert.AreEqual(pin, retained.PublisherKeySha256);
        Assert.IsTrue(reopened.PublisherTrust.WhileTrusted(retained, () => true));
        await VerifyInterruptedPublicationAsync(reopened, destination, retained, token);
        string id = retained.AdapterId.Value;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => reopened.RevokeAdapterPublisherAsync(id, new string('A', 64), token));
        using var replacement = RSA.Create(2048);
        Assert.AreEqual(reviewed.Identity.Signer, retained.PublisherSigner);
        var policyFile = Path.Combine(paths.DataRootPath, "state", "adapter-publishers.json");
        var original = await File.ReadAllTextAsync(policyFile, token);
        var altered = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        var grant = altered["Grants"]![0]!;
        grant["PublicKey"] = replacement.ExportSubjectPublicKeyInfoPem();
        await File.WriteAllTextAsync(policyFile, altered.ToJsonString(), token);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.PublisherTrust.WhileTrusted(retained, () => true));
        grant["PublicKey"] = pem;
        grant["Identity"]!["Signer"] = "Other signer";
        await File.WriteAllTextAsync(policyFile, altered.ToJsonString(), token);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.PublisherTrust.WhileTrusted(retained, () => true));
        await File.WriteAllTextAsync(policyFile, original, token);
        Assert.ThrowsExactly<InvalidDataException>(() => new AdapterPublisherTrust(paths.DataRootPath, "other").List());
        var replacementIdentity = reviewed.Identity with { KeySha256 = AdapterPublisherTrust.Fingerprint(replacement) };
        string rotated = Path.Combine(root, "rotated.mpadapter");
        File.Copy(path, rotated);
        using (var zip = ZipFile.Open(rotated, ZipArchiveMode.Update))
        {
            zip.GetEntry(SignedProcessAdapterInstaller.EmbeddedSignaturePath)!.Delete();
            await using var envelope = zip.CreateEntry(SignedProcessAdapterInstaller.EmbeddedSignaturePath).Open();
            await JsonSerializer.SerializeAsync(envelope, new
            {
                algorithm = RsaPackageSignatureVerifier.Algorithm,
                signer = replacementIdentity.Signer,
                signature = Convert.ToBase64String(replacement.SignData(PackageManifestHasher.Canonicalize(inventory),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
                files = inventory.Files.Select(file => new { path = file.Path, length = file.Length, sha256 = file.Sha256.ToString() }),
            }, cancellationToken: token);
        }
        string nextPem = replacement.ExportSubjectPublicKeyInfoPem();
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => reopened.ReviewAdapterAsync(rotated, runtime, null, token));
        var next = await reopened.ReviewAdapterAsync(rotated, runtime, nextPem, token);
        Assert.AreEqual(pin, next.PreviousKeySha256);
        Assert.IsFalse(next.Trusted);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => reopened.TrustAdapterPublisherAsync(
            rotated, runtime, nextPem, next with { PreviousKeySha256 = null }, next.Identity.KeySha256, token));
        await reopened.TrustAdapterPublisherAsync(rotated, runtime, nextPem, next, next.Identity.KeySha256, token);
        Assert.IsTrue((await reopened.ReviewAdapterAsync(rotated, runtime, null, token)).Trusted);
        var staleOffer = new MirrorPulseProductCatalog.AdapterUpdateBinding(InstanceId.New(), retained.InstallId,
            new(id, next.Version), AdapterInstallSource.LocalFile, rotated, pin);
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => reopened.InstallSignedAdapterUpdateAsync(
            rotated, destination, runtime, staleOffer, token));
        Assert.AreEqual(retained.InstallId, (await reopened.ReadAdapterTopologyAsync(token)).Installations.Single().InstallId);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.PublisherTrust.WhileTrusted(retained, () => true));
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => reopened.ReviewAdapterAsync(path, runtime, null, token));
        await reopened.RevokeAdapterPublisherAsync(id, replacementIdentity.KeySha256, token);
        Assert.IsEmpty(reopened.ListAdapterPublishers());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.PublisherTrust.WhileTrusted(retained, () => true));
        var launch = new WorkerLaunchRequest(InstanceId.New(), WorkerSessionId.New(),
            Path.Combine(retained.InstallationDirectory, retained.Manifest.Entrypoints[runtime]), retained.InstallationDirectory);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => WorkerProcessLauncher.StartInstalledAdapterAsync(
            retained, launch, reopened.PublisherTrust, token));
        Assert.IsTrue(Directory.Exists(retained.InstallationDirectory));
    }
}
