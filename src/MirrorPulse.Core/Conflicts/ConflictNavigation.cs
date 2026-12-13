namespace MirrorPulse.Core.Conflicts;

public static class ConflictNavigation
{
    public static Uri Create(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("A conflict ID is required.");
        return new($"mirrorpulse-{ProductInfo.Edition.Id}://conflict/{id:D}");
    }

    public static bool TryRead(Uri uri, out Guid id)
    {
        id = Guid.Empty;
        if (!uri.IsAbsoluteUri || !Guid.TryParseExact(uri.AbsolutePath.TrimStart('/'), "D", out var parsed) ||
            parsed == Guid.Empty || uri.OriginalString != Create(parsed).OriginalString) return false;
        id = parsed;
        return true;
    }
}
