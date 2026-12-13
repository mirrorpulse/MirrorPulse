using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class OperationEventTests
{
    [TestMethod]
    public async Task CursorSurvivesReopenTrimsOldTransitionsAndIgnoresDuplicateWrites()
    {
        string root = Directory.CreateTempSubdirectory("mp-cursor-").FullName;
        try
        {
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "state"));
            Guid id = Guid.NewGuid();
            var command = new MirrorPulseUserCommandRecord(id, "refresh", "all", "pending");
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            {
                for (int index = 0; index < 20; index++)
                {
                    var update = command with { State = index % 2 == 0 ? "pending" : "running" };
                    await catalog.SaveUserCommandAsync(update);
                    await catalog.SaveUserCommandAsync(update);
                }
                await catalog.SaveUserCommandAsync(command with { State = "resolved" });
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => catalog.SaveUserCommandAsync(command));
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            var retained = await reopened.ReadOperationEventsAsync(id, 0);
            Assert.IsTrue(retained.Reset);
            Assert.AreEqual(16, retained.Events.Count);
            Assert.AreEqual(6L, retained.Events[0].Cursor);
            var resumed = await reopened.ReadOperationEventsAsync(id, 20);
            Assert.IsFalse(resumed.Reset);
            Assert.AreEqual(new OperationEvent(21, "resolved"), resumed.Events.Single());
            Assert.AreEqual(0, (await reopened.ReadOperationEventsAsync(id, 21)).Events.Count);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => reopened.ReadOperationEventsAsync(id, 22));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
