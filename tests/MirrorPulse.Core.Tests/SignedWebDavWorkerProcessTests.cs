using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SignedWebDavWorkerProcessTests
{
    [TestMethod]
    [TestCategory("OfficialPackages")]
    public async Task SignedWorkerPreservesEtagAndRejectsStaleUploadWithoutOverwritingRemote()
    {
        string? aggregateDirectory = Environment.GetEnvironmentVariable("MIRRORPULSE_OFFICIAL_AGGREGATE");
        if (string.IsNullOrWhiteSpace(aggregateDirectory))
        {
            Assert.Inconclusive("Requires the OfficialPackages test environment; run the dedicated verification gate.");
        }

        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(aggregateDirectory, "official-adapters.manifest.json")));
        JsonElement webDav = manifest.RootElement.EnumerateArray().Single(item =>
            item.GetProperty("adapterId").GetString() == "com.mirrorpulse.adapter.webdav");
        string packageDirectory = Path.Combine(aggregateDirectory, "com.mirrorpulse.adapter.webdav");
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-signed-webdav", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        await using var server = new WebDavFixture();
        try
        {
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            InstalledAdapter installation = await catalog.InstallSignedAdapterAsync(
                Path.Combine(packageDirectory, webDav.GetProperty("package").GetString()!),
                Path.Combine(packageDirectory, webDav.GetProperty("signature").GetString()!),
                Path.Combine(root, "installed"), RuntimeInformation.ProcessArchitecture switch
                {
                    Architecture.Arm64 => "win-arm64",
                    Architecture.X64 => "win-x64",
                    _ => throw new PlatformNotSupportedException()
                });
            AdapterInstance instance = await catalog.CreateInstanceAsync(installation.InstallId,
                "WebDAV test", new Dictionary<string, string> { ["endpoint"] = server.Endpoint.AbsoluteUri },
                [], Path.Combine(root, "cache", "files"), Path.Combine(root, "cache", "transfers"));
            MirrorPulseAdapterTopology topology = await catalog.ReadAdapterTopologyAsync();
            string rootKey = topology.Roots.Single(binding => binding.InstanceId == instance.InstanceId).UniquenessKey;
            string diagnostics = Path.Combine(root, "diagnostics");
            await using var supervisor = new AdapterInstanceProcessSupervisor(catalog,
                new WindowsCredentialManagerStore(), diagnosticsDirectory: diagnostics);
            await supervisor.StartAsync(topology);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                MirrorPulseInstanceRuntimeState? state = await catalog.ReadInstanceRuntimeStateAsync(
                    instance.InstanceId, timeout.Token);
                if (state?.Phase == "Connected")
                {
                    break;
                }

                if (state?.Phase is "Worker failed" or "Worker error")
                {
                    Assert.Fail($"The signed WebDAV Worker failed: {state.LastErrorCode}. " +
                        await WorkerFailureTestDiagnostics.ReadAsync(diagnostics));
                }

                await Task.Delay(50, timeout.Token);
            }

            var router = new MirrorPulseRootRouter(paths.SyncRootPath, topology.Roots);
            var provider = new MirrorPulseDemandProvider(router, supervisor,
                new MirrorPulseAdapterDirectoryPageSource(supervisor));
            CloudProviderDirectoryPage top = await provider.FetchChildrenAsync(paths.SyncRootPath,
                ReadOnlyMemory<byte>.Empty, null, timeout.Token);
            CloudPlaceholderSpec adapterRoot = top.Children.Single();
            CloudProviderDirectoryPage page = await provider.FetchChildrenAsync(
                Path.Combine(paths.SyncRootPath, adapterRoot.Name), adapterRoot.Identity.Encode(),
                null, timeout.Token);
            CloudFilePlaceholderSpec note = page.Children.OfType<CloudFilePlaceholderSpec>()
                .Single(item => item.Name == "note.txt");
            Assert.AreEqual("\"v1\"", note.Identity.RemoteRevision);

            await using Stream read = await provider.OpenReadAsync(
                Path.Combine(paths.SyncRootPath, adapterRoot.Name, note.Name), note.Identity.Encode(),
                note.Length, 0, note.Length, timeout.Token);
            byte[] original = new byte[note.Length];
            await read.ReadExactlyAsync(original, timeout.Token);
            CollectionAssert.AreEqual(server.Content, original);

            byte[] replacement = Encoding.UTF8.GetBytes("new content");
            await using (var stale = new MemoryStream(replacement, writable: false))
            {
                await Assert.ThrowsExactlyAsync<MirrorPulseWorkerMutationConflictException>(async () => await supervisor.UploadAsync(
                    new MirrorPulseWorkerUploadRequest(instance.InstanceId, "note.txt", "\"stale\"",
                        stale, replacement.Length, RootKey: rootKey), timeout.Token));
            }

            CollectionAssert.AreEqual(original, server.Content);
            Assert.AreEqual(0, server.SuccessfulPuts);

            await using (var current = new MemoryStream(replacement, writable: false))
            {
                string revision = await supervisor.UploadAsync(new MirrorPulseWorkerUploadRequest(
                    instance.InstanceId, "note.txt", note.Identity.RemoteRevision,
                    current, replacement.Length, RootKey: rootKey), timeout.Token);
                Assert.AreEqual("\"v2\"", revision);
            }

            CollectionAssert.AreEqual(replacement, server.Content);
            Assert.AreEqual(1, server.SuccessfulPuts);

            // The server commits the bytes but does not return an authoritative PUT receipt.
            server.UseInconclusivePutReply = true;
            byte[] uncertain = Encoding.UTF8.GetBytes("content with an inconclusive receipt");
            Guid operation = Guid.NewGuid();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await using var content = new MemoryStream(uncertain, writable: false);
                await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(async () => await supervisor.UploadAsync(
                    new(instance.InstanceId, "note.txt", "\"v2\"", content, uncertain.LongLength, operation, RootKey: rootKey), timeout.Token));
                CollectionAssert.AreEqual(uncertain, server.Content);
                Assert.AreEqual(2, server.SuccessfulPuts, "Replaying an uncertain operation must not perform a second PUT.");
            }
            Assert.AreEqual("\"v3\"", await supervisor.StatAsync(new(instance.InstanceId, "note.txt", rootKey), timeout.Token));

            var applied = new List<CloudRemoteChangeBatch>();
            RootRegistration registration = topology.Roots.Single(root => root.InstanceId == instance.InstanceId);
            await using var poller = new MirrorPulseActiveRemotePoller(new MirrorPulseAdapterDirectoryPageSource(supervisor),
                [instance], [registration], (_, batch, _) =>
                {
                    applied.Add(batch);
                    return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor));
                }, interval: TimeSpan.FromMinutes(1));
            Assert.IsFalse(await poller.PollOnceAsync(instance.InstanceId, timeout.Token));
            server.ListingUnavailable = true;
            await Assert.ThrowsAsync<IOException>(() => poller.PollOnceAsync(instance.InstanceId, timeout.Token).AsTask());
            Assert.AreEqual("Retrying", poller.ReadRootStatus(registration).Phase);
            Assert.IsNotNull(poller.ReadRootStatus(registration).NextAttemptAt);
            Assert.IsEmpty(applied);

            server.ChangeContents(Encoding.UTF8.GetBytes("newer remote bytes during the outage"));
            server.ListingUnavailable = false;
            Assert.IsFalse(await poller.RefreshAsync(instance.InstanceId, force: false, timeout.Token));
            Assert.IsTrue(await poller.RefreshAsync(instance.InstanceId, force: true, timeout.Token));
            Assert.AreEqual("Current", poller.ReadRootStatus(registration).Phase);
            var resumed = applied.Single().Changes.Single();
            Assert.AreEqual("\"v3\"", resumed.PreviousRemoteRevision);
            Assert.AreEqual("\"v4\"", resumed.RemoteRevision);

            // Cancel after the actual server commits and before the Worker can receive any reply.
            // A new session must observe that remote version before considering the original operation.
            byte[] cancelledBytes = Encoding.UTF8.GetBytes("durable bytes written before cancellation");
            Guid cancelledOperation = Guid.NewGuid();
            int putsBeforeCancel = server.SuccessfulPuts;
            using var callerCancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var heldReply = server.HoldNextPutReply();
            try
            {
                await using var uploadBytes = new MemoryStream(cancelledBytes, writable: false);
                Task<string> upload = supervisor.UploadAsync(new(instance.InstanceId, "note.txt", "\"v4\"",
                    uploadBytes, cancelledBytes.LongLength, cancelledOperation, RootKey: rootKey), callerCancellation.Token).AsTask();
                await heldReply.Committed.Task.WaitAsync(timeout.Token);
                callerCancellation.Cancel();
                // The final frame was sent, but neither a revision nor a confirmed
                // cancellation reached the Host. Reconciliation is mandatory.
                await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(async () => await upload);
                while (supervisor.IsConnected(instance.InstanceId)) await Task.Delay(50, timeout.Token);
            }
            finally
            {
                heldReply.Release.TrySetResult();
            }
            Assert.AreEqual(putsBeforeCancel + 1, server.SuccessfulPuts);
            CollectionAssert.AreEqual(cancelledBytes, server.Content);

            await using var reconnected = new AdapterInstanceProcessSupervisor(catalog, new WindowsCredentialManagerStore());
            await reconnected.StartAsync(topology);
            while (!reconnected.IsConnected(instance.InstanceId)) await Task.Delay(50, timeout.Token);
            Assert.AreEqual("\"v5\"", await reconnected.StatAsync(new(instance.InstanceId, "note.txt", rootKey), timeout.Token));
            await using var retryBytes = new MemoryStream(cancelledBytes, writable: false);
            await Assert.ThrowsExactlyAsync<MirrorPulseWorkerMutationConflictException>(async () => await reconnected.UploadAsync(
                new(instance.InstanceId, "note.txt", "\"v4\"", retryBytes, cancelledBytes.LongLength, cancelledOperation, RootKey: rootKey),
                timeout.Token));
            Assert.AreEqual(putsBeforeCancel + 1, server.SuccessfulPuts);
            CollectionAssert.AreEqual(cancelledBytes, server.Content);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class WebDavFixture : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private byte[] _content = Encoding.UTF8.GetBytes("original content");
        private int _revision = 1;
        private HeldPutReply? _nextHeldPut;

        public WebDavFixture()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Endpoint = new Uri($"http://localhost:{port}/dav/");
            _listener.Prefixes.Add(Endpoint.AbsoluteUri);
            _listener.Start();
            _loop = RunAsync();
        }

        public Uri Endpoint { get; }

        public byte[] Content => _content.ToArray();

        public int SuccessfulPuts { get; private set; }

        public bool UseInconclusivePutReply { get; set; }

        public bool ListingUnavailable { get; set; }

        public HeldPutReply HoldNextPutReply()
        {
            var reply = new HeldPutReply();
            if (Interlocked.CompareExchange(ref _nextHeldPut, reply, null) is not null)
                throw new InvalidOperationException("Only one fixture PUT can hold its reply.");
            return reply;
        }

        public sealed class HeldPutReply
        {
            public TaskCompletionSource Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }


        public void ChangeContents(byte[] bytes)
        {
            _content = bytes.ToArray();
            _revision++;
        }

        private async Task RunAsync()
        {
            try
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext context = await _listener.GetContextAsync();
                    await HandleAsync(context);
                }
            }
            catch (HttpListenerException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            try
            {
                if (request.HttpMethod == "PROPFIND" && request.Url?.AbsolutePath == "/dav/")
                {
                    if (ListingUnavailable)
                    {
                        response.StatusCode = 503;
                        return;
                    }
                    string xml = $"""
                        <?xml version="1.0" encoding="utf-8"?>
                        <d:multistatus xmlns:d="DAV:">
                          <d:response><d:href>/dav/</d:href><d:propstat><d:prop>
                            <d:resourcetype><d:collection/></d:resourcetype>
                          </d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                          <d:response><d:href>/dav/note.txt</d:href><d:propstat><d:prop>
                            <d:resourcetype/><d:getcontentlength>{_content.Length}</d:getcontentlength>
                            <d:getetag>"v{_revision}"</d:getetag>
                          </d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                        </d:multistatus>
                        """;
                    byte[] body = Encoding.UTF8.GetBytes(xml);
                    response.StatusCode = 207;
                    response.ContentType = "application/xml";
                    response.ContentLength64 = body.Length;
                    await response.OutputStream.WriteAsync(body);
                }
                else if (request.Url?.AbsolutePath == "/dav/note.txt" &&
                    request.HttpMethod is "HEAD" or "GET")
                {
                    response.StatusCode = 200;
                    response.Headers["ETag"] = $"\"v{_revision}\"";
                    response.ContentLength64 = _content.Length;
                    if (request.HttpMethod == "GET")
                    {
                        if (request.Headers["If-Match"] is { } expected && expected != $"\"v{_revision}\"")
                        {
                            response.StatusCode = 412;
                            response.ContentLength64 = 0;
                            return;
                        }

                        string? range = request.Headers["Range"];
                        if (range is null)
                        {
                            if (request.Headers["If-Match"] != $"\"v{_revision}\"")
                                throw new InvalidDataException("The fixture expects a conditional content proof.");
                            await response.OutputStream.WriteAsync(_content);
                            return;
                        }

                        if (!range.StartsWith("bytes=", StringComparison.Ordinal))
                            throw new InvalidDataException("The fixture expects a bounded range request.");
                        string[] bounds = range[6..].Split('-');
                        int start = int.Parse(bounds[0], System.Globalization.CultureInfo.InvariantCulture);
                        int end = int.Parse(bounds[1], System.Globalization.CultureInfo.InvariantCulture);
                        response.StatusCode = 206;
                        response.Headers["Content-Range"] = $"bytes {start}-{end}/{_content.Length}";
                        response.ContentLength64 = end - start + 1;
                        await response.OutputStream.WriteAsync(_content.AsMemory(start, end - start + 1));
                    }
                }
                else if (request.Url?.AbsolutePath == "/dav/note.txt" && request.HttpMethod == "PUT")
                {
                    if (request.Headers["If-Match"] != $"\"v{_revision}\"")
                    {
                        response.StatusCode = 412;
                    }
                    else
                    {
                        using var content = new MemoryStream();
                        await request.InputStream.CopyToAsync(content);
                        _content = content.ToArray();
                        _revision++;
                        SuccessfulPuts++;
                        if (Interlocked.Exchange(ref _nextHeldPut, null) is { } held)
                        {
                            held.Committed.TrySetResult();
                            await held.Release.Task.ConfigureAwait(false);
                            response.Abort();
                        }
                        else response.StatusCode = UseInconclusivePutReply ? 207 : 204;
                    }
                }
                else
                {
                    response.StatusCode = 404;
                }
            }
            finally
            {
                response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _loop;
        }
    }
}
