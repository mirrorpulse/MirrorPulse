namespace MirrorPulse.CloudFiles.CfSharp;

internal static class MirrorPulseReconnectJournal
{
    // A rescan or a single gap between content and attribute publications is not a
    // drained journal. Bound the wait so genuine conflicts can still be discovered.
    internal static async ValueTask WaitAsync(Func<CancellationToken, ValueTask<bool>> pending,
        CancellationToken token, TimeSpan? timeout = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        try
        {
            int quiet = 0;
            while (true)
            {
                budget.Token.ThrowIfCancellationRequested();
                quiet = await pending(budget.Token).ConfigureAwait(false) ? 0 : quiet + 1;
                if (quiet == 2) break;
                await Task.Delay(150, budget.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            // Leave all outstanding operations to their original owners.
        }
        token.ThrowIfCancellationRequested();
    }
}
