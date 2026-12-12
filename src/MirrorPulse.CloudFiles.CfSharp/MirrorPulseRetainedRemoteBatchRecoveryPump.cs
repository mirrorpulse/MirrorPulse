using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Retries original retained input in bounded, rotating owner pages without enumerating Adapter data.</summary>
internal sealed class MirrorPulseRetainedRemoteBatchRecoveryPump(
    MirrorPulseProductCatalog catalog, Func<InstanceId, bool>? mayDispatch,
    Func<InstanceId, CancellationToken, ValueTask<bool>> resume, TimeSpan? interval = null) : IAsyncDisposable
{
    private readonly TimeSpan _interval = interval is null ? TimeSpan.FromSeconds(30) :
        interval > TimeSpan.Zero ? interval.Value : throw new ArgumentOutOfRangeException(nameof(interval));
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _lifetime = new();
    private InstanceId? _after;
    private Task? _loop;
    private volatile bool _scanFailed;
    private enum Fault { Retry, Paused }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<InstanceId, Fault> _failed = new();
    internal bool HasFailures => _scanFailed || !_failed.IsEmpty || (_loop is { IsCompleted: true } && !_shutdown.IsCancellationRequested);
    private Task? _disposal;

    internal void Start()
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_disposal is not null, this);
            if (_loop is not null) throw new InvalidOperationException("Retained remote recovery has already started.");
            _loop = RunAsync();
        }
    }

    /// <summary>Visits at most 64 retained owners, advancing past offline, fenced and failed owners.</summary>
    internal async Task RecoverOnceAsync(CancellationToken token)
    {
        lock (_lifetime) ObjectDisposedException.ThrowIf(_disposal is not null, this);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
        await _turn.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            var owners = await catalog.ReadRetainedRemoteBatchOwnersAsync(_after, stop.Token).ConfigureAwait(false);
            ClearCompletedOwners(owners);
            if (owners.Count == 0 && _after is not null)
            {
                _after = null;
                owners = await catalog.ReadRetainedRemoteBatchOwnersAsync(null, stop.Token).ConfigureAwait(false);
                ClearCompletedOwners(owners);
            }
            foreach (var instance in owners)
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    if (_failed.GetValueOrDefault(instance) == Fault.Paused || mayDispatch?.Invoke(instance) is false) continue;
                    bool completed = await resume(instance, stop.Token).ConfigureAwait(false);
                    _failed.TryRemove(instance, out _);
                    if (completed) continue;
                    await catalog.MarkRetainedRemoteBatchRecoveryPendingAsync(instance, stop.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException || !stop.IsCancellationRequested)
                {
                    _failed[instance] = error is InvalidDataException ? Fault.Paused : Fault.Retry;
                    // Preserve the envelope and isolate this owner, including a failed status write.
                    // Ordinary diagnostics must not include batch bodies or exception/source text.
                    try { await catalog.MarkRetainedRemoteBatchRecoveryPendingAsync(instance, stop.Token).ConfigureAwait(false); }
                    catch (Exception statusError) when (statusError is not OperationCanceledException || !stop.IsCancellationRequested) { }
                }
                finally { _after = instance; }
            }
        }
        finally { _turn.Release(); }
    }

    // The catalog orders canonical instance IDs as text. Retire stale faults only
    // inside the range this page proves complete, without rereading batch payloads.
    private void ClearCompletedOwners(IReadOnlyList<InstanceId> owners)
    {
        if (_failed.IsEmpty) return;
        string? after = _after?.ToString();
        string? last = owners.Count == 0 ? null : owners[^1].ToString();
        foreach (var failed in _failed.Keys)
        {
            string key = failed.ToString();
            if (string.CompareOrdinal(key, after) > 0 && (last is null || string.CompareOrdinal(key, last) <= 0) &&
                !owners.Contains(failed))
                _failed.TryRemove(failed, out _);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                // Delay after every bounded turn, also after an unchanged retry or scan failure.
                await Task.Delay(_interval, _shutdown.Token).ConfigureAwait(false);
                try { await RecoverOnceAsync(_shutdown.Token).ConfigureAwait(false); _scanFailed = false; }
                catch (Exception error) when (error is not OperationCanceledException || !_shutdown.IsCancellationRequested) { _scanFailed = true; }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifetime) return new(_disposal ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        try { await _shutdown.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* A failed cancellation callback must not bypass the original owner drain. */ }
        if (_loop is not null) await _loop.ConfigureAwait(false);
        // The Runtime awaits this outside its library/scheduler gates and before disposing their owners.
        await _turn.WaitAsync().ConfigureAwait(false);
        _turn.Dispose();
        _shutdown.Dispose();
    }
}
