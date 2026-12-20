using System.Text.Json.Serialization;
using CfSharp;
using MirrorPulse.Core.Host;

namespace MirrorPulse.CloudFiles.CfSharp;

internal sealed record RemovalProjection(string Path, Guid MemberId, Guid FileId, bool Directory, byte[] Identity,
    string ScopeSha256, long? Length, string? Sha256, bool Released)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReleasedRemovalFile? Release { get; init; }
}

internal sealed record ReleasedRemovalFile(Guid RetirementId, Guid PublicationId, Guid ParentMemberId,
    string OwnerSid, string RoleSid, DateTimeOffset ConfirmedAt);

/// <summary>Original public identities and deployment fingerprints for explicit, replayable remount.</summary>
internal sealed record RemovalPlan(DetachedMember Root, RemovalProjection[] Members)
{
    internal IReadOnlyList<DetachedMember> ExpectedTree()
    {
        if (Root is null || !Root.IsDirectory || Root.RelativePath != "" || Root.FileId == Guid.Empty || Members is null)
            throw new InvalidDataException("Missing original root.");
        var result = new List<DetachedMember> { Root };
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.Ordinal) { "" };
        var ids = new HashSet<Guid> { Root.FileId };
        var members = new HashSet<Guid>();
        var releaseIds = new HashSet<Guid>();
        foreach (var row in Members)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Path) || !paths.Add(row.Path) ||
                row.Path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !folders.Contains(row.Path[..Math.Max(0, row.Path.LastIndexOf('/'))]) ||
                row.MemberId == Guid.Empty || !members.Add(row.MemberId) || row.FileId == Guid.Empty || !ids.Add(row.FileId) ||
                row.Identity is not { Length: > 0 } || CloudPlaceholderIdentity.Decode(row.Identity).ItemId == Guid.Empty ||
                !IsDigest(row.ScopeSha256) || (row.Directory ? row.Released || row.Sha256 is not null :
                    row.Length is not >= 0 || !IsDigest(row.Sha256)))
                throw new InvalidDataException("The original removal membership cannot be verified.");
            if (row.Released != (row.Release is not null) ||
                row.Release is { } release && (release.RetirementId == Guid.Empty || release.PublicationId == Guid.Empty ||
                    !releaseIds.Add(release.RetirementId) || !releaseIds.Add(release.PublicationId) ||
                    release.ParentMemberId == Guid.Empty || release.ConfirmedAt == default ||
                    string.IsNullOrWhiteSpace(release.OwnerSid) || string.IsNullOrWhiteSpace(release.RoleSid)))
                throw new InvalidDataException("An online release must retain its original parent and operation IDs.");
            if (row.Directory) folders.Add(row.Path);
            if (!row.Released) result.Add(new(row.Path, Root.Volume, row.FileId, row.Directory, row.Sha256));
        }
        return result;
    }

    internal DetachedTreeReview CompareDetached(IReadOnlyList<DetachedMember> actual)
    {
        var expected = ExpectedTree().ToDictionary(row => row.RelativePath, StringComparer.Ordinal);
        int count = 0;
        var conflicts = new List<DetachedTreeConflict>();
        void Add(string path, string reason)
        {
            count++;
            // Keep the control reply bounded even for long Windows paths.
            if (conflicts.Count < 16)
                conflicts.Add(new(path.Length > 512 ? path[..510] + "…" : path, reason));
        }

        foreach (var item in actual)
        {
            if (!expected.Remove(item.RelativePath, out var prior))
                Add(item.RelativePath, "Added");
            else if (prior.Volume != item.Volume || prior.FileId != item.FileId || prior.IsDirectory != item.IsDirectory)
                Add(item.RelativePath, "Replaced");
            else if (prior.Sha256 != item.Sha256)
                Add(item.RelativePath, "ContentChanged");
        }
        foreach (var path in expected.Keys.Order(StringComparer.Ordinal))
            Add(path, "Missing");
        return new(count, conflicts);
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
}
