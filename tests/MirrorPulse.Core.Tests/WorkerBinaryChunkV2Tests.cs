using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Transport;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class WorkerBinaryChunkV2Tests
{
    private static readonly string[] Capabilities = ["root-addresses", "stable-operations", "conditional-targets", "bounded-streams", "cancel-ack"];
    [TestMethod]
    [DataRow("committed", true, true)]
    [DataRow("committed", false, true)]
    [DataRow("canceled", true, false)]
    [DataRow("canceled", false, false)]
    [DataRow("canceled", true, true)]
    [DataRow("canceled", false, true)]
    [DataRow("unknown", true, true)]
    [DataRow("unknown", false, true)]
    public async Task UploadCancellationPreservesTheCommittedRevisionAndDrainsBothReplies(string outcome, bool ackFirst, bool sendFinal)
    {
        bool committed = outcome == "committed";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string pipeName = "mp-v2-negative-" + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connection = server.WaitForConnectionAsync(timeout.Token);
        await using var worker = await AdapterNamedPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), timeout.Token);
        await connection;
        InstanceId instance = InstanceId.New();
        WorkerSessionId session = WorkerSessionId.New();
        RootRegistration root = new(AdapterId.Parse("example.fixture"), instance, RootId.New(), "left", "Left", "Left", false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        var protocol = AdapterWorkerProtocolSession.Negotiate(JsonSerializer.SerializeToElement(new { supportedVersions = new { minimum = 2, maximum = 2 }, capabilities = Capabilities }), [root], new(1, 2));
        var host = new AdapterWorkerReadRangeClient(server, instance, session, protocol);
        var uploads = new AdapterWorkerUploadClient(host, instance, session);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var source = new MemoryStream([42]);
        Guid operationId = Guid.NewGuid();
        var pending = uploads.UploadAsync(new(instance, "file", "old", source, 1, operationId, RootKey: "left"), stop.Token).AsTask();
        var original = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        Guid streamId = original.Payload.GetProperty("streamId").GetGuid();
        if (sendFinal)
        {
            await uploads.HandleResponseAsync(new(2, "UploadReady", original.RequestId, instance, session, true,
                JsonSerializer.SerializeToElement(new { rootKey = "left", operationId, streamId })));
            var chunk = WorkerBinaryChunkV2Codec.Decode(await worker.ReadFrameAsync(timeout.Token));
            Assert.AreEqual(original.RequestId, chunk.RequestId);
        }
        stop.Cancel();
        var cancel = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        Assert.AreEqual("Cancel", cancel.MessageType);
        Assert.AreEqual(original.RequestId, cancel.Payload.GetProperty("targetRequestId").GetGuid());
        Assert.AreEqual(operationId, cancel.Payload.GetProperty("operationId").GetGuid());
        Assert.AreEqual("left", cancel.Payload.GetProperty("rootKey").GetString());
        var ack = new ControlFrameEnvelope(2, "CancelAck", cancel.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "left", targetRequestId = original.RequestId, status = outcome == "canceled" ? "canceled" : "alreadyCompleted" }));
        var final = new ControlFrameEnvelope(2, committed ? "UploadComplete" : "OperationError", original.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "left", operationId, revision = "new", code = outcome == "unknown" ? "MutationOutcomeAmbiguous" : "Canceled" }));
        await uploads.HandleResponseAsync(ackFirst ? ack : final);
        Assert.IsFalse(pending.IsCompleted);
        await uploads.HandleResponseAsync(ackFirst ? final : ack);
        if (committed) Assert.AreEqual("new", await pending);
        else if (outcome == "unknown") await Assert.ThrowsExactlyAsync<MirrorPulse.Core.Sync.MirrorPulseMutationAmbiguousException>(() => pending);
        else await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.IsFalse(uploads.CanHandle(ack));
        Assert.IsFalse(uploads.CanHandle(final));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancelDirectoryScanDrainsTheExactTargetAndAcknowledgementBeforeReuse(bool ackFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string pipeName = "mp-v2-negative-" + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connection = server.WaitForConnectionAsync(timeout.Token);
        await using var worker = await AdapterNamedPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), timeout.Token);
        await connection;
        InstanceId instance = InstanceId.New();
        WorkerSessionId session = WorkerSessionId.New();
        RootRegistration root = new(AdapterId.Parse("example.fixture"), instance, RootId.New(), "left", "Left", "Left", false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        var protocol = AdapterWorkerProtocolSession.Negotiate(JsonSerializer.SerializeToElement(new { supportedVersions = new { minimum = 2, maximum = 2 }, capabilities = Capabilities }), [root], new(1, 2));
        var host = new AdapterWorkerReadRangeClient(server, instance, session, protocol);
        var pages = new AdapterWorkerDirectoryPageClient(host, instance, session);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var pending = pages.ReadDirectoryPageAsync(new(instance, "", default, 32, "left"), stop.Token).AsTask();
        var original = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        stop.Cancel();
        var cancel = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        Assert.AreEqual("Cancel", cancel.MessageType);
        Assert.AreEqual(original.RequestId, cancel.Payload.GetProperty("targetRequestId").GetGuid());
        Assert.AreEqual("left", cancel.Payload.GetProperty("rootKey").GetString());
        var ack = new ControlFrameEnvelope(2, "CancelAck", cancel.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "left", targetRequestId = original.RequestId, status = "alreadyCompleted" }));
        ControlFrameEnvelope Page(Guid id) => new(2, "DirectoryPage", id, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "left", isComplete = true, entries = Array.Empty<object>() }));
        var page = Page(original.RequestId);
        Assert.IsTrue(pages.CanHandle(ack));
        await pages.HandleResponseAsync(ackFirst ? ack : page);
        Assert.IsFalse(pending.IsCompleted);
        await pages.HandleResponseAsync(ackFirst ? page : ack);
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        var next = pages.ReadDirectoryPageAsync(new(instance, "", default, 32, "left"), timeout.Token).AsTask();
        var second = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        Assert.IsFalse(pages.CanHandle(ack));
        await pages.HandleResponseAsync(Page(second.RequestId));
        Assert.IsTrue((await next).IsComplete);
    }

    [TestMethod]
    public void WrongRootResponseAndCorruptOrLegacyBinaryAreRejected()
    {
        InstanceId instance = InstanceId.New();
        WorkerSessionId session = WorkerSessionId.New();
        RootRegistration root = new(AdapterId.Parse("example.fixture"), instance, RootId.New(), "left", "Left", "Left", false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        JsonElement offer = JsonSerializer.SerializeToElement(new { supportedVersions = new { minimum = 2, maximum = 2 }, capabilities = Capabilities });
        AdapterWorkerProtocolSession protocol = AdapterWorkerProtocolSession.Negotiate(offer, [root], new(1, 2));
        var response = new ControlFrameEnvelope(2, "StatResult", Guid.NewGuid(), instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "right", revision = "revision" }));
        Assert.ThrowsExactly<InvalidDataException>(() => protocol.ValidateResponse(response, "left"));
        byte[] data = [1, 2, 3];
        var chunk = new BinaryChunkFrame(Guid.NewGuid(), instance, session, Guid.NewGuid(), 0, data, true,
            new(Convert.ToHexString(SHA256.HashData(data))))
        { RootKey = "left" };
        byte[] bytes = WorkerBinaryChunkV2Codec.Encode(chunk);
        Assert.AreEqual("left", WorkerBinaryChunkV2Codec.Decode(bytes).RootKey);
        bytes[^1] ^= 1;
        Assert.ThrowsExactly<InvalidDataException>(() => WorkerBinaryChunkV2Codec.Decode(bytes));
        Assert.ThrowsExactly<InvalidDataException>(() => WorkerBinaryChunkV2Codec.Decode(BinaryChunkCodec.Encode(chunk)));
    }

    [TestMethod]
    public async Task WrongRootBinaryFailsAnActualPendingPipeRead()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string pipeName = "mp-v2-negative-" + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connection = server.WaitForConnectionAsync(timeout.Token);
        await using var worker = await AdapterNamedPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(10), timeout.Token);
        await connection;
        InstanceId instance = InstanceId.New();
        WorkerSessionId session = WorkerSessionId.New();
        RootRegistration root = new(AdapterId.Parse("example.fixture"), instance, RootId.New(), "left", "Left", "Left", false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        var protocol = AdapterWorkerProtocolSession.Negotiate(JsonSerializer.SerializeToElement(new { supportedVersions = new { minimum = 2, maximum = 2 }, capabilities = Capabilities }), [root], new(1, 2));
        var host = new AdapterWorkerReadRangeClient(server, instance, session, protocol);
        Task<Stream> pending = host.ReadRangeAsync(new(instance, "same.txt", ReadOnlyMemory<byte>.Empty, 0, 1, "left"), timeout.Token).AsTask();
        ControlFrameEnvelope request = ControlFrameJsonCodec.Decode(await worker.ReadFrameAsync(timeout.Token));
        Guid streamId = Guid.NewGuid();
        var ready = new ControlFrameEnvelope(2, "ReadRangeReady", request.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = "left", streamId, length = 1 }));
        Task handling = host.HandleResponseAsync(ready, timeout.Token).AsTask();
        byte[] content = [1];
        await worker.WriteFrameAsync(WorkerBinaryChunkV2Codec.Encode(new(request.RequestId, instance, session, streamId, 0, content, true,
            new(Convert.ToHexString(SHA256.HashData(content))))
        { RootKey = "right" }), timeout.Token);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => handling);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pending);
        host.Close();
    }
}
