using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Transport;

InstanceId instance = InstanceId.Parse(args[1]);
WorkerSessionId session = WorkerSessionId.Parse(args[3]);
bool configurationOnly = args.Length == 7 && args[6] == "--configuration-only";
string? cache = Environment.GetEnvironmentVariable("MP_TRANSFER_CACHE_DIR");
// Test coordination belongs to the stable fixture directory, outside session cleanup.
if (cache is not null && Path.GetFileName(cache) == session.Value.ToString("N") &&
    Directory.GetParent(cache) is { Name: "transfers", Parent: { } instanceDirectory } &&
    instanceDirectory.Name == instance.Value.ToString("N") && instanceDirectory.Parent?.Name == "mp-sessions-v1")
    cache = instanceDirectory.Parent.Parent!.FullName;
string? workerState = Environment.GetEnvironmentVariable("MP_WORKER_STATE_DIR");
string? modePath = cache is null ? null : Path.Combine(cache, ".mp-startup-fixture-mode");
string mode = modePath is not null && File.Exists(modePath) ? (await File.ReadAllTextAsync(modePath)).Trim() : "Normal";
if (mode == "DurableStateProbe")
{
    string state = workerState ?? throw new InvalidDataException("WorkerStateGrantRequired");
    if (!Directory.Exists(state)) throw new InvalidDataException("WorkerStateGrantMissing");
    string receipt = Path.Combine(state, ".mp-worker-state-fixture");
    if (!File.Exists(receipt))
        await File.WriteAllBytesAsync(receipt, JsonSerializer.SerializeToUtf8Bytes(new { instanceId = instance.Value, firstSession = session.Value }));
    using var retained = JsonDocument.Parse(await File.ReadAllBytesAsync(receipt));
    if (retained.RootElement.GetProperty("instanceId").GetGuid() != instance.Value)
        throw new InvalidDataException("WorkerStateInstanceMismatch");
}
using FileStream? heldResource = mode is "IgnoreStopWithOpenFile" or "IdleBeforePipeWithOpenFile" or "NormalWithOpenFile"
    ? new FileStream(Path.Combine(cache!, ".mp-startup-fixture-open-resource"), FileMode.Create, FileAccess.ReadWrite, FileShare.None)
    : null;
