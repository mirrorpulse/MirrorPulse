using System.Net.NetworkInformation;
using System.Threading.Channels;

namespace MirrorPulse.Core.Host;

/// <summary>Serializes Windows network events outside the notification thread and drains before Host teardown.</summary>
public sealed class MirrorPulseNetworkMonitor : IAsyncDisposable
{
    private readonly Channel<bool> _edges = Channel.CreateUnbounded<bool>(new() { SingleReader = true });
    private readonly MirrorPulseNetworkStateTrigger _trigger;
    private readonly Task _consumer;
    private volatile bool _failed;

    public MirrorPulseNetworkMonitor(Action resume) : this(NetworkInterface.GetIsNetworkAvailable(), resume)
    {
        NetworkChange.NetworkAvailabilityChanged += OnChanged;
        Observe(NetworkInterface.GetIsNetworkAvailable());
    }

    internal MirrorPulseNetworkMonitor(bool initiallyOnline, Action resume)
    {
        ArgumentNullException.ThrowIfNull(resume);
        _trigger = new(initiallyOnline, _ => { resume(); return ValueTask.CompletedTask; });
        _consumer = ConsumeAsync();
    }

    public bool HasFailures => _failed || _consumer.IsFaulted;
    internal void Observe(bool online) => _edges.Writer.TryWrite(online);
    private void OnChanged(object? sender, NetworkAvailabilityEventArgs args) => Observe(args.IsAvailable);

    private async Task ConsumeAsync()
    {
        await foreach (bool online in _edges.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if ((await _trigger.ObserveAsync(online).ConfigureAwait(false)).DrainRequested) _failed = false;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { _failed = true; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
        _edges.Writer.TryComplete();
        try { await _consumer.ConfigureAwait(false); }
        finally { _trigger.Dispose(); }
    }
}
