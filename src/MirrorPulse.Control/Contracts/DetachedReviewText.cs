using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Contracts;

public static class DetachedReviewText
{
    private static readonly ProductText EnglishText = ProductText.Select("en-US", []);

    public static string Format(DetachedTreeReview review, ProductText? text = null)
    {
        text ??= EnglishText;
        if (review.ConflictCount == 0)
            return text.Get("Maintenance.ReviewClean");
        var lines = review.Conflicts.Select(item =>
            $"{text.LeftToRight(item.Reason)}: {(item.RelativePath.Length == 0 ? text.Get("Maintenance.SyncRoot") : text.LeftToRight(SafePath(item.RelativePath)))}");
        return text.Format("Maintenance.ReviewConflict", review.Conflicts.Count, review.ConflictCount) +
            Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private static string SafePath(string path) => new(path.Select(c =>
        char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '?' : c).ToArray());
}
