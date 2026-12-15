using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Control.Client;

public enum AdapterGroupSort { Name, Version, Maintenance }

/// <summary>Client-side ordering shared by the installed package page and command line.</summary>
public sealed record AdapterDeploymentGroup(string AdapterId, string Title,
    MirrorPulseControlInstallation[] Versions, MirrorPulseControlInstance[] Deployments)
{
    public bool NeedsAttention => Deployments.Any(item =>
        RequiresAttention(item.Deployment, item.HealthIssues));

    public static bool RequiresAttention(MirrorPulseDeploymentRuntime? deployment,
        IReadOnlyList<MirrorPulseAdapterHealthIssue>? issues) =>
        issues is { Count: > 0 } || deployment?.Reason == MirrorPulseDeploymentStateReason.ConfigurationRequired ||
        deployment?.EffectiveState is MirrorPulseDeploymentEffectiveState.Failed or MirrorPulseDeploymentEffectiveState.Quarantined;

    public static AdapterDeploymentGroup[] Read(MirrorPulseControlTopology topology, string? search, AdapterGroupSort sort)
    {
        string term = search?.Trim() ?? string.Empty;
        bool Match(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        var deployments = topology.Instances.ToLookup(item => item.AdapterId);
        var matchingRoots = topology.Roots.Where(root => Match(root.Label)).Select(root => root.InstanceId).ToHashSet();
        var groups = new List<AdapterDeploymentGroup>();
        foreach (var package in topology.Installations.GroupBy(item => item.AdapterId))
        {
            var versions = package.OrderByDescending(item => VersionKey(item.Version)).ThenBy(item => item.InstallId, StringComparer.Ordinal).ToArray();
            var form = versions[0].Form;
            string title = form?.Presentation?.Title ?? form?.Title ?? package.Key;
            bool entirePackage = Match(package.Key) || versions.Any(item => Match(item.Version) || Match(item.InstallId) ||
                Match(item.Form?.Presentation?.Title ?? item.Form?.Title ?? item.AdapterId));
            var instances = deployments[package.Key].Where(item => entirePackage || Match(item.DisplayName) ||
                Match(item.InstanceId) || matchingRoots.Contains(item.InstanceId)).OrderBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.InstanceId, StringComparer.Ordinal).ToArray();
            if (entirePackage || instances.Length != 0) groups.Add(new(package.Key, title, versions, instances));
        }
        return groups.OrderByDescending(group => sort == AdapterGroupSort.Maintenance && group.NeedsAttention)
            .ThenByDescending(group => sort == AdapterGroupSort.Version ? VersionKey(group.Versions[0].Version) : null)
            .ThenBy(group => group.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(group => group.AdapterId, StringComparer.Ordinal).ToArray();
    }

    private static AdapterPackageVersion? VersionKey(string version) =>
        AdapterPackageVersion.TryParse(version, out var key) ? key : null;
}
