using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Contracts;

/// <summary>Shared user-facing explanations for the Host's stable conflict reason codes.</summary>
public static class ConflictChoiceText
{
    private static readonly ProductText English = ProductText.Select("en-US", []);

    public static string DescribeSource(string source, ProductText text) => Label("Conflict.Source.", source, text);

    public static string DescribeKind(string reason, ProductText text) => Label("Conflict.Kind.", reason, text);

    public static string DescribeStatus(string status, ProductText text) =>
        text.Strings.GetValueOrDefault("Conflict.Status." + status)
        ?? ControlMessageText.DescribeOperationState(status, text);

    public static string DescribeStatus(MirrorPulseControlConflict row, ProductText text) =>
        row.Status == "executing" && row.Operation?.ErrorCode is "ConflictRecoveryPending" or "ConflictRootNotReady"
            ? ControlMessageText.DescribeOperationState("pending", text)
            : DescribeStatus(row.Status, text);

    public static string DescribeAction(string action, ProductText text) => Label("Conflict.Action.", action, text);

    public static string DescribeSide(string code, ProductText text) =>
        Enum.TryParse<MirrorPulseConflictPreservedSide>(code, ignoreCase: true, out var side) &&
        text.Strings.TryGetValue("Conflict.Side." + side, out var label) ? label : text.LeftToRight(code);

    // Only a current detail response can offer choices. Never infer a choice from a reason or a path.
    public static IEnumerable<string> AvailableActions(MirrorPulseControlConflict conflict)
    {
        if (!conflict.Enabled || conflict.Status != "Pending" || conflict.ActionBlockReason is not null ||
            string.IsNullOrWhiteSpace(conflict.Snapshot)) yield break;
        foreach (string action in (conflict.Actions ?? []).Distinct(StringComparer.Ordinal))
        {
            if (conflict.BlockedActions?.ContainsKey(action) == true) continue;
            if (action is "Retry" or "DeleteLocal" or "DeleteRemote")
            {
                if (conflict.Source == "Upload") yield return action;
            }
            else if (action is "KeepLocal" or "KeepRemote" or "KeepBoth") yield return action;
        }
    }

    public static string Revisions(MirrorPulseControlConflict row, ProductText text)
    {
        string unknown = text.Get("Conflict.UnknownRevision");
        return text.Format("Conflict.LocalRevision", row.LocalRevision is { } local ? text.LeftToRight(local) : unknown) + "\n" +
            text.Format("Conflict.RemoteRevision", row.RemoteRevision is { } remote ? text.LeftToRight(remote) : unknown);
    }

    public static string? UploadConsequence(string action, ProductText text) => action switch
    {
        "DeleteLocal" => text.Get("Conflict.ConfirmDeleteLocal"),
        "DeleteRemote" => text.Get("Conflict.ConfirmDeleteRemote"),
        "Retry" => text.Get("Conflict.ConfirmRetry"),
        _ => null,
    };

    public static IEnumerable<string> DescribeUploadChoices(MirrorPulseControlConflict conflict, ProductText text)
    {
        foreach (string action in AvailableActions(conflict))
        {
            if (UploadConsequence(action, text) is { } consequence)
                yield return $"{text.LeftToRight(action)} · {DescribeAction(action, text)} — {consequence}";
        }
    }

    private static string Label(string prefix, string code, ProductText text) =>
        text.Strings.GetValueOrDefault(prefix + code) ?? text.LeftToRight(code);

    public static string Explain(string reason, ProductText? text = null)
    {
        string key = "ConflictReason." + reason;
        text ??= English;
        return text.Strings.ContainsKey(key) || English.Strings.ContainsKey(key) ? text.Get(key) : reason;
    }

    public static IEnumerable<string> DescribeUnavailable(MirrorPulseControlConflict conflict, ProductText? text = null)
    {
        text ??= English;
        if (conflict.BlockedActions is { Count: > 0 } blocked)
        {
            if (conflict.ActionBlockReason is "ConflictHistoryReadOnly" or "ConflictNoLongerPending" &&
                blocked.Values.All(reason => reason == conflict.ActionBlockReason))
            {
                yield return Explain(conflict.ActionBlockReason, text);
                yield break;
            }
            foreach (var group in blocked.GroupBy(item => item.Value, StringComparer.Ordinal))
                yield return text.Format("Conflict.UnavailableActions",
                    string.Join(", ", group.Select(item => DescribeAction(item.Key, text))), Explain(group.Key, text));
        }
        else if (conflict.ActionBlockReason is { } reason)
            yield return Explain(reason, text);
    }
}
