using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class RemoteErrorTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClientsNeverDisplayRemoteDiagnosticTextOrUnknownCodes(bool unknown)
    {
        const string secret = "private-test-string";
        string pipe = "MirrorPulse-remote-error-" + Guid.NewGuid().ToString("N");
        using var shutdown = new CancellationTokenSource();
        var server = new MirrorPulseControlPipeServer((request, _) =>
            ValueTask.FromResult(ControlResponseEnvelope.Failure(request.RequestId,
                new ControlError(unknown ? secret : MirrorPulseControlErrorCodes.HostUnavailable,
                    secret, ErrorCategory.Network, true, secret))), pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new MirrorPulseControlClientOptions { PipeName = pipe });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            var exception = await Assert.ThrowsExactlyAsync<MirrorPulseControlException>(() => client.GetHostStatusAsync());
            Assert.IsNull(exception.Error.DiagnosticId);
            Assert.IsFalse(exception.Message.Contains(secret, StringComparison.Ordinal));
            foreach (bool json in new[] { false, true })
            {
                using var error = new StringWriter();
                int exit = await MirrorPulseCliApplication.RunAsync(
                    json ? ["--json", "--no-start", "host", "status"] : ["--no-start", "host", "status"],
                    TextWriter.Null, error, operations, () => true);
                Assert.AreEqual(unknown ? MirrorPulseControlExitCodes.Internal : MirrorPulseControlExitCodes.Unavailable, exit);
                Assert.IsFalse(error.ToString().Contains(secret, StringComparison.Ordinal));
                if (json) StringAssert.Contains(error.ToString(), unknown
                    ? MirrorPulseControlErrorCodes.InternalFailure : MirrorPulseControlErrorCodes.HostUnavailable);
            }
        }
        finally
        {
            await shutdown.CancelAsync();
            await serving;
        }
    }
}
