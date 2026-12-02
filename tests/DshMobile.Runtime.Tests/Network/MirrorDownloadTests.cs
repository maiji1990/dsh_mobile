#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Updates;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

#endregion

namespace DshMobile.Runtime.Tests.Network;

/// <summary>
///     Multi-source download (ADR-0040 decision 5): order, fall-through, cross-source resume, SHA blacklist and
///     aggregation.
/// </summary>
public sealed class MirrorDownloadTests : IDisposable
{
    private static readonly byte[] Body = Enumerable.Range(0, 120_000).Select(i => (byte)(i * 31 % 251)).ToArray();
    private readonly TempFiles _files = new();

    private RuntimeLayout Layout => _files.Layout;

    public void Dispose()
    {
        _files.Dispose();
    }

    private static ReleaseArtifact Artifact(byte[]? content = null, string? sha = null, string archive = "a.bin")
    {
        return new ReleaseArtifact
            (
             "dsh", "0.2.2", "arm64", archive,
             new Uri("https://github.com/o/r/releases/download/t/" + archive),
             sha ?? Convert.ToHexStringLower(SHA256.HashData(content ?? Body)),
             (content ?? Body).Length,
             null, "24.x", "deepseek-ai/deepseek-harness", "t", new string('b', 40)
            );
    }

