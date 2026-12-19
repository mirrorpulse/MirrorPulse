namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseNamespaceHandleTests
{
    [TestMethod]
    public async Task DetachedTreeRefusesExternalAliasesAndOpenWriters()
    {
        var root = Directory.CreateTempSubdirectory("mp-detached-");
        try
        {
            string inside = root.CreateSubdirectory("sync").FullName;
            string file = Path.Combine(inside, "item");
            string alias = Path.Combine(root.FullName, "outside");
            await File.WriteAllBytesAsync(file, [7, 4]);
            using (var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                var failure = await Assert.ThrowsExactlyAsync<System.ComponentModel.Win32Exception>(() =>
                    MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(inside, CancellationToken.None));
                Assert.AreEqual(32, failure.NativeErrorCode);
            }
            Assert.IsTrue(CreateHardLink(alias, file, nint.Zero));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(inside, CancellationToken.None));
            CollectionAssert.AreEqual(new byte[] { 7, 4 }, await File.ReadAllBytesAsync(alias));
            CollectionAssert.AreEqual(new byte[] { 7, 4 }, await File.ReadAllBytesAsync(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task OrdinaryTreeDetectsSameLengthEditReplacementAndNewNamesWithoutChangingBytes()
    {
        var root = Directory.CreateTempSubdirectory("mp-detached-");
        try
        {
            string folder = root.CreateSubdirectory("folder").FullName;
            string file = Path.Combine(folder, "draft");
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            var original = await Read();
            Assert.HasCount(3, original);
            Assert.AreEqual("folder/draft", original[2].RelativePath);
            CollectionAssert.AreEqual(original.ToArray(), (await Read()).ToArray());
            await File.WriteAllBytesAsync(file, [3, 2, 1]);
            var modified = await Read();
            Assert.AreEqual(original[2].FileId, modified[2].FileId);
            Assert.AreNotEqual(original[2].Sha256, modified[2].Sha256);
            File.Move(file, file + ".saved");
            await File.WriteAllBytesAsync(file, [1, 2, 3]);
            var replaced = await Read();
            Assert.HasCount(4, replaced);
            Assert.AreEqual(original[2].Sha256, replaced[2].Sha256);
            Assert.AreNotEqual(original[2].FileId, replaced[2].FileId);
            CollectionAssert.AreEqual(new byte[] { 3, 2, 1 }, await File.ReadAllBytesAsync(file + ".saved"));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(root.FullName, new(true)));
        }
        finally { root.Delete(true); }

        Task<IReadOnlyList<DetachedMember>> Read() =>
            MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(root.FullName, CancellationToken.None);
    }
}
