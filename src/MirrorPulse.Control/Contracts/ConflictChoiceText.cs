using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Contracts;

/// <summary>Shared user-facing explanations for the Host's stable conflict reason codes.</summary>
public static class ConflictChoiceText
{
    private static readonly ProductText English = ProductText.Select("en-US", []);

    public static string Explain(string reason, ProductText? text = null)
    {
        string key = "ConflictReason." + reason;
        return (text ?? English).Strings.TryGetValue(key, out var description) ? description :
            English.Strings.GetValueOrDefault(key, reason);
    }

    public static IEnumerable<string> DescribeUnavailable(MirrorPulseControlConflict conflict, ProductText? text = null)
    {
        text ??= English;
        if (conflict.BlockedActions is { Count: > 0 } blocked)
        {
            foreach (var group in blocked.GroupBy(item => item.Value, StringComparer.Ordinal))
                yield return text.Format("Conflict.UnavailableActions",
                    string.Join(", ", group.Select(item => text.LeftToRight(item.Key))), Explain(group.Key, text));
        }
        else if (conflict.ActionBlockReason is { } reason)
            yield return Explain(reason, text);
    }
}
