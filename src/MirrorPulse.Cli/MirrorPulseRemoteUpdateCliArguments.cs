using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

internal static class MirrorPulseRemoteUpdateCliArguments
{
    internal static Guid ParseId(IReadOnlyList<string> arguments, string kind)
    {
        if (arguments.Count != 1 || !Guid.TryParse(arguments[0], out Guid id) || id == Guid.Empty)
            throw new ArgumentException($"Remote update commands require one non-empty {kind} ID.");
        return id;
    }

    internal static string Format(MirrorPulseControlRemoteUpdateStatus value, ProductText text) =>
        text.Format("Cli.RemoteUpdateStatus", text.LeftToRight(value.Stage), text.LeftToRight(value.OperationId.ToString("D")),
            value.Outcome is { } outcome ? text.LeftToRight(outcome) : text.Get("Cli.Unknown"),
            value.EvidenceSource is { } evidence ? text.LeftToRight(evidence) : text.Get("Cli.Unavailable"));
}
