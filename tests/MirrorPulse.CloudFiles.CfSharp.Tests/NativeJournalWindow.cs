using System.Runtime.Versioning;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[SupportedOSPlatform("windows10.0.16299")]
internal static class NativeJournalWindow
{
    // Cloud Files can publish multiple originals for a single physical write.
    // Wait for a new observation after the previous edit and a stable complete
    // window. Never truncate the window to the expected number of effects.
    internal static async Task<MirrorPulseJournalUploadBatch> ObserveAsync(MirrorPulseJournalUploadSource source,
        Func<MirrorPulseWorkerChangeCommand, bool> select, CancellationToken token, MirrorPulseJournalUploadBatch? prior = null)
    {
        var prefix = prior?.CompleteWindow!.Where(select).OrderBy(row => row.Sequence).Select(row => row.OperationId).ToArray() ?? [];
        Guid[] previous = [];
        int matches = 0;
        while (true)
        {
            var window = await source.ReadPendingAsync(token);
            Assert.IsFalse(window.RequiresFullRescan);
            if (window.CompleteWindow is { } complete)
            {
                var ids = complete.Where(select).OrderBy(row => row.Sequence).Select(row => row.OperationId).ToArray();
                if (ids.Length > prefix.Length && ids.SequenceEqual(window.ReadyCommands.Where(select)
                    .OrderBy(row => row.Sequence).Select(row => row.OperationId)))
                {
                    CollectionAssert.AreEqual(prefix, ids.Take(prefix.Length).ToArray());
                    matches = ids.SequenceEqual(previous) ? matches + 1 : 0;
                    if (matches >= 3) return window;
                    previous = ids;
                }
                else matches = 0;
            }
            await Task.Delay(75, token);
        }
    }
}
