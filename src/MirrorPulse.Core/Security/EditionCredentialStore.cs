using System.Security.Cryptography;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Security;

/// <summary>Keep protected bytes in the edition's removable application data.</summary>
public static class EditionCredentialStore
{
    public static DpapiCredentialStore ForDataRoot(string dataRoot)
        => new(Path.Combine(dataRoot, "state", "credentials"));

    // Called under the single Host lease before Workers or clients can change bindings.
    public static async Task<DpapiCredentialStore> OpenAsync(MirrorPulseProductCatalog catalog,
        string dataRoot, CancellationToken token)
    {
        var current = ForDataRoot(dataRoot);
        var legacy = new WindowsCredentialManagerStore();
        var topology = await catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
        var active = topology.Instances.SelectMany(instance => instance.CredentialReferences.Select(id =>
            new CredentialReference(id, CredentialKind.Password, instance.AdapterId.ToString(),
                CredentialScope.CurrentUser, DateTimeOffset.UtcNow))).ToArray();
        await MigrateAsync(active, current, legacy, token).ConfigureAwait(false);

        // Leave the durable cleanup intent for the normal provisioner to drain both after a
        // crash here and after an interrupted replacement on a previous Host version.
        var retained = active.Select(r => r.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in await catalog.ReadCredentialCleanupAsync(token).ConfigureAwait(false))
        {
            if (!retained.Contains(row.ReferenceId) && Guid.TryParseExact(row.ReferenceId, "D", out _))
                await legacy.DeleteAsync(row, token).ConfigureAwait(false);
        }
        return current;
    }

    internal static async Task MigrateAsync(IReadOnlyList<CredentialReference> active,
        ISecureCredentialStore current, ISecureCredentialStore legacy, CancellationToken token)
    {
        var unique = new HashSet<Guid>();
        foreach (var row in active)
        {
            if (!Guid.TryParseExact(row.ReferenceId, "D", out var id) || id == Guid.Empty || !unique.Add(id))
                throw new InvalidDataException("An edition credential reference is invalid or ambiguous.");
        }

        foreach (var row in active)
        {
            using var original = await legacy.TryGetAsync(row, token).ConfigureAwait(false);
            if (original is null) continue;
            using var existing = await current.TryGetAsync(row, token).ConfigureAwait(false);
            if (existing is null)
                await current.SaveAsync(row, original.Value, token).ConfigureAwait(false);
            using var copy = await current.TryGetAsync(row, token).ConfigureAwait(false);
            if (copy is null || !CryptographicOperations.FixedTimeEquals(copy.Value.Span, original.Value.Span))
                throw new InvalidDataException("Protected credential verification failed. Both stores were retained.");
            await legacy.DeleteAsync(row, token).ConfigureAwait(false);
        }
    }
}