if (heldResource is not null)
{
    string pid = Path.Combine(cache!, ".mp-startup-fixture-pid");
    await File.WriteAllTextAsync(pid + ".pending", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    File.Move(pid + ".pending", pid);
}
if (mode == "ExitBeforePipe")
{
    while (!File.Exists(Path.Combine(cache!, ".mp-startup-fixture-exit"))) await Task.Delay(10);
    Environment.Exit(73);
}
if (mode is "IdleBeforePipe" or "IdleBeforePipeWithOpenFile") await Task.Delay(Timeout.InfiniteTimeSpan);
await using var pipe = new NamedPipeClientStream(".", args[5], PipeDirection.InOut, PipeOptions.Asynchronous);
await pipe.ConnectAsync(10000);
if (mode == "IdleBeforeHello") await Task.Delay(Timeout.InfiniteTimeSpan);
if (mode == "UnexpectedHello")
{
    await SendAsync(new(1, "Connected", Guid.NewGuid(), instance, session, false,
        JsonSerializer.SerializeToElement(new { secret = "startup-secret-needle" })));
    await Task.Delay(Timeout.InfiniteTimeSpan);
}
Guid helloId = Guid.NewGuid();
string[] capabilities = ["root-addresses", "stable-operations", "conditional-targets", "bounded-streams", "cancel-ack"];
if (configurationOnly) capabilities = [AdapterConfigurationCallbackContract.Capability];
if (mode is "OriginalDirectory" or "WrongOriginalDirectory" or "OrdinaryDirectoryReply" or "LostOriginalDirectoryReply")
    capabilities = [.. capabilities, AdapterDirectoryEffects.Capability];
if (mode is "HealthAtStartup" or "HealthRecovers" or "HealthInvalidField")
    capabilities = [.. capabilities, AdapterDeploymentContract.StructuredHealthCapability];
if (mode.StartsWith("Update", StringComparison.Ordinal) && mode != "UpdateUnsupported")
    capabilities = [.. capabilities, AdapterDeploymentContract.UpdateDiscoveryCapability];
await SendAsync(new(1, "Hello", helloId, instance, session, false, JsonSerializer.SerializeToElement(new
{
    supportedVersions = new { minimum = mode == "RejectedHello" ? 2 : 1, maximum = 2 },
    capabilities,
})));
ControlFrameEnvelope ready = await ReadAsync();
if (mode == "RejectedHello") await Task.Delay(Timeout.InfiniteTimeSpan);
if (ready.MessageType != "Ready" || !ready.IsResponse || ready.RequestId != helloId) return;
if (configurationOnly)
{
    if (!ready.Payload.GetProperty("configurationOnly").GetBoolean() ||
        ready.Payload.GetProperty("roots").GetArrayLength() != 0 ||
        ready.Payload.GetProperty("selectedVersion").GetInt32() != 2)
        throw new InvalidDataException("ConfigurationOnlyReadyRequired");

    if (File.Exists(Path.Combine(workerState!, ".fixture-live-worker-state")))
        throw new InvalidDataException("The authorization Worker received the live Worker state.");
    await File.WriteAllTextAsync(Path.Combine(workerState!, ".fixture-authorization-worker-state"), "configuration");
    await ServeAuthorizationAsync();
    return;
}
if (mode == "RejectConfiguration")
{
    await SendAsync(new(ready.ProtocolVersion, "Error", Guid.NewGuid(), instance, session, false,
        JsonSerializer.SerializeToElement(new { code = "InvalidConfiguration", detail = "fixture-secret" })));
    return;
}
string[] selectedCapabilities = ready.ProtocolVersion == 2
    ? ready.Payload.GetProperty("capabilities").EnumerateArray().Select(value => value.GetString()!).ToArray()
    : [];
if (mode.StartsWith("Update", StringComparison.Ordinal))
{
    if (selectedCapabilities.Contains(AdapterDeploymentContract.UpdateDiscoveryCapability, StringComparer.Ordinal) !=
        (mode != "UpdateUnsupported")) throw new InvalidDataException("Wrong update discovery negotiation.");
    await SendAsync(new(2, "Connected", Guid.NewGuid(), instance, session, false, JsonSerializer.SerializeToElement(new { })));
    while (true)
    {
        ControlFrameEnvelope check = await ReadAsync();
        if (check.MessageType == "Stop") return;
        if (check.MessageType != AdapterDeploymentContract.CheckUpdateMessage || check.Payload.TryGetProperty("rootKey", out _))
            throw new InvalidDataException("Expected a deployment-wide update check.");
        if (mode == "UpdateDelayed")
        {
            string marker = Path.Combine(cache!, ".mp-update-in-flight");
            if (!File.Exists(marker)) await File.WriteAllTextAsync(marker, "received");
            while (!File.Exists(Path.Combine(cache!, ".mp-update-reply"))) await Task.Delay(20);
        }
        var fixtureOffer = mode == "UpdateCurrent" ? null : new
        {
            adapterId = mode == "UpdateOtherAdapter" ? "example.other" : "example.protocolfixture",
            version = "1.0.1",
            location = mode switch
            {
                "UpdateLocal" => Path.Combine(cache!, "next.mpadapter"),
                "UpdateInvalidLocation" => "http://example.invalid/next.mpadapter",
                _ => "https://example.invalid/next.mpadapter?access=fixture",
            },
        };
        JsonElement response = mode == "UpdateOfficialLocal"
            ? JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(cache!, ".mp-update-offer.json")))
            : JsonSerializer.SerializeToElement(new { offer = fixtureOffer });
        await SendAsync(new(2, AdapterDeploymentContract.UpdateOfferMessage, check.RequestId, instance, session, true, response));
    }
}
if (mode is "HealthAtStartup" or "HealthRecovers" or "HealthInvalidField" or "HealthWithoutCapability")
{
    bool expectedCapability = mode != "HealthWithoutCapability";
    if (selectedCapabilities.Contains(AdapterDeploymentContract.StructuredHealthCapability, StringComparer.Ordinal) != expectedCapability)
        throw new InvalidDataException("Wrong health capability negotiation.");
    if (mode == "HealthRecovers") await SendAsync(new(2, "Connected", Guid.NewGuid(), instance, session, false,
        JsonSerializer.SerializeToElement(new { })));
    await SendAsync(new(2, "AdapterHealthReport", Guid.NewGuid(), instance, session, false, JsonSerializer.SerializeToElement(new
    {
        issues = new[]
        {
            new { reason = "ExpiredCredential", fieldKey = mode == "HealthInvalidField" ? "endpoint" : "token", detail = "ignored-fixture-detail" },
        },
    })));
    if (mode == "HealthAtStartup")
    {
        await SendAsync(new(2, "Error", Guid.NewGuid(), instance, session, false,
            JsonSerializer.SerializeToElement(new { code = "ignored-fixture-detail" })));
        return;
    }
    if (mode == "HealthRecovers")
    {
        while (!File.Exists(Path.Combine(cache!, ".mp-health-recovered"))) await Task.Delay(20);
        await SendAsync(new(2, "AdapterHealthReport", Guid.NewGuid(), instance, session, false,
            JsonSerializer.SerializeToElement(new { issues = Array.Empty<object>() })));
    }
    ControlFrameEnvelope stopped = await ReadAsync();
    if (stopped.MessageType != "Stop") throw new InvalidDataException("Expected Worker Stop.");
    return;
}
if (ready.ProtocolVersion == 2)
{
    JsonElement[] roots = ready.Payload.GetProperty("roots").EnumerateArray().ToArray();
    foreach (JsonElement root in roots)
    {
        string key = root.GetProperty("rootKey").GetString()!;
        if (key == "fixture" && roots.Length == 1)
        {
            if (File.Exists(Path.Combine(workerState!, ".fixture-authorization-worker-state")))
                throw new InvalidDataException("Authorization and live Worker state are not isolated.");
            await File.WriteAllTextAsync(Path.Combine(workerState!, ".fixture-live-worker-state"), "live");
            continue;
        }
        if (root.GetProperty("configuration").GetProperty("sourcePath").GetString() != key + "-source")
            throw new InvalidDataException("Root configuration was misrouted.");
    }
}
await SendAsync(new(ready.ProtocolVersion, "Connected", Guid.NewGuid(), instance, session, false,
    JsonSerializer.SerializeToElement(new { })));