    private static VerifiedRelease Release(ReleaseArtifact artifact)
    {
        return new VerifiedRelease
            (
             new ReleaseManifest
                 (
                  1, "preview", new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero),
                  new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero), [artifact]
                 ),
             "ed25519:0000000000000000"
            );
    }

    private static SourceEndpoint Mirror(string id = "mirror", string host = "mirror.example.com", bool enabled = true)
    {
        return new SourceEndpoint
            (id, id, SourceKind.GitHub, "https://" + host + "/", SourceRouteMode.PrefixProxy, Enabled: enabled);
    }

    private static HttpResponseMessage Full(byte[] body, long total, HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentLength = body.Length;
        return new HttpResponseMessage(status) { Content = content };
    }

    private static HttpResponseMessage Ranged(long from, long total, byte[] body)
    {
        var content = new ByteArrayContent(body.Skip((int)from).ToArray());
        content.Headers.ContentLength = total - from;
        content.Headers.ContentRange = new ContentRangeHeaderValue(from, total - 1, total);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }

    private static HttpResponseMessage Head(long length, bool ranges)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentLength = length;
        if (ranges) response.Headers.AcceptRanges.Add("bytes");
        return response;
    }

    private static HttpResponseMessage Failing(byte[] body, long failAfter)
    {
        var content = new StreamContent(new FailingStream(body, failAfter));
        content.Headers.ContentLength = body.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Stall(long length)
    {
        var content = new StreamContent(new StallStream());
        content.Headers.ContentLength = length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private (ArtifactDownloader D, ArtifactStore Store, HttpClient Http) Downloader
        (Router router, ISourceChainProvider? chain = null, List<(string Id, string Reason)>? bad = null)
    {
        var store = new ArtifactStore(Layout);
        var http = new HttpClient(router);
        var markBad = bad is null ? null : new Action<string, string>((id, reason) => bad.Add((id, reason)));
        return (new ArtifactDownloader(http, store, _ => long.MaxValue, chain, markBad)
                    { ReadIdleTimeout = TimeSpan.FromMilliseconds(80) }, store, http);
    }

    [Fact]
    public async Task Chain_UsesTheMirrorFirst_WithoutTouchingOfficial()
    {
        var router = new Router().Route("mirror.example.com", _ => Full(Body, Body.Length));
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.DoesNotContain(router.Requests, q => q.Host == "github.com");
            Assert.Equal("mirror", router.Requests[0].Host.Split('.')[0]);
        }
    }

    [Fact]
    public async Task Chain_FallsThroughToOfficial_AndKeepsTheDiagnostic()
    {
        var router = new Router()
                    .Route("mirror.example.com", _ => new HttpResponseMessage(HttpStatusCode.BadGateway))
                    .Route("github.com", _ => Full(Body, Body.Length));
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.Contains(r.Diagnostics!, x => x.SourceId == "mirror" && x.Code == DownloadErrorCodes.HttpFailed);
            Assert.Contains(router.Requests, q => q.Host == "github.com");
        }
    }

    [Fact]
    public async Task Chain_AllSourcesFail_ReturnsAggregatedCodeAndEveryDiagnostic()
    {
        var router = new Router()
                    .Route("mirror.example.com", _ => new HttpResponseMessage(HttpStatusCode.BadGateway))
                    .Route("github.com", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.False(r.Ok);
            Assert.Equal(DownloadErrorCodes.AllSourcesFailed, r.Code);
            Assert.Equal(2, r.Diagnostics!.Count);
            Assert.Contains("mirror: DOWNLOAD_HTTP_FAILED", r.Message);
            Assert.Contains("gh-official: DOWNLOAD_HTTP_FAILED", r.Message);
        }
    }

    [Fact]
    public async Task Chain_ResumesAcrossSources_WhenTheNewSourceSupportsRanges()
    {
        var router = new Router()
                    .Route("mirror.example.com", _ => Failing(Body, 50_000))
                    .Route
                         (
                          "github.com", request => request.Method == HttpMethod.Head
                                                       ? Head(Body.Length, true)
                                                       : Ranged(50_000, Body.Length, Body)
                         );
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.True(r.Resumed);
            var official = router.Requests.Where(q => q.Host == "github.com").ToList();
            Assert.Contains(official, q => q.Method == "HEAD");
            Assert.Contains(official, q => q.Method == "GET" && q.Range == "bytes=50000-");
            Assert.DoesNotContain(official, q => q.HasIfRange);
            Assert.Equal(Body, await File.ReadAllBytesAsync(r.File!.FilePath));
        }
    }

    [Fact]
    public async Task Chain_RestartsFromZero_WhenTheNewSourceHasNoRangeSupport()
    {
        var router = new Router()
                    .Route("mirror.example.com", _ => Failing(Body, 40_000))
                    .Route
                         (
                          "github.com", request => request.Method == HttpMethod.Head
                                                       ? Head(Body.Length, false)
                                                       : Full(Body, Body.Length)
                         );
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.False(r.Resumed);
            Assert.DoesNotContain(router.Requests, q => q.Method == "GET" && q.Range is not null);
            Assert.Equal(Body, await File.ReadAllBytesAsync(r.File!.FilePath));
        }
    }

    [Fact]
    public async Task Chain_TamperedMirror_IsBlacklisted_AndOfficialWins()
    {
        var wrong = new byte[Body.Length];
        var router = new Router()
                    .Route("mirror.example.com", _ => Full(wrong, Body.Length))
                    .Route("github.com", _ => Full(Body, Body.Length));
        var bad = new List<(string Id, string Reason)>();
        var (d, _, http) = Downloader(router, new Chain(Mirror()), bad);
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.Contains(("mirror", "SHA256_MISMATCH"), bad);
            Assert.Contains(r.Diagnostics!, x => x.SourceId == "mirror" && x.Code == DownloadErrorCodes.Sha256Mismatch);
            Assert.Equal(Body, await File.ReadAllBytesAsync(r.File!.FilePath));
        }
    }

    [Fact]
    public async Task Chain_SkipsDisabledAndUnrepresentableSources()
    {
        var router = new Router().Route("github.com", _ => Full(Body, Body.Length));
        var disabled = Mirror("disabled", enabled: false);
        var insecure = new SourceEndpoint
            ("insecure", "insecure", SourceKind.GitHub, "http://127.0.0.1/", SourceRouteMode.PrefixProxy);
        var (d, _, http) = Downloader(router, new Chain(disabled, insecure));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.All(router.Requests, q => Assert.Equal("github.com", q.Host));
        }
    }

    [Fact]
    public async Task StalledBody_StopsAfterTheIdleTimeout()
    {
        var router = new Router().Route("mirror.example.com", _ => Stall(Body.Length));
        var (d, store, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            // Both sources stall: the chain reports the aggregate, and each attempt is an interrupted transfer.
            Assert.Equal(DownloadErrorCodes.AllSourcesFailed, r.Code);
            Assert.Contains(r.Diagnostics!, x => x.SourceId == "mirror" && x.Code == DownloadErrorCodes.Incomplete);
            Assert.True(File.Exists(store.PartFile(a)));
        }
    }

    [Fact]
    public async Task LegacyJournal_WithoutSourceId_StillResumesOnTheSameSource()
    {
        var router = new Router().Route
            (
             "github.com", request =>
             {
                 if (request.Method == HttpMethod.Head) return Head(Body.Length, true);
                 return request.Headers.Range is null ? Full(Body, Body.Length) : Ranged(30_000, Body.Length, Body);
             }
            );
        var a = Artifact();
        var store = new ArtifactStore(Layout);
        Directory.CreateDirectory(store.PartialDir);
        await File.WriteAllBytesAsync(store.PartFile(a), Body.Take(30_000).ToArray());
        store.WriteJournal(new DownloadJournal(a.Sha256, a.Size, a.Url, "\"v1\"", null));
        var http = new HttpClient(router);
        using (http)
        using (var d = new ArtifactDownloader(http, store, _ => long.MaxValue))
        {
            var r = await d.DownloadAsync(Release(a), a, null, CancellationToken.None);

            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.True(r.Resumed);
            Assert.Contains(router.Requests, q => q.Method == "GET" && q.Range == "bytes=30000-");
        }
    }

    [Fact]
    public async Task Chain_RequestsCarryNoCredentials()
    {
        var router = new Router()
                    .Route("mirror.example.com", _ => new HttpResponseMessage(HttpStatusCode.BadGateway))
                    .Route
                         (
                          "github.com", request =>
                          {
                              Assert.False(request.Headers.Contains("Authorization"));
                              Assert.False(request.Headers.Contains("Cookie"));
                              return Full(Body, Body.Length);
                          }
                         );
        var (d, _, http) = Downloader(router, new Chain(Mirror()));
        using (http)
        using (d)
        {
            var a = Artifact();
            Assert.True((await d.DownloadAsync(Release(a), a, null, CancellationToken.None)).Ok);
        }
    }

    private sealed class Chain(params SourceEndpoint[] endpoints) : ISourceChainProvider
    {
        public Task<IReadOnlyList<SourceEndpoint>> GetChainAsync(SourceKind kind, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<SourceEndpoint>>(endpoints);
        }
    }

    /// <summary>Routes by host; records what was asked so assertions never touch disposed headers.</summary>
    private sealed class Router : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new
            (StringComparer.OrdinalIgnoreCase);

        public List<(string Host, string Method, string? Range, bool HasIfRange)> Requests { get; } = [];

        public Router Route(string host, Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _routes[host] = handler;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Host;
            var range = request.Headers.Range?.ToString();
            var ifRange = request.Headers.Contains("If-Range");
            Requests.Add((host, request.Method.Method, range, ifRange));
            if (!_routes.TryGetValue(host, out var handler))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var response = handler(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private sealed class FailingStream(byte[] bytes, long failAfter) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= failAfter) throw new IOException("connection reset by peer");
            return base.Read(buffer, offset, (int)Math.Min(count, failAfter - Position));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var tmp = new byte[buffer.Length];
            var n = Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer.Span);
            return ValueTask.FromResult(n);
        }
    }

    /// <summary>Never produces a byte; the downloader's idle watchdog must cancel the read.</summary>
    private sealed class StallStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return 0;
        }
    }
}
