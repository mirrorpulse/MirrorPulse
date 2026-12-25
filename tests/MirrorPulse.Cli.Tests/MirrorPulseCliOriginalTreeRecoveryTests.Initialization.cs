using System.Text.Json;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;

namespace MirrorPulse.Cli.Tests;

public sealed partial class MirrorPulseCliOriginalTreeRecoveryTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InitializationDiscoveryFindsRetryHandlesThroughTheHostWithABoundedCursor(bool afterCursor)
    {
        Guid cursor = Guid.NewGuid(), pending = Guid.NewGuid(), completed = Guid.NewGuid(), root = Guid.NewGuid(); int calls = 0;
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<NamespaceProtectionInitializationsArguments, IReadOnlyList<MirrorPulseControlNamespaceInitialization>>(
            MirrorPulseControlCommands.NamespaceProtectionInitializations, (arguments, _) =>
            {
                Assert.AreEqual(afterCursor ? cursor : (Guid?)null, arguments.AfterOperationId);
                Assert.AreEqual(256, arguments.Limit); calls++;
                return ValueTask.FromResult<IReadOnlyList<MirrorPulseControlNamespaceInitialization>>([
                    new(pending, "Pending", [root], null, DateTimeOffset.UnixEpoch, null),
                    new(completed, "Completed", [root], 4, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1))]);
            });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.AreEqual(0, await RunAsync(operations, "initializations", afterCursor ? ["--after", cursor.ToString("D")] : [], output, error));
            using var json = JsonDocument.Parse(output.ToString()); var data = json.RootElement.GetProperty("data");
            Assert.AreEqual(pending, data[0].GetProperty("operationId").GetGuid());
            Assert.AreEqual("Pending", data[0].GetProperty("phase").GetString());
            Assert.AreEqual(completed, data[1].GetProperty("operationId").GetGuid());
            Assert.AreEqual("Completed", data[1].GetProperty("phase").GetString());
            Assert.IsFalse(data[0].TryGetProperty("dacl", out _)); Assert.IsFalse(data[1].TryGetProperty("roleSid", out _));
            Assert.IsFalse(data[1].TryGetProperty("catalogFingerprint", out _)); Assert.IsFalse(data[1].TryGetProperty("treeReady", out _));
            foreach (string[] invalid in new string[][] { ["extra"], ["--after"], ["--after", "invalid"],
                ["--after", Guid.Empty.ToString("D")], ["--unexpected", cursor.ToString("D")], ["--after", cursor.ToString("D"), "extra"] })
                Assert.AreEqual(2, await RunAsync(operations, "initializations", invalid, TextWriter.Null, TextWriter.Null));
            Assert.AreEqual(1, calls);
        });
    }

    [TestMethod]
    [DataRow(false, "Completed")]
    [DataRow(true, "Completed")]
    [DataRow(false, "Pending")]
    [DataRow(true, "Pending")]
    public async Task InitializationUsesHostAdmissionAndPreservesAnExplicitOperationId(bool explicitId, string phase)
    {
        Guid operation = Guid.NewGuid(), root = Guid.NewGuid(); Guid? received = null; int calls = 0;
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<NamespaceProtectionInitializeArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitialize, (arguments, _) =>
            {
                Assert.AreNotEqual(Guid.Empty, arguments.OperationId); if (explicitId) Assert.AreEqual(operation, arguments.OperationId);
                received = arguments.OperationId; calls++;
                return ValueTask.FromResult(new MirrorPulseControlNamespaceInitialization(arguments.OperationId, phase, [root], phase == "Completed" ? 4 : null,
                    DateTimeOffset.UnixEpoch, phase == "Completed" ? DateTimeOffset.UnixEpoch.AddSeconds(1) : null,
                    phase == "Pending" ? "OriginalInventoryRecoveryRequired" : null));
            });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.AreEqual(phase == "Completed" ? 0 : MirrorPulseControlExitCodes.Pending,
                await RunAsync(operations, "initialize", explicitId ? ["--operation-id", operation.ToString("D")] : [], output, error));
            using var json = JsonDocument.Parse(output.ToString()); var data = json.RootElement.GetProperty("data");
            Assert.AreEqual(received, data.GetProperty("operationId").GetGuid());
            Assert.AreEqual(phase, data.GetProperty("phase").GetString());
            Assert.IsFalse(data.TryGetProperty("roleSid", out _)); Assert.IsFalse(data.TryGetProperty("catalogFingerprint", out _));
            Assert.IsFalse(data.TryGetProperty("treeReady", out _));
            foreach (string[] invalid in new string[][] { ["extra"], ["--operation-id"], ["--operation-id", "invalid"],
                ["--operation-id", Guid.Empty.ToString("D")], ["--unexpected", operation.ToString("D")] })
                Assert.AreEqual(2, await RunAsync(operations, "initialize", invalid, TextWriter.Null, TextWriter.Null));
            Assert.AreEqual(1, calls);
        });
    }

    [TestMethod]
    [DataRow("--json")]
    [DataRow("ar-SA")]
    [DataRow("en-US")]
    public async Task AFailedInitializationResponseStillReportsTheGeneratedRetryHandle(string mode)
    {
        Guid? received = null; var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<NamespaceProtectionInitializeArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitialize, (arguments, _) =>
            {
                received = arguments.OperationId;
                throw new IOException("Fixture initialization storage boundary.");
            });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            string[] options = mode == "--json" ? ["--json"] : ["--language", mode];
            Assert.AreNotEqual(0, await MirrorPulseCliApplication.RunAsync(
                ["--no-start", .. options, "namespace", "protection", "initialize"], output, error, operations, () => true));
            Guid retryId = received ?? throw new AssertFailedException("The Host did not receive an operation ID.");
            StringAssert.Contains(error.ToString(), retryId.ToString("D"));
            if (mode == "ar-SA")
                StringAssert.Contains(error.ToString(), $"\u2066{retryId:D}\u2069");
            Assert.AreEqual(string.Empty, output.ToString());
        });
    }

    [TestMethod]
    [DataRow("Pending", MirrorPulseControlExitCodes.Pending)]
    [DataRow("Completed", MirrorPulseControlExitCodes.Success)]
    public async Task InitializationStatusReportsRetainedAdmissionWithoutClaimingCurrentTreeReadiness(string phase, int expectedExit)
    {
        Guid operation = Guid.NewGuid(), root = Guid.NewGuid(); int calls = 0;
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<NamespaceProtectionInitializationStatusArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitializationStatus, (arguments, _) =>
            {
                Assert.AreEqual(operation, arguments.OperationId); calls++;
                return ValueTask.FromResult(new MirrorPulseControlNamespaceInitialization(operation, phase, [root], phase == "Completed" ? 4 : null,
                    DateTimeOffset.UnixEpoch, phase == "Completed" ? DateTimeOffset.UnixEpoch.AddSeconds(1) : null));
            });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.AreEqual(expectedExit, await RunAsync(operations, "initialization-status", [operation.ToString("D")], output, error));
            using var json = JsonDocument.Parse(output.ToString()); var data = json.RootElement.GetProperty("data");
            Assert.AreEqual(phase, data.GetProperty("phase").GetString()); Assert.AreEqual(root, data.GetProperty("rootIds")[0].GetGuid());
            Assert.IsFalse(data.TryGetProperty("remoteAccepted", out _)); Assert.IsFalse(data.TryGetProperty("roleSid", out _));
            foreach (string[] invalid in new string[][] { [], ["invalid"], [operation.ToString("D"), "extra"] })
                Assert.AreEqual(2, await RunAsync(operations, "initialization-status", invalid, TextWriter.Null, TextWriter.Null));
            Assert.AreEqual(1, calls);
        });
    }
}
