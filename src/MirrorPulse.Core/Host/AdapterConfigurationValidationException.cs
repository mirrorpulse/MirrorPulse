namespace MirrorPulse.Core.Host;

/// <summary>A validation failure with a message that only uses declared field keys.</summary>
public sealed class AdapterConfigurationValidationException : ArgumentException
{
    public const string ProtectedRenameMessage = "Rename an existing MirrorPulse folder with the protected root rename command.";
    public bool RequiresProtectedRename { get; private init; }

    internal static AdapterConfigurationValidationException ProtectedRename() =>
        new(ProtectedRenameMessage) { RequiresProtectedRename = true };

    internal AdapterConfigurationValidationException(string message) : base(message) { }
}
