using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Contracts;

/// <summary>Shared user-facing explanations for the Host's stable conflict reason codes.</summary>
public static class ConflictChoiceText
{
    private static readonly ProductText English = ProductText.Select("en-US", []);

    public static string DescribeSource(string source, ProductText text) => Label("Conflict.Source.", source, text);

    public static string DescribeKind(string reason, ProductText text) => Label("Conflict.Kind.", reason, text);

    public static string DescribeStatus(string status, ProductText text) => Label("Conflict.Status.", status, text);

    public static string DescribeAction(string action, ProductText text) => Label("Conflict.Action.", action, text);

    public static string? UploadConsequence(string action, ProductText text) => action switch
    {
        "DeleteLocal" => text.Get("Conflict.ConfirmDeleteLocal"),
        "DeleteRemote" => text.Get("Conflict.ConfirmDeleteRemote"),
        "Retry" => text.Get("Conflict.ConfirmRetry"),
        _ => null,
    };

    public static IEnumerable<string> DescribeUploadChoices(MirrorPulseControlConflict conflict, ProductText text)
    {
        foreach (string action in conflict.Actions ?? [])
        {
            if (conflict.BlockedActions?.ContainsKey(action) == true) continue;
            if (UploadConsequence(action, text) is { } consequence)
                yield return $"{text.LeftToRight(action)} · {DescribeAction(action, text)} — {consequence}";
        }
    }

    private static string Label(string prefix, string code, ProductText text) =>
        text.Strings.GetValueOrDefault(prefix + code) ?? text.LeftToRight(code);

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
