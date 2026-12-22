using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class MirrorPulseCliSignedConfigurationTests
{
    [TestMethod]
    public void MaintenanceSeparatesExplicitDisableFromUnhealthyDeployments()
    {
        var disabled = new MirrorPulseDeploymentRuntime(MirrorPulseDeploymentDesiredState.Disabled,
            Guid.NewGuid().ToString(), "1.0.0", null, MirrorPulseDeploymentEffectiveState.Stopped,
            null, null, null, null, MirrorPulseDeploymentStateReason.Disabled);
        Assert.IsFalse(AdapterDeploymentGroup.RequiresAttention(disabled, []));
        Assert.IsFalse(AdapterDeploymentGroup.RequiresAttention(null, null));
        Assert.IsTrue(AdapterDeploymentGroup.RequiresAttention(disabled,
            [new(MirrorPulse.Adapter.Sdk.AdapterHealthReason.ExpiredCredential)]));
        Assert.IsTrue(AdapterDeploymentGroup.RequiresAttention(disabled with
        {
            Reason = MirrorPulseDeploymentStateReason.ConfigurationRequired
        }, null));
        Assert.IsTrue(AdapterDeploymentGroup.RequiresAttention(disabled with
        {
            EffectiveState = MirrorPulseDeploymentEffectiveState.Quarantined
        }, []));
    }

    private sealed class BlockingInput : TextReader
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return ValueTask.FromResult(Release.Task.GetAwaiter().GetResult());
        }
    }

    [TestMethod]
    [DataRow("--password-stdin")]
    [DataRow("--password-prompt")]
    public async Task CancellingCredentialEntryStopsTheClientBeforeSubmission(string source)
    {
        using var input = new BlockingInput();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var error = new StringWriter();
        using var output = new StringWriter();
        async Task<MirrorPulseCliSecret> Prompt(CancellationToken token)
        {
            input.Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
        await using var operations = new MirrorPulseCliHostOperations(new(),
            new MirrorPulseControlClient(new() { PipeName = Guid.NewGuid().ToString("N") }), input: input, prompt: Prompt);
        try
        {
            var command = MirrorPulseCliApplication.RunAsync(["--no-start", "--json", "instance", "create",
                "--install-id", Guid.NewGuid().ToString("D"), "--name", "Sample", "--field", "password", source],
                output, error, operations, () => true, stop.Token);
            await input.Started.Task.WaitAsync(stop.Token);
            stop.Cancel();
            Assert.AreEqual(MirrorPulseControlExitCodes.Cancelled, await command.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.AreEqual(string.Empty, output.ToString());
            StringAssert.Contains(error.ToString(), MirrorPulseControlErrorCodes.OperationCancelled);
        }
        finally { input.Release.TrySetResult("discarded"); }
    }

    [TestMethod]
    public void PackageGroupsOrderSemanticVersionsAndIsolateMatchingDeployments()
    {
        static MirrorPulseControlInstallation Package(string id, string version) =>
            new(id, id + version, version, "publisher", "", "", "", null, true, default, "Installed", "1.0.0");
        static MirrorPulseControlInstance Deployment(string id, string name) =>
            new(id, id + "1.0.0", name, name, new Dictionary<string, string>(), [], "", "", true, "Enabled", null, default);
        var first = Deployment("z", "First");
        var second = Deployment("z", "Second") with
        {
            Deployment = new(MirrorPulseDeploymentDesiredState.Enabled, "z1.0.0", "1.0.0", null,
                MirrorPulseDeploymentEffectiveState.Quarantined, null, null, null, null, null)
        };
        var inventory = new MirrorPulseControlTopology([Package("a", "2.0.0"), Package("z", "1.0.0"), Package("z", "10.0.0")],
            [first, second], [new("z", second.InstanceId, "root", "key", "Work", "Work", false, "Active", default)], []);
        var groups = AdapterDeploymentGroup.Read(inventory, null, AdapterGroupSort.Version);
        Assert.AreEqual("10.0.0", groups[0].Versions[0].Version);
        Assert.HasCount(2, groups[0].Deployments);
        Assert.AreEqual("a", AdapterDeploymentGroup.Read(inventory, null, AdapterGroupSort.Name)[0].AdapterId);
        Assert.AreEqual("z", AdapterDeploymentGroup.Read(inventory, null, AdapterGroupSort.Maintenance)[0].AdapterId);
        Assert.AreEqual(second, AdapterDeploymentGroup.Read(inventory, "work", AdapterGroupSort.Name).Single().Deployments.Single());
        Assert.IsEmpty(AdapterDeploymentGroup.Read(inventory, "no-match", AdapterGroupSort.Name));
    }

    [TestMethod]
    [DataRow("--password")]
    [DataRow("--token")]
    [DataRow("--password-stdin")]
    [DataRow("--password-prompt")]
    [DataRow("--credential-ref")]
    public async Task CreateEditAndRotateUseTheSamePrivateInput(string source)
    {
        string instance = Guid.NewGuid().ToString("D");
        string install = Guid.NewGuid().ToString("D");
        string value = Guid.NewGuid().ToString("D");
        string[] args = source is "--password-stdin" or "--password-prompt" ? [source] : [source, value];
        var deployment = new MirrorPulseControlInstance("test", install, instance, "Sample",
            new Dictionary<string, string>(), [], "", "", true, "Enabled", null, default);
        var dispatcher = new MirrorPulseControlDispatcher();
        var captured = new List<(string? Secret, CredentialInputReference? Reference)>();
        dispatcher.Register<ControlEmptyArguments, MirrorPulseControlTopology>(MirrorPulseControlCommands.AdapterList,
            (_, _) => ValueTask.FromResult(new MirrorPulseControlTopology([], [deployment], [], [])));
        dispatcher.Register<InstanceCreateArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceCreate,
            (request, _) =>
            {
                captured.Add((request.SecretFields?.GetValueOrDefault("password"), request.InputReference));
                return ValueTask.FromResult(new MirrorPulseAppStatusResponse(0, 0, [], []));
            });
        dispatcher.Register<InstanceConfigureArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceConfigure,
            (request, _) =>
            {
                captured.Add((request.SecretFields?.GetValueOrDefault("password"), request.InputReference));
                return ValueTask.FromResult(new MirrorPulseAppStatusResponse(0, 0, [], []));
            });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string pipe = "MirrorPulse-form-" + Guid.NewGuid().ToString("N");
        Task serving = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe).ServeAsync(stop.Token);
        try
        {
            using var input = new StringReader(string.Concat(Enumerable.Repeat(value + "\n", 3)));
            var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
            await using var operations = new MirrorPulseCliHostOperations(new(), client, input: input,
                prompt: _ => Task.FromResult(new MirrorPulseCliSecret(value)));
            string[][] paths =
            [
                ["instance", "create", "--install-id", install, "--name", "Sample"],
                ["instance", "configure", "--instance-id", instance, "--name", "Sample"],
                ["credential", "set", "--instance-id", instance]
            ];
            foreach (var path in paths)
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                int exit = await MirrorPulseCliApplication.RunAsync(
                    ["--no-start", "--json", .. path, "--field", "password", .. args], output, error,
                    operations, () => true, stop.Token);
                Assert.AreEqual(0, exit);
                Assert.IsFalse(output.ToString().Contains(value, StringComparison.Ordinal));
                Assert.AreEqual(string.Empty, error.ToString());
            }
            Assert.HasCount(3, captured);
            foreach (var entry in captured)
            {
                if (source == "--credential-ref")
                {
                    Assert.IsNull(entry.Secret);
                    Assert.AreEqual(new CredentialInputReference(Guid.Parse(value), "password"), entry.Reference);
                }
                else
                {
                    Assert.IsTrue(entry.Secret == value);
                    Assert.IsNull(entry.Reference);
                }
            }
        }
        finally { stop.Cancel(); await serving; }
    }

    [TestMethod]
    public async Task RetryTargetsOnlyTheRequestedDeployment()
    {
        string id = Guid.NewGuid().ToString("D");
        string pipe = "MirrorPulse-cli-retry-" + Guid.NewGuid().ToString("N");
        var dispatcher = new MirrorPulseControlDispatcher();
        int attempts = 0;
        dispatcher.Register<InstanceIdArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRetry, (request, _) =>
        {
            Assert.AreEqual(id, request.InstanceId);
            Interlocked.Increment(ref attempts);
            return ValueTask.FromResult(new MirrorPulseAppStatusResponse(0, 0, [], []));
        });
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(["--no-start", "instance", "retry",
                "--instance-id", id], output, error, hostOperations: operations, isPlatformSupported: () => true));
            StringAssert.Contains(output.ToString(), id);
            Assert.AreEqual(1, Volatile.Read(ref attempts));
        }
        finally
        {
            await shutdown.CancelAsync();
            await serving;
        }
    }

    [TestMethod]
    public async Task CheckingAndInstallingAnUpdateAreSeparateControlCommands()
    {
        Guid offerId = Guid.NewGuid();
        string instanceId = Guid.NewGuid().ToString("D");
        string pipe = "MirrorPulse-cli-update-" + Guid.NewGuid().ToString("N");
        int installs = 0;
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<InstanceIdArguments, AdapterUpdateCheck>(MirrorPulseControlCommands.InstanceCheckUpdate, (request, _) =>
        {
            Assert.AreEqual(instanceId, request.InstanceId);
            return ValueTask.FromResult(new AdapterUpdateCheck(AdapterUpdateAvailability.Available, "1.0.0", "1.1.0", offerId,
                "https://example.test/adapter.mpadapter"));
        });
        dispatcher.Register<InstanceInstallUpdateArguments, AdapterUpdateInstallation>(MirrorPulseControlCommands.InstanceInstallUpdate,
            (request, _) =>
            {
                Assert.AreEqual(offerId, request.OfferId);
                Interlocked.Increment(ref installs);
                return ValueTask.FromResult(new AdapterUpdateInstallation(Guid.NewGuid().ToString("D"), "1.1.0"));
            });
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(["--no-start", "--json", "instance", "check-update",
                "--instance-id", instanceId], output, error, hostOperations: operations, isPlatformSupported: () => true));
            StringAssert.Contains(output.ToString(), offerId.ToString("D"));
            Assert.AreEqual(0, Volatile.Read(ref installs));
            Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(["--no-start", "--language", "en-US", "instance", "install-update", offerId.ToString("D")],
                output, error, hostOperations: operations, isPlatformSupported: () => true));
            StringAssert.Contains(output.ToString(), "Version 1.1.0 is installed.");
            Assert.AreEqual(1, Volatile.Read(ref installs));
            Assert.AreEqual(string.Empty, error.ToString());
        }
        finally
        {
            await shutdown.CancelAsync();
            await serving;
        }
    }

    [TestMethod]
    public async Task AuthorizationCommandsUseTheSharedChannelAndPassOnlyReceiptIdsToSave()
    {
        Guid authorizationId = Guid.NewGuid();
        string installId = Guid.NewGuid().ToString("D");
        string deploymentId = Guid.NewGuid().ToString("D");
        string pipe = "MirrorPulse-cli-authorization-" + Guid.NewGuid().ToString("N");
        var dispatcher = new MirrorPulseControlDispatcher();
        var pending = new AdapterAuthorizationStatus(authorizationId, deploymentId, "sign-in",
            DateTimeOffset.UtcNow.AddMinutes(5), AdapterAuthorizationPhase.Pending, new Uri("https://example.test/authorize"));
        dispatcher.Register<InstanceAuthorizationStartArguments, AdapterAuthorizationStatus>(MirrorPulseControlCommands.InstanceAuthorizationStart,
            (request, _) =>
            {
                Assert.AreEqual(expected: installId, actual: request.InstallId);
                Assert.AreEqual("sign-in", request.CallbackId);
                Assert.AreEqual("https://example.test/", request.Configuration["source"]);
                return ValueTask.FromResult(pending);
            });
        dispatcher.Register<InstanceAuthorizationArguments, AdapterAuthorizationStatus>(MirrorPulseControlCommands.InstanceAuthorizationPoll,
            (request, _) =>
            {
                Assert.AreEqual(expected: authorizationId, actual: request.AuthorizationId);
                return ValueTask.FromResult(pending with { Phase = AdapterAuthorizationPhase.ReadyToSave, InteractionUri = null });
            });
        dispatcher.Register<InstanceAuthorizationArguments, AdapterAuthorizationStatus>(MirrorPulseControlCommands.InstanceAuthorizationCancel,
            (request, _) =>
            {
                Assert.AreEqual(expected: authorizationId, actual: request.AuthorizationId);
                return ValueTask.FromResult(pending with { Phase = AdapterAuthorizationPhase.Cancelled, InteractionUri = null });
            });
        dispatcher.Register<InstanceCreateArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceCreate,
            (request, _) =>
            {
                Assert.AreEqual(expected: authorizationId, actual: request.AuthorizationIds!.Single());
                Assert.IsNull(request.SecretFields);
                return ValueTask.FromResult(new MirrorPulseAppStatusResponse(0, 0, [], [], CreatedInstanceId: deploymentId));
            });
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            await RunAsync(11, "https://example.test/authorize", "auth-start", "--install-id", installId, "--callback", "sign-in",
                "--config", "source=https://example.test/");
            await RunAsync(0, "Authorization is ready. Save to apply it.", "auth-poll", authorizationId.ToString("D"));
            await RunAsync(0, deploymentId, "create", "--install-id", installId, "--name", "Source",
                "--authorization", authorizationId.ToString("D"));
            await RunAsync(MirrorPulseControlExitCodes.Cancelled, "Authorization cancelled.", "auth-cancel", authorizationId.ToString("D"));
        }
        finally
        {
            await shutdown.CancelAsync();
            await serving;
        }

        async Task RunAsync(int expectedExit, string expectedText, params string[] arguments)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await MirrorPulseCliApplication.RunAsync(["--no-start", "--language", "en-US", "instance", .. arguments], output,
                error, hostOperations: operations, isPlatformSupported: () => true);
            Assert.AreEqual(expectedExit, exit);
            StringAssert.Contains(output.ToString(), expectedText);
            Assert.AreEqual(string.Empty, error.ToString());
        }
    }

    [TestMethod]
    public async Task SendsNamedPasswordChangesAndRevisionThroughTheSharedControlChannel()
    {
        Guid expectedRevision = Guid.NewGuid();
        string instanceId = Guid.NewGuid().ToString("D");
        string pipe = "MirrorPulse-signed-configuration-" + Guid.NewGuid().ToString("N");
        var dispatcher = new MirrorPulseControlDispatcher();
        int saves = 0;
        dispatcher.Register<InstanceConfigureArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceConfigure,
            (request, _) =>
            {
                saves++;
                Guid? actualRevision = request.ExpectedConfigurationRevision;
                Assert.AreEqual<Guid?>(expectedRevision, actualRevision);
                Assert.AreEqual(expected: instanceId, actual: request.InstanceId);
                Assert.AreEqual("one,two", request.Configuration["folders"]);
                Assert.AreEqual("fixture=password", request.SecretFields!["password"]);
                Assert.IsNull(request.SecretFields["pin"]);
                Assert.IsFalse(request.Configuration.ContainsKey("password"));
                return ValueTask.FromResult<MirrorPulseAppStatusResponse>(new(0, 0, [], []));
            });

        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            string[] command = ["--no-start", "--json", "instance", "configure", "--instance-id", instanceId,
                "--name", "Documents", "--revision", expectedRevision.ToString("D"), "--config", "folders=one,two",
                "--secret-field", "password=fixture=password"];
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await MirrorPulseCliApplication.RunAsync([.. command, "--clear-secret-field", "pin"],
                output, error, hostOperations: operations, isPlatformSupported: () => true);
            Assert.AreEqual(0, exit);
            Assert.IsFalse(output.ToString().Contains("fixture=password", StringComparison.Ordinal));
            Assert.AreEqual(string.Empty, error.ToString());

            exit = await MirrorPulseCliApplication.RunAsync([.. command, "--clear-secret-field", "password"],
                output, error, hostOperations: operations, isPlatformSupported: () => true);
            Assert.AreEqual(2, exit);
            Assert.IsFalse(error.ToString().Contains("fixture=password", StringComparison.Ordinal));
            Assert.AreEqual(1, saves);
        }
        finally
        {
            await shutdown.CancelAsync();
            await serving;
        }
    }
}
