using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

internal static class AdapterHealthText
{
    public static string Describe(MirrorPulseAdapterHealthIssue issue)
    {
        string key = issue.Reason switch
        {
            AdapterHealthReason.MissingConfiguration => "Health.MissingConfiguration",
            AdapterHealthReason.InvalidConfiguration => "Health.InvalidConfiguration",
            AdapterHealthReason.MissingCredential => "Health.MissingCredential",
            AdapterHealthReason.ExpiredCredential => "Health.ExpiredCredential",
            AdapterHealthReason.SourceUnavailable => "Health.SourceUnavailable",
            _ => "Health.WorkerFailure",
        };
        string reason = AppLanguage.Get(key);
        string? field = issue.FieldLabel ?? (issue.FieldKey is { } machineKey ? AppLanguage.Text.LeftToRight(machineKey) : null);
        return field is null ? reason : $"{field} · {reason}";
    }
}