var files = new Dictionary<(string Root, string Path), (byte[] Content, string Revision)>
{
    [("left", "same.txt")] = (Encoding.UTF8.GetBytes("left"), "left/revision"),
    [("right", "same.txt")] = (Encoding.UTF8.GetBytes("rght"), "right/revision"),
};
var directories = new HashSet<(string Root, string Path)>();
var acceptedOperations = new Dictionary<Guid, (string Signature, string? Revision)>();
while (true)
{
    ControlFrameEnvelope request = await ReadAsync();
    if (request.MessageType == "Stop")
    {
        if (mode == "IgnoreStopWithOpenFile") await Task.Delay(Timeout.InfiniteTimeSpan);
        return;
    }
    if (request.MessageType == AdapterDirectoryRetirementWire.RequestMessage)
    {
        var retirement = AdapterDirectoryRetirementWire.ReadRequest(new(request.ProtocolVersion, request.MessageType,
            request.RequestId, instance.Value, session.Value, request.IsResponse, request.Payload), selectedCapabilities);
        var original = retirement.Retirement.OriginalDirectory;
        if (mode == "OrdinaryDirectoryReply")
        {
            await SendAsync(new(2, "MutationComplete", request.RequestId, instance, session, true,
                JsonSerializer.SerializeToElement(new { rootKey = original.Directory.RootKey, operationId = retirement.Operation.OperationId })));
            continue;
        }
        var receipt = new AdapterOwnedChildEffectReceipt(1, instance.Value, original.AdmissionId, Guid.NewGuid(),
            retirement.Operation.OperationId, retirement.OperationKind, retirement.RequestFingerprint, original.Directory,
            mode == "WrongOriginalDirectory" ? "later-generation" : original.Generation, null,
            retirement.OriginalParents.Select(parent => new AdapterOwnedParentTransition(parent, parent.OriginalRevision,
                "after-retirement", null, "AQID")).ToArray());
        if (mode == "LostOriginalDirectoryReply")
        {
            string receiptPath = Path.Combine(workerState ?? throw new InvalidDataException("WorkerStateGrantRequired"), ".mp-original-directory-fixture-receipt");
            if (!File.Exists(receiptPath))
            {
                await File.WriteAllBytesAsync(receiptPath, AdapterProtocolJson.Encode(receipt));
                return;
            }
            receipt = AdapterProtocolJson.Decode<AdapterOwnedChildEffectReceipt>(await File.ReadAllBytesAsync(receiptPath));
            retirement.RequireAcceptedReceipt(receipt);
        }
        await SendAsync(new(2, AdapterDirectoryRetirementWire.ResponseMessage, request.RequestId, instance, session, true,
            AdapterProtocolJson.ToElement(receipt)));
        continue;
    }
    string requestRoot = request.Payload.GetProperty("rootKey").GetString()!;
    string requestPath = request.Payload.TryGetProperty("path", out JsonElement pathElement) ? pathElement.GetString()! : "";
    if (request.MessageType == "Stat")
        await SendAsync(new(ready.ProtocolVersion, "StatResult", request.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = requestRoot, revision = files.TryGetValue((requestRoot, requestPath), out var file) ? file.Revision : directories.Contains((requestRoot, requestPath)) ? "directory" : null })));
    if (request.MessageType == "List")
        await SendAsync(new(ready.ProtocolVersion, "DirectoryPage", request.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = request.Payload.GetProperty("rootKey").GetString(), entries = Array.Empty<object>(), isComplete = true, cursor = (string?)null })));
    if (request.MessageType == "ReadRange")
    {
        string rootKey = request.Payload.GetProperty("rootKey").GetString()!;
        byte[] data = files[(rootKey, requestPath)].Content;
        Guid streamId = Guid.NewGuid();
        await SendAsync(new(ready.ProtocolVersion, "ReadRangeReady", request.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey, streamId, length = data.Length })));
        byte[] chunk = WorkerBinaryChunkV2Codec.Encode(new(request.RequestId, instance, session, streamId,
            request.Payload.GetProperty("offset").GetInt64(), data, true,
            Sha256Digest.Parse(Convert.ToHexString(SHA256.HashData(data))))
        { RootKey = rootKey });
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix, checked((uint)chunk.Length));
        await pipe.WriteAsync(prefix);
        await pipe.WriteAsync(chunk);
        await pipe.FlushAsync();
    }
    if (request.MessageType is "CreateDirectory" or "Move" or "Delete" or "Upload")
    {
        Guid operationId = request.Payload.GetProperty("operationId").GetGuid();
        string destinationRoot = request.Payload.TryGetProperty("destinationRootKey", out JsonElement destination) ? destination.GetString()! : requestRoot;
        string destinationPath = request.Payload.TryGetProperty("destinationPath", out JsonElement target) ? target.GetString()! : requestPath;
        string signature = request.MessageType + "/" + requestRoot + "/" + requestPath + "/" + destinationRoot + "/" + destinationPath;
        string? revision;
        if (acceptedOperations.TryGetValue(operationId, out var accepted))
        {
            if (accepted.Signature != signature) throw new InvalidDataException("Operation ID changed binding.");
            revision = accepted.Revision;
        }
        else
        {
            if (request.MessageType == "Upload")
            {
                Guid streamId = request.Payload.GetProperty("streamId").GetGuid();
                long length = request.Payload.GetProperty("length").GetInt64();
                await SendAsync(new(2, "UploadReady", request.RequestId, instance, session, true,
                    JsonSerializer.SerializeToElement(new { rootKey = requestRoot, operationId, streamId })));
                using var data = new MemoryStream();
                while (true)
                {
                    BinaryChunkFrame chunk = WorkerBinaryChunkV2Codec.Decode(await LengthPrefixedFrameReader.ReadAsync(pipe));
                    if (chunk.RootKey != requestRoot || chunk.RequestId != request.RequestId || chunk.WorkerSessionId != session ||
                        chunk.InstanceId != instance || chunk.StreamId != streamId || chunk.Offset != data.Length || chunk.Data.Length > length - data.Length)
                        throw new InvalidDataException("Upload binding mismatch.");
                    data.Write(chunk.Data.Span);
                    if (!chunk.EndOfStream) continue;
                    if (data.Length != length) throw new InvalidDataException("Upload length mismatch.");
                    break;
                }
                byte[] content = data.ToArray();
                revision = Convert.ToHexString(SHA256.HashData(content));
                files[(requestRoot, requestPath)] = (content, revision);
            }
            else if (request.MessageType == "Move")
            {
                var source = files[(requestRoot, requestPath)];
                if (files.ContainsKey((destinationRoot, destinationPath))) throw new InvalidDataException("Destination exists.");
                files.Add((destinationRoot, destinationPath), source);
                files.Remove((requestRoot, requestPath));
                revision = source.Revision;
            }
            else if (request.MessageType == "Delete")
            {
                files.Remove((requestRoot, requestPath));
                directories.Remove((requestRoot, requestPath));
                revision = null;
            }
            else
            {
                if (!directories.Add((requestRoot, requestPath))) throw new InvalidDataException("Directory exists.");
                revision = "directory";
            }
            acceptedOperations.Add(operationId, (signature, revision));
        }
        await SendAsync(new(2, request.MessageType == "Upload" ? "UploadComplete" : "MutationComplete", request.RequestId, instance, session, true,
            JsonSerializer.SerializeToElement(new { rootKey = requestRoot, operationId, revision })));
    }
}

