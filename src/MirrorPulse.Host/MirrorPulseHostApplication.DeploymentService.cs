using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Host;

public sealed partial class MirrorPulseHostApplication
{
    private sealed class DeploymentService(MirrorPulseHostApplication owner)
    {
        internal void Register(MirrorPulseControlDispatcher dispatcher, MirrorPulseAdapterInstanceProvisioner provisioner)
        {
            dispatcher.Register<InstanceRemoveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRemove,
                async (arguments, token) =>
                {
                    if (arguments.Confirmed == arguments.Preview) throw new ArgumentException("Choose preview or confirmed removal.");
                    var id = InstanceId.Parse(arguments.InstanceId);
                    var install = InstallId.Parse(arguments.InstallId);
                    await owner._deploymentChanges.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        await owner._session.RemoveDeploymentAsync(id, async current =>
                        {
                            if (arguments.Preview)
                                await owner._catalog.PreviewDeploymentRemovalAsync(id, install, arguments.Revision, current).ConfigureAwait(false);
                            else
                                owner._topology = await provisioner.RemoveAsync(id, install, arguments.Revision, current).ConfigureAwait(false);
                        }, token).ConfigureAwait(false);
                    }
                    finally { owner._deploymentChanges.Release(); }
                    return await owner.ReadStatusAsync(token).ConfigureAwait(false);
                });
            dispatcher.Register<InstanceIdArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRetry,
                async (arguments, token) =>
                {
                    await owner._deploymentChanges.WaitAsync(token).ConfigureAwait(false);
                    try { await owner._workers.StartInstanceAsync(InstanceId.Parse(arguments.InstanceId), retry: true, token).ConfigureAwait(false); }
                    finally { owner._deploymentChanges.Release(); }
                    return await owner.ReadStatusAsync(token).ConfigureAwait(false);
                });
        }

        internal async Task<MirrorPulseAppStatusResponse> CreateInstanceAsync(
            AdapterAuthorizationCoordinator authorization,
            MirrorPulseCreateInstanceRequest request,
            CancellationToken cancellationToken)
        {
            AdapterInstance instance;
            await owner._deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (request.FirstDeploymentOnly &&
                    (await owner._catalog.ReadAdapterTopologyAsync(cancellationToken).ConfigureAwait(false)).Instances.Count != 0)
                    throw new FirstDeploymentAlreadyExistsException();

                instance = await authorization.CreateAsync(request, request.AuthorizationIds, cancellationToken).ConfigureAwait(false);
                owner._topology = await owner._catalog.ReadAdapterTopologyAsync(owner._shutdown.Token).ConfigureAwait(false);
                await ApplyDeploymentLifecycleAsync(instance.InstanceId, instance.Enabled).ConfigureAwait(false);
            }
            finally { owner._deploymentChanges.Release(); }
            return (await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false)) with
            {
                CreatedInstanceId = instance.InstanceId.ToString(),
            };
        }

        internal async Task<MirrorPulseAppStatusResponse> ConfigureInstanceAsync(
            AdapterAuthorizationCoordinator authorization,
            InstanceId instanceId,
            InstanceConfigureArguments arguments,
            CancellationToken cancellationToken)
        {
            await owner._deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await authorization.ConfigureWithInputAsync(instanceId, arguments.DisplayName,
                    arguments.Configuration, arguments.RootLabels, arguments.Secret, arguments.RemoveCredential,
                    arguments.SecretFields, arguments.ExpectedConfigurationRevision, arguments.AuthorizationIds, arguments.InputReference, cancellationToken).ConfigureAwait(false);
            }
            finally { owner._deploymentChanges.Release(); }
            return await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        internal async Task<MirrorPulseAppStatusResponse> SetInstanceEnabledAsync(
            InstanceId instanceId,
            bool enabled,
            CancellationToken cancellationToken)
        {
            await owner._deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = await owner._catalog.ReadAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
                var existing = current.Instances.SingleOrDefault(item => item.InstanceId == instanceId)
                    ?? throw new FileNotFoundException("The deployment does not exist.");
                if (existing.Enabled != enabled || (enabled && !owner._workers.IsConnected(instanceId) &&
                    !owner._workers.IsQuarantined(instanceId) && current.Roots.Any(root => root.InstanceId == instanceId &&
                        root.State == RootRegistrationState.Active && !owner._namespaceWork.IsAdmitted(root.RootId))))
                {
                    owner._topology = await owner._catalog.SetInstanceEnabledAsync(instanceId, enabled, cancellationToken).ConfigureAwait(false);
                    // Finish a committed change even when the requesting client disconnects.
                    await ApplyDeploymentLifecycleAsync(instanceId, enabled).ConfigureAwait(false);
                }
            }
            finally { owner._deploymentChanges.Release(); }
            return await owner.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task ApplyDeploymentLifecycleAsync(InstanceId instanceId, bool enabled)
        {
            var token = owner._shutdown.Token;
            owner._remotePoller.SetEnabled(instanceId, false);
            var stage = "StopWorker";
            try
            {
                if (!enabled) await owner._workers.StopInstanceAsync(instanceId, token).ConfigureAwait(false);
                stage = "RefreshRoot";
                foreach (var root in owner._topology.Roots.Where(item => item.InstanceId == instanceId &&
                    item.State is RootRegistrationState.Active or RootRegistrationState.Disabled))
                    await owner._session.RefreshDeploymentRootAsync(root, token).ConfigureAwait(false);
                if (!enabled) return;
                stage = "StartWorker";
                await owner._workers.StartInstanceAsync(instanceId, retry: false, token).ConfigureAwait(false);
                stage = "DrainJournal";
                try { await owner._session.WaitForReconnectJournalAsync(instanceId, token).ConfigureAwait(false); }
                finally { if (!token.IsCancellationRequested) owner._remotePoller.SetEnabled(instanceId, true); }
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                try
                {
                    using var log = new LocalRollingLogWriter(Path.Combine(owner._paths.DataRootPath, "logs", "deployments"));
                    await log.WriteAsync(new LogEntry(LogLevel.Error, "host", "DeploymentTransitionFailed", DateTimeOffset.UtcNow,
                        [new("instanceId", instanceId.Value.ToString("D")), new("deploymentStage", stage),
                            new("deploymentCheck", FailedCheck(error)), new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(error)),
                            new("deploymentSite", ProductSite(error))]),
                        token).ConfigureAwait(false);
                }
                catch (Exception logError) when (logError is not OutOfMemoryException)
                {
                    // The committed lifecycle operation retains its original failure.
                }
                if (enabled && stage == "RefreshRoot" && error is InvalidDataException)
                    throw new DeploymentResumeException(error);
                throw;
            }
        }

        // Only report a method definition and IL offset in our own binaries. No paths,
        // method arguments, exception text, third-party symbols or stack strings.
        private static string ProductSite(Exception error)
        {
            foreach (var frame in new System.Diagnostics.StackTrace(error, false).GetFrames())
            {
                var method = frame.GetMethod();
                if (method is null) continue;
                var assembly = method.Module.Assembly;
                string? module = assembly == typeof(MirrorPulseProductCatalog).Assembly ? "Core" :
                    assembly == typeof(CloudFiles.CfSharp.MirrorPulseCloudHostSession).Assembly ? "CloudFiles" :
                    assembly == typeof(DeploymentService).Assembly ? "Host" : null;
                if (module is not null)
                    return FormattableString.Invariant($"{module}:{method.MetadataToken:X8}:{frame.GetILOffset():X8}");
            }
            return "Unknown";
        }

        private static string FailedCheck(Exception error) => error.Message switch
        {
            "Native member registration requires the original object and its exact current protected location and descriptor." => "MemberBinding",
            "The current audit lost its live protected sync-root and ancestor guard." or
            "The deployment lost its live sync-root anchor." => "Anchor",
            "The current graph does not match the complete configured root layout." or
            "The actual first-level roots differ from the current graph." => "RootLayout",
            "The complete actual local inventory differs from its current protected membership." or
            "The actual current tree lost a registered member." => "Inventory",
            "A known registered identity requires an actual placeholder." => "Placeholder",
            "The native public identity disagrees with the member's retained current identity." => "PublicIdentity",
            "The current audit requires the actual committed direct parent." => "Parent",
            "A selected root has no unique registered first-level member." or
            "The complete name index differs from the live inventory." => "Catalog",
            _ when error is ArgumentException { ParamName: "requestedDacl" } => "Descriptor",
            _ when error is ArgumentException => "Argument",
            _ => "Other"
        };
    }
}
