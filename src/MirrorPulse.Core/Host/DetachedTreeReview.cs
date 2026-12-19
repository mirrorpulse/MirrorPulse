namespace MirrorPulse.Core.Host;

/// <summary>A read-only comparison, never authorization to apply a change.</summary>
public sealed record DetachedTreeReview(int ConflictCount, IReadOnlyList<DetachedTreeConflict> Conflicts);

public sealed record DetachedTreeConflict(string RelativePath, string Reason);
