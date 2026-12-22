using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

internal static class MirrorPulseTransferCliArguments
{
    internal static (Guid OperationId, Guid SourceMemberId, Guid TargetParentMemberId, string TargetName)
        ParsePlacement(IReadOnlyList<string> arguments)
    {
        if (arguments.Count != 4 || !Guid.TryParse(arguments[0], out Guid operation) || operation == Guid.Empty ||
            !Guid.TryParse(arguments[1], out Guid source) || source == Guid.Empty ||
            !Guid.TryParse(arguments[2], out Guid target) || target == Guid.Empty || string.IsNullOrWhiteSpace(arguments[3]) ||
            arguments[3].IndexOfAny(['/', '\\']) >= 0 || arguments[3] is "." or "..")
            throw new ArgumentException("Transfer prepare and move require operation, source member, target parent IDs and one direct child name.");
        return (operation, source, target, arguments[3]);
    }

    internal static Guid ParseId(IReadOnlyList<string> arguments, string kind)
    {
        if (arguments.Count != 1 || !Guid.TryParse(arguments[0], out Guid id) || id == Guid.Empty)
            throw new ArgumentException($"Transfer commands require one non-empty {kind} ID.");
        return id;
    }

    internal static string Format(MirrorPulseControlTransferStatus value, ProductText text) =>
        text.Format("Cli.TransferStatus", text.LeftToRight(value.Stage), text.LeftToRight(value.OperationId.ToString("D")),
            text.Get(value.Completed ? "Cli.True" : "Cli.False"), text.Get(value.JournalAcknowledged ? "Cli.True" : "Cli.False"),
            text.Get(value.RootsFenced ? "Cli.True" : "Cli.False")) +
        (value.PendingTargetBinding is { } pending ? " · " + text.Format("Cli.TransferTargetPending", text.LeftToRight(pending.BirthOperationId.ToString("D"))) : string.Empty);
}
