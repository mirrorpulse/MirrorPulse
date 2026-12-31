using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Host;

/// <summary>Dispatch stopped before acquiring the root, without starting a new effect.</summary>
public sealed class ConflictRootNotReadyException() : InvalidOperationException("ConflictRootNotReady");

/// <summary>Serializes an original conflict choice across requests and the Host recovery loop.</summary>
public sealed class ConflictCommandExecutor(MirrorPulseProductCatalog catalog,
    Func<ConflictRequestIntent, CancellationToken, Task<MirrorPulseConflictCommandResult>> dispatch,
    CancellationToken shutdown) : IAsyncDisposable
{
    private readonly SemaphoreSlim[] _lanes = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
    private Task? _loop;
    private long _cursor;
    private volatile bool _faulted;
    public bool HasFailures => _faulted || _loop is { IsCompleted: true } && !_stop.IsCancellationRequested;

    public void Start()
    {
        if (_loop is not null) throw new InvalidOperationException("Conflict recovery already started.");
        _loop = RunAsync(_stop.Token);
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await RecoverPageAsync(token).ConfigureAwait(false); _faulted = false; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is not OutOfMemoryException) { _faulted = true; }
            await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
        }
    }

    internal async Task RecoverPageAsync(CancellationToken token)
    {
        var page = await catalog.ReadConflictRecoveryPageAsync(_cursor, token).ConfigureAwait(false);
        if (page.Count == 0) { _cursor = 0; return; }
        foreach (var entry in page)
        {
            try { await ExecuteAsync(entry, token).ConfigureAwait(false); }
            finally { _cursor = entry.Sequence; }
        }
        if (page.Count < 32) _cursor = 0;
    }

    public Task<MirrorPulseConflictCommandResult> SubmitAsync(ConflictRequest request, CancellationToken token) =>
        SubmitAsync(request, null, token);

    public async Task<MirrorPulseConflictCommandResult> SubmitAsync(ConflictRequest request, string? expectedSnapshot, CancellationToken token)
    {
        var entry = await catalog.EnqueueObservedConflictAsync(request, expectedSnapshot, token).ConfigureAwait(false);
        return await ExecuteAsync(entry, token).ConfigureAwait(false);
    }

    public async Task<ConflictRequestEntry> CancelAsync(ConflictRequestEntry entry, CancellationToken token)
    {
        if (entry.Terminal) return entry;
        if (entry.State == "queued")
        {
            var result = await catalog.AdvanceConflictRequestAsync(entry, "cancelled", null, null, token).ConfigureAwait(false);
            if (result.Terminal) return result;
        }
        throw new ConflictChoiceBusyException();
    }

    private async Task<MirrorPulseConflictCommandResult> ExecuteAsync(ConflictRequestEntry observed, CancellationToken token)
    {
        if (observed.Terminal) return observed.Result;
        var lane = _lanes[observed.CommandId.GetHashCode() & 31];
        await lane.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var entry = await catalog.ReadConflictRequestAsync(observed.CommandId, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("A durable conflict request disappeared.");
            if (entry.Terminal) return entry.Result;
            if (entry.State == "queued")
            {
                entry = await catalog.AdvanceConflictRequestAsync(entry, "executing", null, null, token).ConfigureAwait(false);
                if (entry.Terminal) return entry.Result;
            }

            if (entry.State == "submitted" && entry.Intent.Original.ChangeId == entry.Intent.Original.ConflictId.ToString("D"))
                await catalog.SettleSingleUploadRetryAsync(entry, null, token).ConfigureAwait(false);
            if (entry.State == "submitted" && entry.Intent.Original.Source == MirrorPulseConflictSource.Upload &&
                entry.ReceiptAction is "retry" or "keeplocal" or "keepboth")
                await catalog.RetireRejectedConflictRetryAsync(entry.CommandId, token).ConfigureAwait(false);
            var receipt = await catalog.ReadUserCommandAsync(entry.CommandId, token).ConfigureAwait(false);
            if (receipt is not null && (receipt.TargetId != entry.Intent.Request.ConflictId.ToString("D") ||
                receipt.Action != entry.ReceiptAction))
                throw new InvalidDataException("The conflict receipt belongs to another epoch.");
            if (receipt?.State is "resolved" or "superseded")
            {
                var remote = await catalog.ReadRemoteConflictActionReceiptAsync(entry.CommandId, token).ConfigureAwait(false);
                return await UpdateAsync(receipt.State, remote?.PreservedPath, null).ConfigureAwait(false);
            }
            if (entry.State == "submitted")
            {
                if (receipt is null) throw new InvalidDataException("A submitted action lost its journal receipt.");
                return receipt.State is "failed" or "cancelled"
                    ? await UpdateAsync("failed", null, "ConflictApplyFailed").ConfigureAwait(false)
                    : entry.Result;
            }
            var current = await catalog.FindPendingConflictAsync(entry.Intent.Request.ConflictId, token).ConfigureAwait(false);
            if (current != entry.Intent.Original)
            {
                // The upload journal may already own the exact retry. Never generate another effect.
                if (current is null && receipt?.State == "pending")
                    return await UpdateAsync("submitted", null, null).ConfigureAwait(false);
                return await UpdateAsync("superseded", null, "ConflictChanged").ConfigureAwait(false);
            }
            MirrorPulseConflictCommandResult result;
            try { result = await dispatch(entry.Intent, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var recorded = await catalog.ReadUserCommandAsync(entry.CommandId, token).ConfigureAwait(false);
                if (recorded?.State == "resolved") return await UpdateAsync("resolved", null, null).ConfigureAwait(false);
                if (recorded?.State == "failed" && error is NotSupportedException or ArgumentException or InvalidDataException &&
                    await catalog.FailUnownedPreparationAsync(entry, token).ConfigureAwait(false))
                    return (await catalog.ReadConflictRequestAsync(entry.CommandId, token).ConfigureAwait(false))!.Result;
                if (error is NotSupportedException or ArgumentException or InvalidDataException && recorded is null)
                    return await UpdateAsync("failed", null, "ConflictNotApplicable").ConfigureAwait(false);
                if (error is ConflictChoiceBusyException && recorded is null)
                    return await UpdateAsync("failed", null, "ConflictAlreadyOwned").ConfigureAwait(false);
                // A previous attempt may already own an effect. Do not infer its result from root readiness.
                string reason = error is ConflictRootNotReadyException && recorded is null
                    ? "ConflictRootNotReady" : "ConflictRecoveryPending";
                if (entry.ErrorCode == reason) return entry.Result;
                return await UpdateAsync("executing", null, reason).ConfigureAwait(false);
            }
            if (result.CommandId != entry.CommandId || result.ConflictId != entry.Intent.Request.ConflictId)
                throw new InvalidDataException("The action returned an unrelated command.");
            return await UpdateAsync(result.State == "pending" ? "submitted" : result.State,
                result.PreservedPath, result.ErrorCode).ConfigureAwait(false);

            async Task<MirrorPulseConflictCommandResult> UpdateAsync(string state, string? path, string? error)
                => (await catalog.AdvanceConflictRequestAsync(entry, state, state == "resolved" ? entry.Intent.Request.Destination ?? path : path, error, token).ConfigureAwait(false)).Result;
        }
        finally { lane.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { if (_loop is not null) await _loop.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally { _stop.Dispose(); }
    }
}
