using System.Security.Cryptography;
using System.Text;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Host;

public sealed class BackgroundCommandRegistry(MirrorPulseProductCatalog catalog) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, Execution> _live = [];
    private bool _stopping;

    public sealed class Execution
    {
        internal CancellationTokenSource Stop { get; } = new();
        internal Task Work { get; set; } = Task.CompletedTask;
        public CancellationToken Token => Stop.Token;
        private int _phase;
        internal bool TryCancel() => Interlocked.CompareExchange(ref _phase, 1, 0) == 0;
        internal bool CancelRequested => Volatile.Read(ref _phase) == 1;
        internal bool Committed => Volatile.Read(ref _phase) == 2;

        // The transition and cancellation compete for one linearization point.
        // After this call succeeds the effect must finish even on Host shutdown.
        public void BeginCommit()
        {
            if (Interlocked.CompareExchange(ref _phase, 2, 0) != 0)
                throw new OperationCanceledException(Token);
        }
    }

    public async Task<MirrorPulseUserCommandRecord> StartAsync(Guid id, string action, string intent,
        Func<Execution, Task> execute, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(execute);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(intent)));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (await catalog.AdmitBackgroundCommandAsync(id, action, digest, token).ConfigureAwait(false))
            {
                var run = new Execution();
                _live.Add(id, run);
                run.Work = Task.Run(() => ExecuteAsync(id, run, execute), CancellationToken.None);
                return new(id, action, digest, "accepted");
            }
            return await catalog.ReadUserCommandAsync(id, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The accepted command is missing.");
        }
        finally { _gate.Release(); }
    }

    public async Task<string> CancelAsync(Guid id, CancellationToken token)
    {
        Task pending;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_live.TryGetValue(id, out var run) || run.Committed) return "too-late";
            if (!run.TryCancel()) return run.Committed ? "too-late" : "requested";
            pending = run.Stop.CancelAsync();
        }
        finally { _gate.Release(); }
        await pending.ConfigureAwait(false);
        return "requested";
    }

    private async Task ExecuteAsync(Guid id, Execution run, Func<Execution, Task> execute)
    {
        try
        {
            await catalog.TransitionBackgroundCommandAsync(id, "accepted", "running").ConfigureAwait(false);
            string result;
            try
            {
                run.Token.ThrowIfCancellationRequested();
                await execute(run).ConfigureAwait(false);
                result = "completed";
            }
            catch (OperationCanceledException) when (run.CancelRequested)
            {
                result = "cancelled";
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                result = "failed";
            }
            await catalog.TransitionBackgroundCommandAsync(id, "running", result).ConfigureAwait(false);
        }
        finally
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try { _live.Remove(id); }
            finally { _gate.Release(); }
            run.Stop.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        var tasks = new List<Task>();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _stopping = true;
            foreach (var run in _live.Values)
            {
                if (run.TryCancel()) tasks.Add(run.Stop.CancelAsync());
                tasks.Add(run.Work);
            }
        }
        finally { _gate.Release(); }
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }
}
