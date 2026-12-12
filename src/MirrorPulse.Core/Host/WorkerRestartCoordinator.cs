namespace MirrorPulse.Core.Host;

public sealed record WorkerRestartPolicy
{
    public WorkerRestartPolicy(int maxAttempts, TimeSpan rollingWindow, TimeSpan backoff)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(rollingWindow, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(backoff, TimeSpan.Zero);

        MaxAttempts = maxAttempts;
        RollingWindow = rollingWindow;
        Backoff = backoff;
    }

    public int MaxAttempts { get; }

    public TimeSpan RollingWindow { get; }

    public TimeSpan Backoff { get; }
}

public sealed record WorkerRestartResult(bool Allowed, int Attempt, DateTimeOffset? RetryAfter);

/// <summary>
/// Applies rolling-window limits to one deployment's sequential crash restarts.
/// </summary>
public sealed class WorkerRestartCoordinator
{
    private readonly WorkerRestartPolicy _policy;
    private readonly Queue<DateTimeOffset> _attempts = new();

    public WorkerRestartCoordinator(WorkerRestartPolicy policy) =>
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));

    public async ValueTask<WorkerRestartResult> WaitForRestartAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (_attempts.Count > 0 && now - _attempts.Peek() >= _policy.RollingWindow)
        {
            _attempts.Dequeue();
        }

        if (_attempts.Count >= _policy.MaxAttempts)
        {
            return new WorkerRestartResult(false, _attempts.Count, _attempts.Peek().Add(_policy.RollingWindow));
        }

        if (_policy.Backoff > TimeSpan.Zero)
        {
            await Task.Delay(_policy.Backoff, cancellationToken).ConfigureAwait(false);
        }

        _attempts.Enqueue(now);
        return new WorkerRestartResult(true, _attempts.Count, null);
    }
}
