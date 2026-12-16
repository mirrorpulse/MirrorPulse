using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Transport;

namespace MirrorPulse.Core.Host;

/// <summary>Streams one CfSharp local journal file to an Adapter Worker.</summary>
[SuppressMessage("Design", "CA1001", Justification =
    "The owning Supervisor disposes the per-instance operation gate after the pipe closes.")]
public sealed class AdapterWorkerUploadClient
{
    internal Func<Guid, long, IDisposable>? ReserveCache { get; init; }
    private const int MaximumChunkBytes = 1024 * 1024;
    private readonly AdapterWorkerReadRangeClient _channel;
    private readonly InstanceId _instanceId;
    private readonly WorkerSessionId _sessionId;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly object _pendingLock = new();
    private TaskCompletionSource<string>? _completion;
    private TaskCompletionSource<Guid>? _ready;
    private Guid _requestId;
    private Guid _streamId;
    private Guid _operationId;
    private string? _rootKey;
    private string? _expectedRevision;
    private bool _closed;
    private Guid _cancelId;
    private TaskCompletionSource<bool>? _cancelAck;

    public AdapterWorkerUploadClient(
        AdapterWorkerReadRangeClient channel,
        InstanceId instanceId,
        WorkerSessionId sessionId)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _instanceId = instanceId;
        _sessionId = sessionId;
    }

    public async ValueTask<string> UploadAsync(
        MirrorPulseWorkerUploadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Content);
        if (request.RequireConditionalTargetSupport && _channel.ProtocolVersion != 2)
            throw new NotSupportedException("This upload requires negotiated Worker V2 conditional target support before dispatch.");
        if (request.InstanceId != _instanceId || request.Length < 0 ||
            !request.Content.CanRead || request.Content.Length - request.Content.Position < request.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The Worker upload is invalid.");
        }

        Guid operationId = request.OperationId ?? Guid.NewGuid();
        if (operationId == Guid.Empty) throw new ArgumentException("The Worker operation ID must not be empty.", nameof(request));
        Guid requestId = _channel.ProtocolVersion == 2 ? Guid.NewGuid() : operationId;
        if (requestId == Guid.Empty) throw new ArgumentException("The Worker operation ID must not be empty.", nameof(request));
        string? expectedHash = request.ExpectedContentSha256 is { } expected
            ? Sha256Digest.Parse(expected).Hexadecimal : null;
        using IncrementalHash? contentHash = expectedHash is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void VerifyTransmittedContent()
        {
            if (contentHash is not null && Convert.ToHexString(contentHash.GetHashAndReset()) != expectedHash)
                throw new InvalidDataException("The transmitted content no longer matches the durable upload intent.");
        }
        Guid streamId = _channel.ProtocolVersion == 2 ? Guid.NewGuid() : request.OperationId ?? Guid.NewGuid();
        var fields = new Dictionary<string, object?>
        {
            ["path"] = request.NormalizedPath,
            ["expectedRevision"] = request.ExpectedRevision,
            ["length"] = request.Length,
            ["streamId"] = streamId,
            ["operationId"] = request.OperationId,
        };
        AdapterWorkerProtocolSession.AddDurableCopyMode(_channel.Protocol, request.RootKey, request.DurableCopyMode, request.DurableParentCopyOperationId,
            request.OperationId is not null && expectedHash is not null && request.ExpectedRevision is null && request.DestinationMustBeAbsent, fields);
        JsonElement payload = _channel.MutationPayload(request.RootKey, fields, operationId, expectedRevision: request.ExpectedRevision,
            destinationMustBeAbsent: request.ExpectedRevision is null && request.DestinationMustBeAbsent);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        var ready = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? cache = null;
        bool dispatched = false;
        bool finalFrameSent = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            cache = ReserveCache?.Invoke(operationId, request.Length);
            lock (_pendingLock)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                _requestId = requestId;
                _operationId = operationId;
                _rootKey = request.RootKey;
                _expectedRevision = request.ExpectedRevision;
                _ready = ready;
                _completion = completion;
            }

            await _channel.WriteControlAsync(new ControlFrameEnvelope(1, "Upload", requestId,
                _instanceId, _sessionId, false, payload), cancellationToken).ConfigureAwait(false);
            dispatched = true;
            Guid acceptedStream = await ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (acceptedStream != streamId)
            {
                throw new InvalidDataException("The Worker accepted a different upload stream.");
            }

            long offset = 0;
            while (offset < request.Length)
            {
                int count = checked((int)Math.Min(MaximumChunkBytes, request.Length - offset));
                byte[] buffer = new byte[count];
                await request.Content.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
                contentHash?.AppendData(buffer);
                // A surviving writable mapping can alter a normal shared read handle.
                // Bind the durable proof to the bytes actually sent, before the final
                // frame authorizes the Worker to commit its temporary upload.
                if (offset + count == request.Length) VerifyTransmittedContent();
                await _channel.WriteChunkAsync(new BinaryChunkFrame(requestId, _instanceId, _sessionId,
                    streamId, offset, buffer, offset + count == request.Length,
                    Sha256Digest.Parse(Convert.ToHexString(SHA256.HashData(buffer))))
                { RootKey = request.RootKey }, cancellationToken)
                    .ConfigureAwait(false);
                offset += count;
            }

            if (request.Length == 0)
            {
                VerifyTransmittedContent();
                await _channel.WriteChunkAsync(new BinaryChunkFrame(requestId, _instanceId, _sessionId,
                    streamId, 0, ReadOnlyMemory<byte>.Empty, true,
                    Sha256Digest.Parse(Convert.ToHexString(SHA256.HashData(ReadOnlySpan<byte>.Empty))))
                { RootKey = request.RootKey }, cancellationToken)
                    .ConfigureAwait(false);
            }

            finalFrameSent = true;
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            bool cancellationConfirmed = false;
            if (_channel.ProtocolVersion == 2 && dispatched && !completion.Task.IsCompleted)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var acknowledgment = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Guid cancelId = Guid.NewGuid();
                lock (_pendingLock) { _cancelId = cancelId; _cancelAck = acknowledgment; }
                try
                {
                    await _channel.WriteControlAsync(new ControlFrameEnvelope(2, "Cancel", cancelId,
                        _instanceId, _sessionId, false, JsonSerializer.SerializeToElement(new
                        { rootKey = request.RootKey, targetRequestId = requestId, operationId })), deadline.Token).ConfigureAwait(false);
                    cancellationConfirmed = await acknowledgment.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                    try { await completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false); }
                    catch (IOException) when (completion.Task.IsCompleted) { /* Observe the canceled target's terminal response. */ }
                }
                catch { _channel.AbortSession(); }
            }
            // A late Cancel cannot roll back a final frame. Only a correlated
            // Worker result can establish the revision, never the CancelAck alone.
            if (_channel.ProtocolVersion == 2 && finalFrameSent && failure is OperationCanceledException)
            {
                if (completion.Task.IsCompletedSuccessfully ||
                    completion.Task.Exception?.InnerException is MirrorPulseWorkerMutationConflictException or Sync.MirrorPulseMutationAmbiguousException)
                    return await completion.Task.ConfigureAwait(false);
                if (!cancellationConfirmed || !completion.Task.IsCompleted)
                    throw new Sync.MirrorPulseMutationAmbiguousException();
            }
            throw;
        }
        finally
        {
            lock (_pendingLock)
            {
                if (ReferenceEquals(_completion, completion))
                {
                    _completion = null;
                    _expectedRevision = null;
                    _ready = null;
                    _cancelAck = null;
                    if (!completion.Task.IsCompleted)
                    {
                        _closed = true;
                    }
                }
            }

            cache?.Dispose();
            _operation.Release();
        }
    }

    public bool CanHandle(ControlFrameEnvelope frame)
    {
        lock (_pendingLock)
        {
            return !_closed && _completion is not null && (frame.RequestId == _requestId || (_cancelAck is not null && frame.RequestId == _cancelId)) &&
                frame.InstanceId == _instanceId && frame.WorkerSessionId == _sessionId;
        }
    }

    public ValueTask HandleResponseAsync(ControlFrameEnvelope frame)
    {
        TaskCompletionSource<Guid>? ready;
        TaskCompletionSource<string>? completion;
        string? requestedRevision;
        lock (_pendingLock)
        {
            if (!CanHandle(frame))
            {
                throw new InvalidDataException("The Worker response has no matching upload request.");
            }

            ready = _ready;
            completion = _completion;
            requestedRevision = _expectedRevision;
        }

        if (frame.RequestId == _cancelId && _cancelAck is { } acknowledgment)
        {
            _channel.ValidateResponse(frame, _rootKey);
            if (frame.MessageType != "CancelAck" || frame.Payload.GetProperty("targetRequestId").GetGuid() != _requestId ||
                frame.Payload.GetProperty("status").GetString() is not ("canceled" or "alreadyCompleted"))
                throw new InvalidDataException("CancelResponseMismatch");
            acknowledgment.TrySetResult(frame.Payload.GetProperty("status").GetString() == "canceled");
            return ValueTask.CompletedTask;
        }

        _channel.ValidateOperationResponse(frame, _rootKey, _operationId);
        if (frame.MessageType == "UploadReady")
        {
            Guid streamId = frame.Payload.GetProperty("streamId").GetGuid();
            _streamId = streamId;
            ready!.TrySetResult(streamId);
            return ValueTask.CompletedTask;
        }

        if (frame.MessageType == "UploadComplete")
        {
            string revision = frame.Payload.GetProperty("revision").GetString()
                ?? throw new InvalidDataException("The Worker upload revision is missing.");
            completion!.TrySetResult(revision);
            return ValueTask.CompletedTask;
        }

        if (frame.MessageType == "OperationError")
        {
            string code = frame.Payload.GetProperty("code").GetString() ?? "Unknown";
            Exception exception = code == "RemoteConflict"
                ? new MirrorPulseWorkerMutationConflictException(
                    // An error need not echo the original conditional request. Never infer an actual version.
                    (frame.Payload.TryGetProperty("expectedRevision", out JsonElement expected) ? expected.GetString() : null) ?? requestedRevision,
                    frame.Payload.TryGetProperty("actualRevision", out JsonElement actual) ? actual.GetString() : null)
                : code == "MutationOutcomeAmbiguous"
                    ? new Sync.MirrorPulseMutationAmbiguousException("The Worker has no original upload copy evidence.")
                    : new IOException($"The Adapter Worker upload failed: {code}.");
            ready!.TrySetException(exception);
            completion!.TrySetException(exception);
            return ValueTask.CompletedTask;
        }

        throw new InvalidDataException("The Worker returned an unexpected upload response.");
    }

    public void Close()
    {
        lock (_pendingLock)
        {
            _closed = true;
            _ready?.TrySetException(new IOException("The Adapter Worker disconnected."));
            _completion?.TrySetException(new IOException("The Adapter Worker disconnected."));
            _cancelAck?.TrySetException(new IOException("The Adapter Worker disconnected."));
        }
    }
}
