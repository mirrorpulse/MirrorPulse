using System.IO.Compression;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DiagnosticPackageExporterTests
{
    private static readonly string[] ExpectedEntries = ["diagnostics.jsonl", "logs/mirrorpulse.log"];

    [TestMethod]
    public async Task CancellationAtPublicationRemovesStagedArchiveAndPreservesExistingFile()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var stop = new CancellationTokenSource();
            string output = Path.Combine(directory.FullName, "snapshot.zip");
            await File.WriteAllTextAsync(output, "existing");
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                DiagnosticPackageExporter.ExportAsync(output, [], [], (stage, token) =>
                {
                    Assert.IsTrue(File.Exists(stage));
                    stop.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }, stop.Token));
            Assert.AreEqual("existing", await File.ReadAllTextAsync(output));
            Assert.HasCount(1, directory.GetFiles());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [TestMethod]
    public async Task ExporterCreatesLocalZipWithRedactedDiagnosticProperties()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mirrorpulse-diagnostics-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var log = Path.Combine(root, "mirrorpulse.log");
            await File.WriteAllTextAsync(log,
                "{\"message\":\"normal\",\"access_token\":\"private-value\"}\n" +
                "raw private-value line");
            var eventData = new DiagnosticEvent(
                Guid.NewGuid(),
                "host",
                new Diagnostic("sync.failed", "Sync failed", DiagnosticSeverity.Error),
                DateTimeOffset.UtcNow,
                properties: new Dictionary<string, string> { ["access_token"] = "private-value" });
            var output = await DiagnosticPackageExporter.ExportAsync(Path.Combine(root, "diagnostics.zip"), [eventData], [log]);

            using var archive = ZipFile.OpenRead(output);
            CollectionAssert.AreEquivalent(ExpectedEntries, archive.Entries.Select(entry => entry.FullName).ToArray());
            var diagnostics = await new StreamReader(archive.GetEntry("diagnostics.jsonl")!.Open()).ReadToEndAsync();
            StringAssert.Contains(diagnostics, LogFieldPolicy.RedactedValue);
            Assert.IsFalse(diagnostics.Contains("private-value", StringComparison.Ordinal));
            var logContent = await new StreamReader(archive.GetEntry("logs/mirrorpulse.log")!.Open())
                .ReadToEndAsync();
            StringAssert.Contains(logContent, LogFieldPolicy.RedactedValue);
            Assert.IsFalse(logContent.Contains("private-value", StringComparison.Ordinal));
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
