using MirrorPulse.Core.Host;

namespace MirrorPulse.Control.Contracts;

public static class DetachedReviewText
{
    public static string Format(DetachedTreeReview review)
    {
        if (review.ConflictCount == 0)
            return "Local files match the disconnected inventory. Reconnecting will verify them again and check remote versions.";
        var lines = review.Conflicts.Select(item =>
            $"{item.Reason}: {(item.RelativePath.Length == 0 ? "(sync root)" : SafePath(item.RelativePath))}");
        return $"Sync remains paused. Showing {review.Conflicts.Count} of {review.ConflictCount} local conflicts. " +
            "Save changed files outside the sync folder before restoring the original files. No changes were sent." +
            Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private static string SafePath(string path) => new(path.Select(c =>
        char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '?' : c).ToArray());
}
