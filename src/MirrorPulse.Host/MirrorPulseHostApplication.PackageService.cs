using MirrorPulse.Adapter.Sdk;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private sealed class PackageService(MirrorPulseHostApplication owner)
    {
        internal void Register(MirrorPulseControlDispatcher dispatcher)
        {
            dispatcher.Register<AdapterReviewArguments, AdapterPackageReview>(MirrorPulseControlCommands.AdapterReview,
                (args, token) => new(owner._catalog.ReviewAdapterAsync(RequirePackage(args.PackagePath),
                    GetAdapterRuntimeIdentifier(), args.PublicKeyPem, token)));
            dispatcher.Register<ControlEmptyArguments, IReadOnlyList<AdapterPublisher>>(MirrorPulseControlCommands.AdapterPublisherList,
                (_, _) => new(owner._catalog.ListAdapterPublishers()));
            dispatcher.Register<AdapterPublisherTrustArguments, AdapterPublisher>(MirrorPulseControlCommands.AdapterPublisherTrust,
                async (args, token) =>
                {
                    ArgumentNullException.ThrowIfNull(args.Confirmed);
                    ArgumentNullException.ThrowIfNull(args.Confirmed.Identity);
                    ArgumentException.ThrowIfNullOrWhiteSpace(args.PublicKeyPem);
                    await owner._catalog.TrustAdapterPublisherAsync(RequirePackage(args.PackagePath), GetAdapterRuntimeIdentifier(),
                        args.PublicKeyPem, args.Confirmed, args.IndependentKeySha256, token).ConfigureAwait(false);
                    return args.Confirmed.Identity;
                });
            dispatcher.Register<AdapterPublisherRevokeArguments, AdapterPublisherRevokeArguments>(MirrorPulseControlCommands.AdapterPublisherRevoke,
                async (args, token) =>
                {
                    await owner._catalog.RevokeAdapterPublisherAsync(args.AdapterId, args.KeySha256, token).ConfigureAwait(false);
                    return args;
                });
            var updates = new AdapterUpdateCoordinator(owner._catalog, owner._workers, owner._paths.DataRootPath, GetAdapterRuntimeIdentifier());
            dispatcher.Register<InstanceIdArguments, AdapterUpdateCheck>(MirrorPulseControlCommands.InstanceCheckUpdate,
                (arguments, token) => new(updates.CheckAsync(InstanceId.Parse(arguments.InstanceId), token)));
            dispatcher.Register<InstanceInstallUpdateArguments, AdapterUpdateInstallation>(MirrorPulseControlCommands.InstanceInstallUpdate,
                (arguments, token) => new(updates.InstallAsync(arguments.OfferId, token)));
        }

        private static string RequirePackage(string path)
        {
            if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".mpadapter", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select an Adapter package.", nameof(path));
            return Path.GetFullPath(path);
        }

        internal Task<MirrorPulseAppStatusResponse> InstallAdapterAsync(string packagePath, CancellationToken token) =>
            InstallAdapterAsync(packagePath, null, token);

        internal async Task<MirrorPulseAppStatusResponse> InstallAdapterAsync(
            string packagePath,
            string? expectedDigest,
            CancellationToken cancellationToken)
        {
            string source = Path.GetFullPath(packagePath.Trim());
            if (!string.Equals(Path.GetExtension(source), ".mpadapter", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("The Host install command accepts only .mpadapter files.", nameof(packagePath));
            }

            string signaturePath = source + ".signature.json";
            string installationRoot = Path.Combine(owner._paths.DataRootPath, "adapters", "installed");
            InstalledAdapter installed = await owner._catalog.InstallSignedAdapterAsync(
                source, signaturePath, installationRoot, GetAdapterRuntimeIdentifier(), (Guid?)null, null, cancellationToken, expectedDigest)
                .ConfigureAwait(false);
            return (await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false)) with
            {
                InstalledAdapterId = installed.InstallId.ToString(),
            };
        }

        internal async Task<MirrorPulseAppStatusResponse> RemoveAdapterAsync(
            AdapterRemoveArguments arguments,
            CancellationToken cancellationToken)
        {
            MirrorPulseAdapterTopology topology = await owner._catalog.ReadAdapterTopologyAsync(cancellationToken)
                .ConfigureAwait(false);
            InstallId installId;
            if (arguments.InstallId is not null)
            {
                installId = InstallId.Parse(arguments.InstallId);
            }
            else if (InstallId.TryParse(arguments.AdapterId, out InstallId direct))
            {
                installId = direct;
            }
            else if (AdapterId.TryParse(arguments.AdapterId, out AdapterId adapterId))
            {
                InstalledAdapter[] matches = topology.Installations.Where(item => item.AdapterId == adapterId).ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException("Specify --install-id when an Adapter has multiple installations.");
                installId = matches[0].InstallId;
            }
            else
            {
                throw new ArgumentException("The Adapter or installation ID is invalid.", nameof(arguments));
            }

            await owner._deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (arguments.Purge)
                    throw new ArgumentException("Package removal cannot purge deployment data.", nameof(arguments));
                var selected = topology.Installations.SingleOrDefault(item => item.InstallId == installId)
                    ?? throw new FileNotFoundException("The selected installation is not registered.");
                if (arguments.InstallId is not null &&
                    (!AdapterId.TryParse(arguments.AdapterId, out var requested) || requested != selected.AdapterId))
                    throw new ArgumentException("The installation belongs to another Adapter.", nameof(arguments));
                if (owner._workers.IsInstallationInUse(installId))
                    throw new InvalidOperationException("Stop the Worker using this version before removing it.");

                await owner._catalog.RemoveInstallationAsync(installId, cancellationToken).ConfigureAwait(false);
                owner._topology = await owner._catalog.ReadAdapterTopologyAsync(CancellationToken.None).ConfigureAwait(false);
                int pending = await owner._catalog.RecoverInstallationCleanupAsync(
                    Path.Combine(owner._paths.DataRootPath, "adapters", "installed"), installId, CancellationToken.None).ConfigureAwait(false);
                if (pending != 0)
                    throw new IOException("The installation was removed. Locked files will be cleaned at the next Host startup.");
            }
            finally { owner._deploymentChanges.Release(); }
            return await owner.ReadStatusAsync(CancellationToken.None).ConfigureAwait(false);
        }

        internal async Task<MirrorPulseAppStatusResponse> SelectInstallationAsync(
            InstanceId instanceId,
            InstallId installId,
            CancellationToken cancellationToken)
        {
            await owner._deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { await owner._workers.SelectInstallationAsync(instanceId, installId, cancellationToken).ConfigureAwait(false); }
            finally { owner._deploymentChanges.Release(); }
            return await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
