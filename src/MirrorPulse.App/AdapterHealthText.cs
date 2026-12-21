using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

internal static class AdapterHealthText
{
    public static string Describe(MirrorPulseAdapterHealthIssue issue)
    {
        string reason = ControlMessageText.DescribeAdapterHealth(issue.Reason, AppLanguage.Text);
        string? field = issue.FieldLabel ?? (issue.FieldKey is { } machineKey ? AppLanguage.Text.LeftToRight(machineKey) : null);
        return field is null ? reason : $"{field} · {reason}";
    }
}