async Task ServeAuthorizationAsync()
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    await SendAsync(new(2, "Connected", Guid.NewGuid(), instance, session, false, JsonSerializer.SerializeToElement(new { })));
    Guid? activeInvocation = null;
    while (true)
    {
        ControlFrameEnvelope frame = await ReadAsync();
        if (frame.MessageType == "Stop") return;
        if (frame.WorkerSessionId != session || frame.InstanceId != instance || frame.ProtocolVersion != 2 || frame.IsResponse)
            throw new InvalidDataException("ConfigurationCallbackWrongScope");
        AdapterConfigurationCallbackRequest request = frame.Payload.Deserialize<AdapterConfigurationCallbackRequest>(json)!;
        AdapterConfigurationCallbackResult result;
        switch (frame.MessageType)
        {
            case AdapterConfigurationCallbackContract.StartMessage when activeInvocation is null:
                activeInvocation = request.InvocationId;
                if (request.CallbackId == "sync-message")
                    await SendAsync(new(2, "RemoteBatch", Guid.NewGuid(), instance, session, false, JsonSerializer.SerializeToElement(new { })));
                if (request.CallbackId == "foreign-credential")
                    await SendAsync(new(2, "CredentialRequest", Guid.NewGuid(), instance, session, false,
                        JsonSerializer.SerializeToElement(new { referenceId = Guid.NewGuid().ToString("D") })));
                result = new(request.InvocationId, request.CallbackId, AdapterConfigurationCallbackState.Pending,
                    InteractionUri: request.CallbackId == "desktop-authorize" ? null :
                        new(request.CallbackId == "insecure-page" ? "http://example.test/authorize" : "https://example.test/authorize"));
                break;
            case AdapterConfigurationCallbackContract.PollMessage when request.InvocationId == activeInvocation:
                result = new(request.CallbackId == "other-invocation" ? Guid.NewGuid() : request.InvocationId, request.CallbackId,
                    AdapterConfigurationCallbackState.Completed,
                    [new(request.CallbackId == "other-field" ? "other" : "token", "fixture-authorization")]);
                break;
            case AdapterConfigurationCallbackContract.CancelMessage when request.InvocationId == activeInvocation:
                result = new(request.InvocationId, request.CallbackId, AdapterConfigurationCallbackState.Cancelled);
                break;
            default:
                throw new InvalidDataException("ConfigurationCallbackWrongInvocation");
        }

        await SendAsync(new(2, AdapterConfigurationCallbackContract.ResultMessage, frame.RequestId, instance,
            request.CallbackId == "other-session" ? WorkerSessionId.New() : session, true, JsonSerializer.SerializeToElement(result, json)));
    }
}

async Task<ControlFrameEnvelope> ReadAsync() => ControlFrameJsonCodec.Decode(await LengthPrefixedFrameReader.ReadAsync(pipe));
async Task SendAsync(ControlFrameEnvelope frame)
{
    byte[] payload = ControlFrameJsonCodec.Encode(frame);
    byte[] prefix = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(prefix, checked((uint)payload.Length));
    await pipe.WriteAsync(prefix);
    await pipe.WriteAsync(payload);
    await pipe.FlushAsync();
}

namespace MirrorPulse.Worker.ProtocolFixture
{
    public static class ProtocolFixtureMarker;
}
