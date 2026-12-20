using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.CloudFiles.CfSharp;

internal enum RemovalPhase { Disconnecting = 1, Disconnected, Reconnecting, Connected }

internal sealed record RemovalCheckpoint(int Version, Guid OperationId, string RegistrationId, string Root,
    Guid ProviderId, string InventorySha256, string DetachedSha256, string PlanSha256, RemovalPhase Phase);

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

    internal RemovalCheckpoint Begin(Guid operationId, string inventorySha256, RemovalPlan plan)
    {
        var tree = plan.ExpectedTree();
        string digest = Digest(plan);
        var next = new RemovalCheckpoint(plan.Members.Any(row => row.Released) ? 4 : 3, operationId, profile.RegistrationId, paths.SyncRootPath,
            profile.ProviderId, inventorySha256, Fingerprint(tree), digest, RemovalPhase.Disconnecting);
        Validate(next);
        var previous = Read();
        if (previous == next)
        {
            _ = ReadPlan(previous);
            return previous;
        }
        if (previous is not null && (previous.OperationId == operationId || previous.Phase != RemovalPhase.Connected))
            throw new InvalidOperationException("Another removal checkpoint requires recovery.");
        string file = PlanFile(next);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, plan, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, file, overwrite: true);
        _ = ReadPlan(next);
        return Publish(next);
    }

    private string PlanFile(RemovalCheckpoint checkpoint) => _file + "." + checkpoint.OperationId.ToString("N") + ".plan";

    private static string Digest(RemovalPlan plan) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, Options)));

    internal RemovalPlan ReadPlan(RemovalCheckpoint checkpoint)
    {
        Validate(checkpoint);
        using var file = new FileStream(PlanFile(checkpoint), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 268435456 || Convert.ToHexString(SHA256.HashData(file)) != checkpoint.PlanSha256)
            throw new InvalidDataException("The original removal plan is missing or changed.");
        file.Position = 0;
        var plan = JsonSerializer.Deserialize<RemovalPlan>(file, Options)
            ?? throw new InvalidDataException("Missing removal plan.");
        if (Digest(plan) != checkpoint.PlanSha256 || Fingerprint(plan.ExpectedTree()) != checkpoint.DetachedSha256 ||
            plan.Members.Any(row => row.Released) != (checkpoint.Version == 4))
            throw new InvalidDataException("The retained identities disagree with the confirmed removal.");
        return plan;
    }

    internal static string Fingerprint(IReadOnlyList<DetachedMember> tree)
    {
        if (tree.Count == 0 || !tree[0].IsDirectory || tree[0].RelativePath != string.Empty)
            throw new InvalidDataException("Missing expected detached root.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("MirrorPulse ordinary tree v1"u8);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in tree.OrderBy(row => row.RelativePath, StringComparer.Ordinal))
        {
            if (entry.FileId == Guid.Empty || entry.Volume != tree[0].Volume || !names.Add(entry.RelativePath) ||
                (entry.IsDirectory ? entry.Sha256 is not null : !IsDigest(entry.Sha256)))
                throw new InvalidDataException("Invalid detached membership evidence.");
            hash.AppendData(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    // A crash may leave the original registration intact. Only an explicit
    // remount can resume it, still suspended until the full projection is verified.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    internal RemovalCheckpoint ResumeRegistered(RemovalCheckpoint expected, CancellationToken token)
    {
        if (expected.Phase != RemovalPhase.Disconnecting || Read() != expected)
            throw new InvalidOperationException("The interrupted disconnect changed.");
        _ = ReadPlan(expected);
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(profile);
        token.ThrowIfCancellationRequested();
        return Publish(expected with { Phase = RemovalPhase.Reconnecting });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    internal async Task<RemovalCheckpoint> AdvanceAsync(RemovalCheckpoint expected, RemovalPhase phase, CancellationToken token)
    {
        Validate(expected);
        if ((expected.Phase, phase) is not ((RemovalPhase.Disconnecting, RemovalPhase.Disconnected) or
            (RemovalPhase.Disconnected, RemovalPhase.Reconnecting) or (RemovalPhase.Reconnecting, RemovalPhase.Connected)))
            throw new InvalidOperationException("The removal checkpoint cannot skip a verification boundary.");
        var next = expected with { Phase = phase };
        var current = Read();
        if (current != next && current != expected) throw new InvalidOperationException("The confirmed inventory or operation changed.");
        token.ThrowIfCancellationRequested();
        _ = ReadPlan(expected);
        if (phase is RemovalPhase.Disconnected or RemovalPhase.Reconnecting)
        {
            await RequireDetachedAsync(expected, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return current == next ? next : Publish(next);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    internal async Task RequireDetachedAsync(RemovalCheckpoint expected, CancellationToken token)
    {
        Validate(expected);
        var actual = await MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(paths.SyncRootPath, token).ConfigureAwait(false);
        if (Fingerprint(actual) != expected.DetachedSha256)
            throw new InvalidDataException("The detached files changed. Review them before reconnecting.");
    }

    private void Validate(RemovalCheckpoint value)
    {
        if (value.Version is not (3 or 4) || value.OperationId == Guid.Empty || !Enum.IsDefined(value.Phase) ||
            value.RegistrationId != profile.RegistrationId || value.ProviderId != profile.ProviderId ||
            value.Root != paths.SyncRootPath || !IsDigest(value.InventorySha256) || !IsDigest(value.DetachedSha256) || !IsDigest(value.PlanSha256))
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
