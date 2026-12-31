using System.Text.Json;
using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class MirrorPulseCliApplicationTests
{
    [TestMethod]
    public async Task DesktopUpdateStatusIsLocalAndLocalizedWithStableJson()
    {
        using var json = new StringWriter();
        Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(
            ["--json=2", "--no-start", "update", "status"], json, isPlatformSupported: () => true));
        using var document = JsonDocument.Parse(json.ToString());
        var data = document.RootElement.GetProperty("data");
        Assert.AreEqual("https://github.com/mirrorpulse/MirrorPulse/releases", data.GetProperty("source").GetString());
        Assert.AreEqual(MirrorPulseCliApplication.ProductVersion, data.GetProperty("installed").GetString());
        var key = data.GetProperty("automatic").GetBoolean() ? "Release.Enabled" : "Release.Manual";
        foreach (var locale in ProductText.Languages)
        {
            using var output = new StringWriter();
            Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(
                ["--language", locale.Value, "update", "status"], output, isPlatformSupported: () => true));
            Assert.AreEqual(ProductText.Select(locale.Value, []).Get(key), output.ToString().Trim());
        }
    }

    [TestMethod]
    public async Task HumanHostErrorsUseOnlyClientResourcesInEveryLanguage()
    {
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            foreach (string code in new[] { MirrorPulseControlErrorCodes.FrameTooLarge,
                MirrorPulseControlErrorCodes.DeploymentResumeBlocked,
                MirrorPulseControlErrorCodes.DeploymentRemovalBlocked, MirrorPulseControlErrorCodes.RootLabelPendingRemoteBatch,
                MirrorPulseControlErrorCodes.OperationNotFound, "mp.catalog.CatalogUnavailable", "mp.configuration.readFailed" })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                var failure = new ControlError(code, "untrusted diagnostic", Core.Contracts.ErrorCategory.Storage);
                int result = await MirrorPulseCliApplication.RunAsync(["--language", locale.Value, "status"],
                    output, error, new FakeHostOperations { Failure = failure }, () => true);
                Assert.AreEqual(code == MirrorPulseControlErrorCodes.RootLabelPendingRemoteBatch ? 11 : 9, result);
                Assert.AreEqual(string.Empty, output.ToString());
                Assert.AreEqual(ControlMessageText.Describe(code, text), error.ToString().Trim());
                Assert.AreNotEqual(text.Get("Error.General"), error.ToString().Trim());
            }
        }
    }

    [TestMethod]
    public void RestartDeadlineMustFitTheControlTimer()
    {
        foreach (string invalid in new[] { "0.00001", "1e100", "NaN", "4294968" })
            Assert.IsFalse(MirrorPulseCliCommandLine.Parse(["--timeout", invalid, "host", "restart"]).Succeeded);
        var parsed = MirrorPulseCliCommandLine.Parse(["--timeout", "90", "host", "restart"]);
        Assert.IsTrue(parsed.Succeeded);
        Assert.AreEqual(TimeSpan.FromSeconds(90), parsed.Options.Timeout);
        Assert.IsNull(MirrorPulseCliCommandLine.Parse(["host", "restart"]).Options.Timeout);
    }

    [TestMethod]
    public async Task VersionCommandPrintsVersionAndSucceeds()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--version"], output, error);

        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output.ToString(), "MirrorPulse mp ");
        Assert.AreEqual(string.Empty, error.ToString());
    }

    [TestMethod]
    public async Task HelpPrintsCommandTreeWithoutError()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await MirrorPulseCliApplication.RunAsync(["--help"], output, error);

        Assert.AreEqual(0, exitCode);
        foreach (string verb in new[] { "status", "start", "stop", "restart" })
            StringAssert.Contains(output.ToString(), "host " + verb);
        Assert.AreEqual(string.Empty, error.ToString());
    }

    [TestMethod]
    public async Task UnknownCommandUsesUsageExitCodeAndStderr()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await MirrorPulseCliApplication.RunAsync(["--language", "en-US", "unknown"], output, error);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(string.Empty, output.ToString());
        StringAssert.Contains(error.ToString(), "Unknown command");
    }

    [TestMethod]
    public async Task ExplicitLanguageChangesOnlyHumanOutput()
    {
        using var help = new StringWriter();
        using var errors = new StringWriter();
        Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(["--language", "fr-CA", "--help"], help, errors));
        StringAssert.Contains(help.ToString(), "Options globales");
        StringAssert.Contains(help.ToString(), "host stop");
        Assert.AreEqual(1, await MirrorPulseCliApplication.RunAsync(["--language", "ar-EG", "unknown"], TextWriter.Null, errors));
        StringAssert.Contains(errors.ToString(), "تحقق من الإعدادات");

        using var baseline = new StringWriter();
        using var selected = new StringWriter();
        Assert.AreEqual(1, await MirrorPulseCliApplication.RunAsync(["--json=2", "unknown"], TextWriter.Null, baseline));
        Assert.AreEqual(1, await MirrorPulseCliApplication.RunAsync(
            ["--language", "es-ES", "--json=2", "unknown"], TextWriter.Null, selected));
        Assert.AreEqual(baseline.ToString(), selected.ToString());
    }

    [TestMethod]
    public async Task RecognizedCommandDoesNotStartHostBeforeItsHandlerExists()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var operations = new FakeHostOperations();
        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["host", "status"], output, error, hostOperations: operations, isPlatformSupported: () => true);

        Assert.AreEqual(0, exitCode);
        Assert.AreEqual(0, operations.EnsureStartedCount);
        StringAssert.Contains(output.ToString(), "fake-host");
    }

    [TestMethod]
    public async Task JsonVersionUsesVersionedSchema()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--json", "--version"], output, error);

        Assert.AreEqual(0, exitCode);
        using JsonDocument document = JsonDocument.Parse(output.ToString());
        Assert.AreEqual("1", document.RootElement.GetProperty("schemaVersion").GetString());
        Assert.AreEqual("version", document.RootElement.GetProperty("kind").GetString());
        Assert.AreEqual(string.Empty, error.ToString());
    }

    [TestMethod]
    public async Task JsonErrorsStayOnStderr()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var operations = new FakeHostOperations();

        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--json", "status"], output, error, hostOperations: operations, isPlatformSupported: () => true);

        Assert.AreEqual(8, exitCode);
        Assert.AreEqual(string.Empty, output.ToString());
        using JsonDocument document = JsonDocument.Parse(error.ToString());
        Assert.AreEqual("error", document.RootElement.GetProperty("kind").GetString());
        Assert.AreEqual("mp.control.unsupported", document.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task CredentialValuesAreAcceptedWithoutAppearingInSafeText()
    {
        using var credentials = await MirrorPulseCliCredentialInput.ResolveAsync(
            ["--username", "alice", "--password", "secret-value", "--credential-ref", "ref-1"]);

        Assert.AreEqual("alice", credentials.Username);
        Assert.AreEqual("ref-1", credentials.CredentialReference);
        Assert.AreEqual("secret-value", credentials.Password!.Reveal());
        Assert.IsFalse(credentials.ToString().Contains("secret-value", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task StandardInputPasswordIsReadAsASeparateSource()
    {
        using var credentials = await MirrorPulseCliCredentialInput.ResolveAsync(
            ["--password-stdin"], new StringReader("stdin-secret\n"));

        Assert.AreEqual(MirrorPulseCliCredentialSource.StandardInput, credentials.PasswordSource);
        Assert.AreEqual("stdin-secret", credentials.Password!.Reveal());
    }

    [TestMethod]
    public async Task DuplicatePasswordSourcesAreRejectedWithoutEchoingValues()
    {
        var exception = await Assert.ThrowsExactlyAsync<MirrorPulseCliCredentialException>(
            () => MirrorPulseCliCredentialInput.ResolveAsync(
                ["--password", "secret-value", "--password-prompt"],
                hiddenPrompt: _ => Task.FromResult(new MirrorPulseCliSecret("prompt-value"))));

        StringAssert.Contains(exception.Message, "one password source");
        Assert.IsFalse(exception.Message.Contains("secret-value", StringComparison.Ordinal));
        Assert.IsFalse(exception.Message.Contains("prompt-value", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task OrdinaryCommandStartsHostUnlessNoStartIsSet()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var operations = new FakeHostOperations();

        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["status"], output, error, hostOperations: operations, isPlatformSupported: () => true);

        Assert.AreEqual(8, exitCode);
        Assert.AreEqual(1, operations.EnsureStartedCount);

        output.GetStringBuilder().Clear();
        error.GetStringBuilder().Clear();
        operations.EnsureStartedCount = 0;
        exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--no-start", "status"], output, error, hostOperations: operations, isPlatformSupported: () => true);

        Assert.AreEqual(8, exitCode);
        Assert.AreEqual(0, operations.EnsureStartedCount);
    }

    [TestMethod]
    [DataRow("status")]
    [DataRow("host start")]
    [DataRow("host backup")]
    [DataRow("--no-start status")]
    [DataRow("--developer-mode status")]
    public async Task UnsupportedPlatformRejectsBeforeAnyHostOperation(string command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var operations = new FakeHostOperations();
        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--json", .. command.Split(' ')], output, error, hostOperations: operations,
            isPlatformSupported: () => false);

        Assert.AreEqual(8, exitCode);
        Assert.AreEqual(string.Empty, output.ToString());
        Assert.AreEqual(0, operations.EnsureStartedCount);
        Assert.AreEqual(0, operations.HostCommandCount);
        using JsonDocument document = JsonDocument.Parse(error.ToString());
        Assert.AreEqual("mp.platform.unsupported", document.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    [DataRow("en-US", "requires")]
    [DataRow("ar-SA", "يتطلب")]
    [DataRow("zh-CN", "桌面版")]
    [DataRow("fr-FR", "nécessite")]
    [DataRow("es-ES", "requiere")]
    [DataRow("ru-RU", "настольная")]
    public async Task PlatformErrorPreservesRequirementsInEachLanguage(string language, string expected)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = await MirrorPulseCliApplication.RunAsync(
            ["--language", language, "status"], output, error, new FakeHostOperations(), () => false);
        Assert.AreEqual(8, exitCode);
        foreach (string part in new[] { expected, Core.ProductInfo.Name, "24H2", "26100", "ARM64", "x64" })
            StringAssert.Contains(error.ToString(), part);
    }

    [TestMethod]
    public async Task BuildMetadataRemainsReadableOnUnsupportedPlatforms()
    {
        foreach (string command in new[] { "--help", "--version", "help", "version" })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int result = await MirrorPulseCliApplication.RunAsync([command], output, error,
                isPlatformSupported: () => false);
            Assert.AreEqual(0, result);
            Assert.AreEqual(string.Empty, error.ToString());
            Assert.IsGreaterThan(0, output.ToString().Length);
        }
    }

    [TestMethod]
    [DataRow("status")]
    [DataRow("host start")]
    public async Task DeadlineIncludesStartupAndHostCommands(string path)
    {
        using var error = new StringWriter();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int result = await MirrorPulseCliApplication.RunAsync(
            ["--json", "--timeout", "0.1", .. path.Split(' ')], TextWriter.Null, error, new WaitingHost(),
            () => true, guard.Token);
        Assert.AreEqual(4, result);
        using var document = JsonDocument.Parse(error.ToString());
        Assert.AreEqual("mp.control.requestTimeout", document.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task HumanWaitFailuresPreserveBackgroundWorkWarningInEveryLanguage()
    {
        foreach (var language in ProductText.Languages)
        {
            var text = ProductText.Select(language.Value, []);
            foreach (bool cancel in new[] { true, false })
            {
                using var error = new StringWriter();
                int result = await MirrorPulseCliApplication.RunAsync(
                    ["--language", language.Value, "--timeout", "0.1", "status"], TextWriter.Null, error,
                    new WaitingHost(), () => true, new CancellationToken(cancel));
                Assert.AreEqual(cancel ? 10 : 4, result);
                Assert.AreEqual(text.Get(cancel ? "Error.Cancelled" : "Error.Timeout"), error.ToString().Trim());
            }
        }
    }

    [TestMethod]
    public async Task CallerCancellationStillWritesOneSafeError()
    {
        using var error = new StringWriter();
        int result = await MirrorPulseCliApplication.RunAsync(["--json", "status"], TextWriter.Null, error,
            new WaitingHost(), () => true, new CancellationToken(true));
        Assert.AreEqual(10, result);
        using var document = JsonDocument.Parse(error.ToString());
        Assert.AreEqual("mp.control.operationCancelled", document.RootElement.GetProperty("code").GetString());
    }

    [TestMethod]
    [DataRow("adapter review --package example.mpadapter --public-key publisher.pem")]
    [DataRow("adapter trust --package p --public-key key --fingerprint hash --adapter-id id --publisher name --signer signer --package-sha256 hash --confirm")]
    [DataRow("adapter trust --package p --public-key key --fingerprint hash --adapter-id id --publisher name --signer signer --package-sha256 hash --replace-key previous --confirm")]
    [DataRow("adapter publishers")]
    [DataRow("adapter revoke --adapter-id id --fingerprint key --confirm")]
    public void PublisherOperationsHaveExplicitCommandShapes(string command)
    {
        Assert.IsTrue(MirrorPulseCliCommandLine.Parse(command.Split(' ')).Succeeded);
    }

    [TestMethod]
    [DataRow("instance create --install-id item --name --disabled")]
    [DataRow("instance configure --instance-id item --name first --name second")]
    [DataRow("adapter install --operation-id wrong")]
    [DataRow("adapter install first --package second")]
    [DataRow("adapter trust --package example.mpadapter --public-key example.pem --confirm")]
    [DataRow("adapter trust --package p --public-key key --fingerprint hash --adapter-id id --publisher name --signer signer --package-sha256 hash")]
    [DataRow("adapter revoke --adapter-id id --fingerprint key")]
    [DataRow("adapter review --package file --confirm")]
    [DataRow("host stop extra")]
    [DataRow("sync refresh --force --force")]
    [DataRow("status --secret private-value")]
    [DataRow("config --locale")]
    [DataRow("namespace transfer list ROOT --invalid")]
    public async Task InvalidShapeIsRejectedBeforeHostStartup(string text)
    {
        var operations = new FakeHostOperations();
        using var error = new StringWriter();
        int exit = await MirrorPulseCliApplication.RunAsync(["--json", .. text.Split(' ')], TextWriter.Null,
            error, operations, () => true);
        Assert.AreEqual(2, exit);
        Assert.AreEqual(0, operations.EnsureStartedCount + operations.HostCommandCount);
        Assert.IsFalse(error.ToString().Contains("private-value", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("powershell")]
    [DataRow("bash")]
    public async Task CompletionCanBeGeneratedOfflineForEveryCommandGroup(string shell)
    {
        using var output = new StringWriter();
        int exit = await MirrorPulseCliApplication.RunAsync(["completion", shell], output, TextWriter.Null,
            isPlatformSupported: () => false);
        Assert.AreEqual(0, exit);
        StringAssert.Contains(output.ToString(), "'operation watch'");
        StringAssert.Contains(output.ToString(), "'namespace protection recover-root'");
        StringAssert.Contains(output.ToString(), "--cursor");
    }

    [TestMethod]
    public void TheAnchorIsAnExplicitEmptyRelativePath()
    {
        var parsed = MirrorPulseCliCommandLine.Parse(["namespace", "member", "inspect", "", "--directory"]);
        Assert.IsTrue(parsed.Succeeded);
        Assert.AreEqual(string.Empty, parsed.Command!.Arguments[0]);
        Assert.IsFalse(MirrorPulseCliCommandLine.Parse(["namespace", "member", "inspect", "--directory"]).Succeeded);
    }

    private sealed class WaitingHost : IMirrorPulseCliHostOperations
    {
        public Task EnsureStartedAsync(CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public async Task<int> RunHostCommandAsync(string action, bool json, TextWriter output,
            TextWriter errorWriter, CancellationToken cancellationToken)
        {
            await EnsureStartedAsync(cancellationToken);
            return 0;
        }
    }

    private sealed class FakeHostOperations : IMirrorPulseCliHostOperations
    {
        public ControlError? Failure { get; init; }
        public int EnsureStartedCount { get; set; }
        public int HostCommandCount { get; private set; }

        public Task EnsureStartedAsync(CancellationToken cancellationToken)
        {
            EnsureStartedCount++;
            if (Failure is not null) throw new MirrorPulseControlException(Failure);
            return Task.CompletedTask;
        }

        public async Task<int> RunHostCommandAsync(
            string action,
            bool json,
            TextWriter output,
            TextWriter errorWriter,
            CancellationToken cancellationToken)
        {
            HostCommandCount++;
            await output.WriteLineAsync("fake-host");
            return 0;
        }
    }
}
