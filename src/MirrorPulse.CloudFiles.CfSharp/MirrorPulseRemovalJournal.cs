using System.Text.Json;
using System.Text.Json.Serialization;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.CloudFiles.CfSharp;

internal enum RemovalPhase { Disconnecting = 1, Disconnected, Reconnecting, Connected }

internal sealed record RemovalCheckpoint(int Version, Guid OperationId, string RegistrationId, string Root,
    Guid ProviderId, string InventorySha256, RemovalPhase Phase);

/// <summary>One atomic checkpoint per edition. The session owns the root lease for every transition.</summary>
internal sealed class MirrorPulseRemovalJournal(MirrorPulseStoragePaths paths, MirrorPulseShellRegistrationProfile profile)
{
    private readonly string _file = Path.Combine(paths.DataRootPath, "state", "placeholder-removal.json");
    private static readonly JsonSerializerOptions Options = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    internal RemovalCheckpoint? Read()
    {
        try
        {
            using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is 0 or > 65536) throw new InvalidDataException("Invalid removal checkpoint size.");
            var checkpoint = JsonSerializer.Deserialize<RemovalCheckpoint>(stream, Options)
                ?? throw new InvalidDataException("Missing removal checkpoint.");
            Validate(checkpoint);
            return checkpoint;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new InvalidDataException("The removal checkpoint requires recovery.", error); }
    }

    internal RemovalCheckpoint Begin(Guid operationId, string inventorySha256)
    {
        var next = new RemovalCheckpoint(1, operationId, profile.RegistrationId, paths.SyncRootPath,
            profile.ProviderId, inventorySha256, RemovalPhase.Disconnecting);
        Validate(next);
        var previous = Read();
        if (previous == next) return previous;
        if (previous is not null && (previous.OperationId == operationId || previous.Phase != RemovalPhase.Connected))
            throw new InvalidOperationException("Another removal checkpoint requires recovery.");
        return Publish(next);
    }

    internal RemovalCheckpoint Advance(RemovalCheckpoint expected, RemovalPhase phase)
    {
        Validate(expected);
        if ((expected.Phase, phase) is not ((RemovalPhase.Disconnecting, RemovalPhase.Disconnected) or
            (RemovalPhase.Disconnected, RemovalPhase.Reconnecting) or (RemovalPhase.Reconnecting, RemovalPhase.Connected)))
            throw new InvalidOperationException("The removal checkpoint cannot skip a verification boundary.");
        var next = expected with { Phase = phase };
        var current = Read();
        if (current == next) return next;
        if (current != expected) throw new InvalidOperationException("The confirmed inventory or operation changed.");
        return Publish(next);
    }

    private void Validate(RemovalCheckpoint value)
    {
        if (value.Version != 1 || value.OperationId == Guid.Empty || !Enum.IsDefined(value.Phase) ||
            value.RegistrationId != profile.RegistrationId || value.ProviderId != profile.ProviderId ||
            value.Root != paths.SyncRootPath || value.InventorySha256 is not { Length: 64 } ||
            !value.InventorySha256.All(ch => char.IsAsciiHexDigitUpper(ch)))
            throw new InvalidDataException("The removal checkpoint is incompatible with this edition.");
    }

    private RemovalCheckpoint Publish(RemovalCheckpoint next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, next, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, _file, overwrite: true);
        if (Read() != next) throw new IOException("The removal checkpoint could not be verified.");
        return next;
    }
}
