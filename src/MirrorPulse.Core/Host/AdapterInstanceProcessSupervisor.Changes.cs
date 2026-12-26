using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Host;

public sealed partial class AdapterInstanceProcessSupervisor
{
    private sealed class Trial
    {
        internal TaskCompletionSource Handshake { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Commit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Published { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<InstanceId, Trial> _trials = new();

    public async Task SelectInstallationAsync(InstanceId id, InstallId installId, CancellationToken token)
    {
        var change = new MirrorPulseProductCatalog.DeploymentChange(id);
        await _catalog.SelectInstallationCoreAsync(id, installId, change, token).ConfigureAwait(false);
        await ApplyChangeAsync(change, token).ConfigureAwait(false);
    }

    // The real replacement process must accept the candidate before the catalog
    // changes. It cannot receive ordinary work until the revision check commits.
    internal async Task ApplyChangeAsync(MirrorPulseProductCatalog.DeploymentChange change, CancellationToken token)
    {
        var id = change.Id;
        var next = change.Candidate;
        var instance = next.Instances.Single(item => item.InstanceId == id);
        var package = next.Installations.Single(item => item.InstallId == instance.InstallId);
        WorkerPersistentStateDirectory.RequireSeparateCaches(_catalog.WorkerStateRootPath, next.Instances);
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = await _catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
            var previous = current.Instances.Single(item => item.InstanceId == id);
            if (previous.InstallId != instance.InstallId)
            {
                _catalog.PublisherTrust.WhileTrusted(package, static () => true);
                await SignedProcessAdapterInstaller.VerifyInstalledAsync(package, token).ConfigureAwait(false);
            }
            if (previous.InstallId == instance.InstallId && previous.ConfigurationRevision == instance.ConfigurationRevision)
                return;
            await DrainAsync(id).ConfigureAwait(false);
            try
            {
                if (!instance.Enabled || IsQuarantined(id) || AdapterDeploymentHealth.Read(package, instance, [], null)
                    .Any(issue => issue.RequiresConfiguration))
                {
                    await _catalog.CommitDeploymentChangeAsync(change, token).ConfigureAwait(false);
                    return;
                }
                var trial = new Trial();
                _trials[id] = trial;
                await LaunchAsync(next, instance).ConfigureAwait(false);
                if (!_workers.TryGetValue(id, out var run)) throw new InvalidOperationException("The deployment is quarantined.");
                await Task.WhenAny(trial.Handshake.Task, run.Completion).WaitAsync(TimeSpan.FromSeconds(25), token).ConfigureAwait(false);
                if (!trial.Handshake.Task.IsCompletedSuccessfully || run.Completion.IsCompleted)
                    throw new AdapterConfigurationValidationException("The Worker rejected the candidate. The previous deployment was retained.");
                await _catalog.CommitDeploymentChangeAsync(change, token).ConfigureAwait(false);
                trial.Commit.TrySetResult();
                await Task.WhenAny(trial.Published.Task, run.Completion).ConfigureAwait(false);
            }
            catch
            {
                // Keep a late handshake gated until the failed candidate has exited.
                await DrainAsync(id).ConfigureAwait(false);
                _trials.TryRemove(id, out _);
                var retained = await _catalog.ReadAdapterTopologyAsync(_shutdown.Token).ConfigureAwait(false);
                var original = retained.Instances.SingleOrDefault(item => item.InstanceId == id);
                if (original is { Enabled: true }) await LaunchAsync(retained, original).ConfigureAwait(false);
                throw;
            }
            finally { _trials.TryRemove(id, out _); }
        }
        finally { _lifecycle.Release(); }
    }
}
