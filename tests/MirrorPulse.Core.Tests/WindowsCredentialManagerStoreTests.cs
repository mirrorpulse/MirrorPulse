using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Security;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class WindowsCredentialManagerStoreTests
{
    [TestMethod]
    public async Task StoreUsesStableCurrentUserTargetAndSupportsRoundTrip()
    {
        var api = new FakeCredentialManagerApi();
        var store = new WindowsCredentialManagerStore(api);
        var reference = new CredentialReference("install-1", CredentialKind.ApiKey, "example", CredentialScope.CurrentUser, DateTimeOffset.UtcNow);

        await store.SaveAsync(reference, "secret"u8.ToArray());
        using var value = await store.TryGetAsync(reference);

        Assert.AreEqual("MirrorPulse/install-1", WindowsCredentialManagerStore.GetTargetName(reference));
        Assert.IsNotNull(value);
        CollectionAssert.AreEqual("secret"u8.ToArray(), value.Value.ToArray());
        await store.DeleteAsync(reference);
        Assert.IsFalse(api.Contains("MirrorPulse/install-1"));
    }

    [TestMethod]
    public async Task StoreRejectsNonCurrentUserReferences()
    {
        var reference = new CredentialReference("install-1", CredentialKind.ApiKey, "example", (CredentialScope)99, DateTimeOffset.UtcNow);
        var api = new FakeCredentialManagerApi();
        var store = new WindowsCredentialManagerStore(api);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.SaveAsync(reference, "secret"u8.ToArray()).AsTask());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EditionMigrationResumesOnlyMatchingCopiesAndLeavesUnrelatedReferences(bool interrupted)
    {
        var source = new WindowsCredentialManagerStore(new FakeCredentialManagerApi());
        var target = new WindowsCredentialManagerStore(new FakeCredentialManagerApi());
        var row = NewReference();
        var unrelated = NewReference();
        await source.SaveAsync(row, "original"u8.ToArray());
        await source.SaveAsync(unrelated, "other"u8.ToArray());
        if (interrupted) await target.SaveAsync(row, "original"u8.ToArray());
        await EditionCredentialStore.MigrateAsync([row], target, source, default);
        await EditionCredentialStore.MigrateAsync([row], target, source, default);
        using var retired = await source.TryGetAsync(row);
        using var retained = await source.TryGetAsync(unrelated);
        using var migrated = await target.TryGetAsync(row);
        Assert.IsNull(retired);
        Assert.IsNotNull(retained);
        Assert.IsNotNull(migrated);
        CollectionAssert.AreEqual("original"u8.ToArray(), migrated.Value.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AmbiguousOrDivergentCredentialPreservesBothStores(bool duplicate)
    {
        var source = new WindowsCredentialManagerStore(new FakeCredentialManagerApi());
        var target = new WindowsCredentialManagerStore(new FakeCredentialManagerApi());
        var row = NewReference();
        await source.SaveAsync(row, "original"u8.ToArray());
        if (!duplicate) await target.SaveAsync(row, "different"u8.ToArray());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            EditionCredentialStore.MigrateAsync(duplicate ? [row, row] : [row], target, source, default));
        using var retained = await source.TryGetAsync(row);
        using var existing = await target.TryGetAsync(row);
        Assert.IsNotNull(retained);
        CollectionAssert.AreEqual("original"u8.ToArray(), retained.Value.ToArray());
        if (duplicate) Assert.IsNull(existing);
        else
        {
            Assert.IsNotNull(existing);
            CollectionAssert.AreEqual("different"u8.ToArray(), existing.Value.ToArray());
        }
    }

    [TestMethod]
    public async Task ProtectedEditionMigrationSurvivesReopenWithoutCrossingDataRoots()
    {
        using var directory = new TemporaryEditionDirectory();
        var source = new WindowsCredentialManagerStore(new FakeCredentialManagerApi());
        var row = NewReference();
        await source.SaveAsync(row, "fixture-authorization"u8.ToArray());
        var store = EditionCredentialStore.ForDataRoot(directory.Path);
        await EditionCredentialStore.MigrateAsync([row], store, source, default);
        using var reopened = await EditionCredentialStore.ForDataRoot(directory.Path).TryGetAsync(row);
        using var other = await EditionCredentialStore.ForDataRoot(Path.Combine(directory.Path, "other")).TryGetAsync(row);
        Assert.IsNull(other);
        Assert.IsNotNull(reopened);
        CollectionAssert.AreEqual("fixture-authorization"u8.ToArray(), reopened.Value.ToArray());
        CollectionAssert.AreNotEqual(reopened.Value.ToArray(), await File.ReadAllBytesAsync(store.GetPath(row)));
        await store.DeleteAsync(row);
        Assert.IsFalse(File.Exists(store.GetPath(row)));
    }

    private sealed class TemporaryEditionDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("edition-fixture-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private static CredentialReference NewReference()
        => new(Guid.NewGuid().ToString("D"), CredentialKind.Password, "example", CredentialScope.CurrentUser, DateTimeOffset.UtcNow);

    private sealed class FakeCredentialManagerApi : IWindowsCredentialManagerApi
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

        public void Write(string targetName, ReadOnlyMemory<byte> secret) => _values[targetName] = secret.ToArray();

        public bool TryRead(string targetName, out byte[] secret)
        {
            if (_values.TryGetValue(targetName, out var value))
            {
                secret = value.ToArray();
                return true;
            }

            secret = Array.Empty<byte>();
            return false;
        }

        public void Delete(string targetName) => _values.Remove(targetName);

        public bool Contains(string targetName) => _values.ContainsKey(targetName);
    }
}
