using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private sealed class SettingsService(MirrorPulseHostApplication owner)
    {
        internal async Task<MirrorPulseControlSettings> UpdateSettingsAsync(
            MirrorPulseSettingsUpdateArguments update,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(update);
            await owner._settingsChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (update.Remount || update.RemovalDigest is not null || update.ReleaseOnline)
                {
                    if (update == new MirrorPulseSettingsUpdateArguments(Confirmed: true, Remount: true))
                        return await ChangeRegistrationAsync(null, false, cancellationToken).ConfigureAwait(false);
                    if (update.RemovalDigest is { Length: 64 } digest && digest.All(char.IsAsciiHexDigitUpper) &&
                        update == new MirrorPulseSettingsUpdateArguments(Confirmed: true, RemovalDigest: digest, ReleaseOnline: update.ReleaseOnline))
                        return await ChangeRegistrationAsync(digest, update.ReleaseOnline, cancellationToken).ConfigureAwait(false);
                    throw new ArgumentException("Confirm one registration change with its current preview.", nameof(update));
                }
                if (owner._session.IsRegistrationSuspended)
                {
                    if (update != new MirrorPulseSettingsUpdateArguments(PreviewRemoval: true))
                        throw new InvalidOperationException("Remount this edition before changing settings.");
                    var settings = await owner.ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
                    var review = await owner._session.ReviewDetachedAsync(cancellationToken).ConfigureAwait(false);
                    return settings with { DetachedReview = review };
                }
                if (update.PreviewRemoval)
                {
                    if (update != new MirrorPulseSettingsUpdateArguments(PreviewRemoval: true))
                        throw new ArgumentException("Request a removal preview separately.", nameof(update));
                    var settings = await owner.ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
                    var counts = await owner._session.PreviewRemovalAsync(cancellationToken).ConfigureAwait(false);
                    return settings with
                    {
                        RemovalPreview = new(counts.Resident, counts.OnlineOnly, counts.Partial, counts.Unknown,
                            counts.Unsynced, counts.Unknown == 0 ? counts.HydrationUpperBoundBytes : null, counts.InventorySha256,
                            counts.Unknown == 0 ? counts.ReleaseHydrationUpperBoundBytes : null),
                    };
                }
                if (update.ResetPreferences || update.UnregisterEmptyRoot || update.Confirmed)
                {
                    if (update == new MirrorPulseSettingsUpdateArguments(ResetPreferences: true, Confirmed: true))
                        return await SaveLocalSettingsAsync(new(Locale: "en-US", Theme: "System"), cancellationToken).ConfigureAwait(false);
                    if (update == new MirrorPulseSettingsUpdateArguments(UnregisterEmptyRoot: true, Confirmed: true))
                        return await UnregisterEmptyRootAsync(cancellationToken).ConfigureAwait(false);
                    throw new ArgumentException("Confirm a single maintenance action separately.", nameof(update));
                }

                if (update.StartWithWindows.HasValue)
                {
                    if (update != new MirrorPulseSettingsUpdateArguments(StartWithWindows: update.StartWithWindows))
                        throw new ArgumentException("Change the Windows startup task separately from local settings.", nameof(update));
                    var state = await EditionStartup.ReadAsync(update.StartWithWindows).ConfigureAwait(false);
                    return owner.ToControlSettings(owner._configuration, state);
                }

                return await SaveLocalSettingsAsync(update, cancellationToken).ConfigureAwait(false);
            }
            finally { owner._settingsChanges.Release(); }
        }

        private async Task<MirrorPulseControlSettings> ChangeRegistrationAsync(string? digest, bool releaseOnline, CancellationToken token)
        {
            await owner._deploymentChanges.WaitAsync(token).ConfigureAwait(false);
            var stage = RegistrationStage.CheckStatus;
            try
            {
                owner._hostLease.EnsureHeld();
                bool restore = digest is null;
                if (owner._session.IsRegistrationSuspended != restore ||
                    (restore ? owner._state != MirrorPulseLifecycleState.Degraded : !owner.IsRunning))
                    throw new InvalidOperationException("The registration state changed.");
                var settings = await owner.ReadSettingsAsync(token).ConfigureAwait(false);
                if (!restore)
                {
                    var status = await owner.ReadStatusAsync(token).ConfigureAwait(false);
                    if (status.PendingUploads != 0 || status.PendingRemoteConflicts != 0 || status.PendingUploadConflicts != 0 ||
                        status.BackgroundFailures is not null || await owner._catalog.HasDisconnectBlockerAsync(token).ConfigureAwait(false))
                        throw new InvalidOperationException("Resolve pending work before disconnecting this edition.");
                    stage = RegistrationStage.Preview;
                    // Disabled sources cannot prove remote copies. Reject before entering
                    // Stopping so a failed confirmation cannot terminate other sessions.
                    if (owner._topology.Roots.Count == 0 || owner._topology.Instances.Any(instance => !instance.Enabled))
                        throw new InvalidOperationException("Enable all deployments or disconnect the empty root separately.");
                    var preview = await owner._session.PreviewRemovalAsync(token).ConfigureAwait(false);
                    if (preview.InventorySha256 != digest || preview.Unknown != 0 || preview.Unsynced != 0)
                        throw new InvalidOperationException("Inspect this edition again and resolve pending changes.");
                }
                token.ThrowIfCancellationRequested();
                owner._state = MirrorPulseLifecycleState.Stopping;
                try
                {
                    if (restore)
                    {
                        stage = RegistrationStage.StartWorkers;
                        await owner._workers.StartAsync(owner._topology).ConfigureAwait(false);
                        await owner._workers.WaitForMaintenanceConnectionsAsync(owner._topology, token).ConfigureAwait(false);
                        await owner._session.RestoreVerifiedRootAsync(current => stage = current, token).ConfigureAwait(false);
                    }
                    else
                        await owner._session.DisconnectVerifiedRootAsync(Guid.NewGuid(), digest!, releaseOnline, current => stage = current, token).ConfigureAwait(false);
                    return settings with { UnregisteredHostProcessId = Environment.ProcessId, RemovalState = restore ? null : "Disconnected" };
                }
                finally { _ = owner._lifecycleService.CancelAfterResponseAsync(); }
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                throw new RegistrationMaintenanceException(stage, error);
            }
            finally { owner._deploymentChanges.Release(); }
        }

        private async Task<MirrorPulseControlSettings> UnregisterEmptyRootAsync(CancellationToken token)
        {
            await owner._deploymentChanges.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var settings = await owner.ReadSettingsAsync(token).ConfigureAwait(false);
                var topology = await owner._catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
                var status = await owner.ReadStatusAsync(token).ConfigureAwait(false);
                if (!owner.IsRunning || settings.StartupState == "Unavailable" || settings.StartWithWindows ||
                    // Retired labels remain reserved in the catalog. Physical emptiness
                    // and ownership are checked both before and after callback drainage.
                    topology.Instances.Count != 0 || topology.Roots.Any(root => !root.IsRetired) ||
                    status.PendingUploads != 0 || status.PendingRemoteConflicts != 0 ||
                    status.PendingUploadConflicts != 0 || status.BlockedOperationCount != 0 || status.BackgroundFailures is not null)
                    throw new InvalidOperationException("Disable sign-in startup and clear deployments and pending work before disconnecting an empty edition.");

                owner._hostLease.EnsureHeld();
                owner._session.RequireEmptyOwnedRoot();
                token.ThrowIfCancellationRequested();
                owner._state = MirrorPulseLifecycleState.Stopping;
                try
                {
                    await owner._session.DisconnectEmptyRootAsync().ConfigureAwait(false);
                    return settings with { UnregisteredHostProcessId = Environment.ProcessId };
                }
                finally { _ = owner._lifecycleService.CancelAfterResponseAsync(); }
            }
            finally { owner._deploymentChanges.Release(); }
        }

        private async Task<MirrorPulseControlSettings> SaveLocalSettingsAsync(
            MirrorPulseSettingsUpdateArguments update, CancellationToken cancellationToken)
        {
            string locale = update.Locale ?? owner._configuration.Locale;
            if (!LocaleCode.TryParse(locale, out LocaleCode parsedLocale))
            {
                throw new ArgumentException("The locale is invalid.", nameof(update));
            }

            if (update.EnabledInstallations is not null || update.SyncRootDisplayName is not null || update.DeveloperMode.HasValue)
                throw new ArgumentException("Use deployment commands for startup and root names. Package trust is managed by the edition.", nameof(update));

            var next = new MirrorPulseConfiguration(
                MirrorPulseConfiguration.CurrentSchemaVersion,
                parsedLocale.Value,
                owner._configuration.DeveloperMode,
                false,
                owner._configuration.EnabledInstallations,
                owner._configuration.SyncRootDisplayName,
                update.Theme ?? owner._configuration.Theme);
            await owner._configurationStore.SaveAsync(next, cancellationToken).ConfigureAwait(false);
            owner._configuration = next;
            return await owner.ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
