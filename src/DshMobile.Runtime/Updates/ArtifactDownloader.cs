#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Hosting;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

#endregion

namespace DshMobile.Runtime.Updates;

/// <summary>Stable error codes of the artifact downloader (vNext PR-04); shown as-is, never mapped to success.</summary>
public static class DownloadErrorCodes
{
    /// <summary>The artifact is not an entry of the given verified manifest (or has unsafe names): nothing is fetched.</summary>
    public const string NotOffered = "DOWNLOAD_NOT_OFFERED";

    public const string InsufficientSpace = "DOWNLOAD_INSUFFICIENT_SPACE";
    public const string CacheFull = "DOWNLOAD_CACHE_FULL";
    public const string HttpFailed = "DOWNLOAD_HTTP_FAILED";
    public const string InsecureRedirect = "DOWNLOAD_INSECURE_REDIRECT";

    /// <summary>The connection ended before the expected size; the partial file is kept and the next attempt resumes.</summary>
    public const string Incomplete = "DOWNLOAD_INCOMPLETE";

    /// <summary>More bytes than the manifest's size, or a Content-Range / Content-Length that contradicts it.</summary>
    public const string SizeMismatch = "DOWNLOAD_SIZE_MISMATCH";

    /// <summary>The complete file does not hash to the manifest's SHA-256; it is deleted, never installable.</summary>
    public const string Sha256Mismatch = "DOWNLOAD_SHA256_MISMATCH";

    public const string WriteFailed = "DOWNLOAD_WRITE_FAILED";
    public const string Cancelled = "DOWNLOAD_CANCELLED";

    /// <summary>
    ///     Every source of the chain failed; <see cref="DownloadResult.Message" /> carries the per-source codes
    ///     (ADR-0040).
    /// </summary>
    public const string AllSourcesFailed = "DOWNLOAD_ALL_SOURCES_FAILED";
}

/// <summary>Progress of one artifact: bytes on disk so far (including a resumed prefix) of <see cref="Total" />.</summary>
public sealed record DownloadProgress(string Archive, long Received, long Total);

/// <summary>Outcome of <see cref="ArtifactDownloader.DownloadAsync" />; <see cref="File" /> only when <see cref="Ok" />.</summary>
public sealed record DownloadResult
    (bool Ok, string Code, string? Message, VerifiedArtifact? File, bool Resumed = false, bool FromCache = false)
{
    /// <summary>Per-source failures when a chain fell through (null when only one source was used).</summary>
    public IReadOnlyList<SourceDiagnostic>? Diagnostics { get; init; }

    internal static DownloadResult Fail(string code, string message)
    {
        return new DownloadResult(false, code, message, null);
    }
}

/// <summary>
///     Downloads one artifact of a <see cref="VerifiedRelease" /> into <see cref="ArtifactStore" />, through the ordered
///     source chain when one is supplied (ADR-0040 decision 5). Nothing it produces is installable unless the whole file's
///     size and SHA-256 equal the signed manifest's:
///     <list type="bullet">
///         <item>
///             only an artifact the verified manifest offers, with safe names, is fetched (
///             <see cref="DownloadErrorCodes.NotOffered" />);
///         </item>
///         <item>an already verified copy is re-hashed and returned without network;</item>
///         <item>
///             free space (remaining bytes + <see cref="SpaceReserve" />) and the cache cap are checked before any byte
///             is fetched;
///         </item>
///         <item>
///             streaming to <c>partial/&lt;sha256&gt;.part</c>; the resume journal is written first, so a killed process
///             resumes;
///         </item>
///         <item>
///             resume = <c>Range: bytes=&lt;have&gt;-</c>; <c>If-Range</c> only when the bytes on disk came from the same
///             source;
///             a new source is first asked (HEAD) whether it honours ranges and has the same length, else the download
///             restarts at 0;
///         </item>
///         <item>
///             every hop must stay https (the initial URL already is, by the manifest parser); a redirect off https
///             fails;
///         </item>
///         <item>more bytes than the manifest size fail at once; a short body keeps the part for the next attempt;</item>
///         <item>
///             at the end the <b>entire</b> file is hashed from disk — a resumed prefix is never trusted — and only then
///             renamed into <c>verified/</c>; a mismatch deletes it and the next source is tried.
///         </item>
///     </list>
///     One download at a time per downloader.
/// </summary>
public sealed class ArtifactDownloader : IDisposable
{
    /// <summary>Free space left over after the download (the install that follows needs room too; PR-05 checks its own).</summary>
    private const long SpaceReserve = 64L * 1024 * 1024;

    private readonly Func<string, long> _freeBytes;

    private readonly HttpClient _http;
    private readonly Func<Uri, string?>? _lanDenial;
    private readonly Action<string, string>? _markBad;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly ISourceChainProvider? _sources;
    private readonly ArtifactStore _store;

    /// <param name="http">HTTP 客户端。</param>
    /// <param name="store">制品存储。</param>
    /// <param name="freeBytes">
    ///     Free bytes on the file system of a path (-1 = unknown); production:
    ///     <see cref="RuntimeStatusReader.FreeBytes" />.
    /// </param>
    /// <param name="sources">Ordered source chain; null keeps the official-only legacy behaviour.</param>
    /// <param name="markBad">Called when a source served a file with the wrong SHA-256 (session blacklist).</param>
    /// <param name="lanDenial">Optional LAN gate (ADR-0032); see <see cref="DshMobile.Runtime.Network.SourceLatencyProber" />.</param>
    public ArtifactDownloader
    (
        HttpClient http,
        ArtifactStore store,
        Func<string, long>? freeBytes = null,
        ISourceChainProvider? sources = null,
        Action<string, string>? markBad = null,
        Func<Uri, string?>? lanDenial = null
    )
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _freeBytes = freeBytes ?? RuntimeStatusReader.FreeBytes;
        _sources = sources;
        _markBad = markBad;
        _lanDenial = lanDenial;
    }

    /// <summary>How long a body read may stall before the attempt counts as interrupted (ADR-0040 decision 5).</summary>
    public TimeSpan ReadIdleTimeout { get; init; } = TimeSpan.FromSeconds(25);

    public void Dispose()
    {
        _one.Dispose();
    }

    public async Task<DownloadResult> DownloadAsync
        (VerifiedRelease release, ReleaseArtifact artifact, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(artifact);
        if (!release.Offers(artifact) || !ArtifactStore.SafeNames(artifact) ||
            artifact.Url.Scheme != Uri.UriSchemeHttps)
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.NotOffered,
                 $"{artifact.Kind} {artifact.Version} is not an artifact of the verified manifest"
                );
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_store.TryGetVerified(artifact, ct) is { } cached)
                return new DownloadResult(true, RuntimeErrorCodes.Ok, null, cached, FromCache: true);
            var chain = await ResolveChainAsync(artifact, ct).ConfigureAwait(false);
            if (chain.Count == 0)
                return DownloadResult.Fail
                    (DownloadErrorCodes.NotOffered, "no source can represent " + artifact.Archive);
            if (chain.Count == 1)
            {
                if (_lanDenial?.Invoke(chain[0].Url) is { } singleDenied)
                    return DownloadResult.Fail
                            (singleDenied, "local network is not permitted for " + chain[0].Endpoint.Id)
                        with
                        {
                            Diagnostics = [new SourceDiagnostic(chain[0].Endpoint.Id, singleDenied, null)]
                        };
                return await DownloadCoreAsync(release, artifact, chain[0], true, progress, ct).ConfigureAwait(false);
            }

            var diagnostics = new List<SourceDiagnostic>();
            foreach (var source in chain)
            {
                ct.ThrowIfCancellationRequested();
                if (_lanDenial?.Invoke(source.Url) is { } lanDenied)
                {
                    diagnostics.Add(new SourceDiagnostic(source.Endpoint.Id, lanDenied, null));
                    continue;
                }

                var result = await DownloadCoreAsync
                                     (release, artifact, source, source.Endpoint.IsOfficial, progress, ct)
                                .ConfigureAwait(false);
                if (result.Ok || result.Code == DownloadErrorCodes.Cancelled || IsFatal(result.Code))
                    return result with { Diagnostics = diagnostics };
                if (result.Code == DownloadErrorCodes.Sha256Mismatch)
                    _markBad?.Invoke(source.Endpoint.Id, "SHA256_MISMATCH");
                diagnostics.Add(new SourceDiagnostic(source.Endpoint.Id, result.Code, result.Message));
            }

            return AllSourcesFailed(diagnostics);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return DownloadResult.Fail
                (DownloadErrorCodes.Cancelled, "download cancelled; the partial file is kept and resumes next time");
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Codes that no other source can fix (disk, cache, policy): stop the chain immediately.</summary>
    private static bool IsFatal(string code)
    {
        return code is DownloadErrorCodes.NotOffered or DownloadErrorCodes.InsufficientSpace
                                                     or DownloadErrorCodes.CacheFull or DownloadErrorCodes.WriteFailed;
    }

    private static DownloadResult AllSourcesFailed(List<SourceDiagnostic> diagnostics)
    {
        var detail = string.Join(", ", diagnostics.Select(d => d.SourceId + ": " + d.Code));
        return DownloadResult.Fail
                (
                 DownloadErrorCodes.AllSourcesFailed,
                 "all sources failed: [" + detail + "]"
                ) with
            {
                Diagnostics = diagnostics
            };
    }

    /// <summary>Provider order, then the official source if it is missing; unrepresentable or disabled endpoints are skipped.</summary>
    private async Task<IReadOnlyList<DownloadSource>> ResolveChainAsync(ReleaseArtifact artifact, CancellationToken ct)
    {
        var endpoints = new List<SourceEndpoint>();
        if (_sources is not null)
            try
            {
                endpoints.AddRange(await _sources.GetChainAsync(SourceKind.GitHub, ct).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A selection failure must not block a download: fall back to the official source below.
            }

        var chain = new List<DownloadSource>(endpoints.Count + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in endpoints)
        {
            if (!endpoint.Enabled) continue;
            if (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct) continue;
            if (SourceRoutingPolicy.TryBuildUrl
                    (endpoint, artifact.Url, out var url, out _) && url is not null && seen.Add(url.AbsoluteUri))
                chain.Add(new DownloadSource(endpoint, url));
        }

        if (!chain.Any(s => s.Endpoint.IsOfficial))
        {
            var official = BuiltInSources.GitHub[0];
            if (SourceRoutingPolicy.TryBuildUrl
                    (official, artifact.Url, out var url, out _) && url is not null && seen.Add(url.AbsoluteUri))
                chain.Add(new DownloadSource(official, url));
        }

        return chain;
    }

    /// <summary>A per-attempt budget: the release host gets <paramref name="budget" /> before the API fallback.</summary>
    private static async Task<HttpResponseMessage> SendWithBudgetAsync
        (HttpClient http, HttpRequestMessage request, TimeSpan budget, CancellationToken ct)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(budget);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait
                   (false);
    }

    /// <summary>
    ///     Whether <paramref name="url" /> can continue a partial file: it advertises byte ranges and (when it announces a
    ///     length) the same total size the manifest requires. Failure simply restarts the download from byte 0.
    /// </summary>
    private async Task<bool> CanResumeFromAsync(Uri url, long size, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await SendWithBudgetAsync
                                     (_http, request, GitHubAssetResolver.DirectAttemptTimeout, ct).ConfigureAwait
                                     (false);
            if (!response.IsSuccessStatusCode) return false;
            if (response.Content.Headers.ContentLength is { } length && length != size) return false;
            return response.Headers.AcceptRanges.Any
                (value => string.Equals(value, "bytes", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is HttpRequestException ||
                                  (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    private async Task<DownloadResult> DownloadCoreAsync
    (
        VerifiedRelease release,
        ReleaseArtifact a,
        DownloadSource source,
        bool allowApiFallback,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct
    )
    {
        var part = _store.PartFile(a);
        var journal = _store.ReadJournal(a);
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (journal is null || journal.Sha256 != a.Sha256 || journal.Size != a.Size || have > a.Size)
        {
            _store.DeletePartial(a);
            journal = null;
            have = 0;
        }

        try
        {
            Directory.CreateDirectory(_store.PartialDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return DownloadResult.Fail
                (DownloadErrorCodes.WriteFailed, $"cannot create {_store.PartialDir}: {e.Message}");
        }

        var free = _freeBytes(_store.PartialDir);
        if (free >= 0 && free < a.Size - have + SpaceReserve)
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.InsufficientSpace,
                 $"{a.Archive} needs {a.Size - have} more bytes plus a {SpaceReserve} byte reserve; {free} free"
                );
        if (!_store.MakeRoom(a.Size, a))
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.CacheFull,
                 $"{a.Archive} ({a.Size} bytes) does not fit the update cache ({_store.MaxCacheBytes} bytes)"
                );

        // Resume only bytes this artifact already has; another source's validator is never reused (ADR-0040 decision 5).
        var sameSource = journal is not null
                      && (string.Equals(journal.SourceId, source.Endpoint.Id, StringComparison.Ordinal)
                       || (journal.SourceId is null && journal.Url == source.Url));
        if (have > 0 && !sameSource && !await CanResumeFromAsync(source.Url, a.Size, ct).ConfigureAwait(false))
            have = 0;

        var resumed = have > 0;
        if (have == a.Size)
        {
            resumed = true; // complete on disk already (killed after the last byte): just verify below
        }
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            if (have > 0)
            {
                request.Headers.Range = new RangeHeaderValue(have, null);
                if (sameSource && (journal!.ETag ?? journal.LastModified) is { } validator)
                    request.Headers.TryAddWithoutValidation("If-Range", validator);
            }
            else
            {
                have = 0;
            }

            HttpResponseMessage response;
            try
            {
                response = await SendWithBudgetAsync
                               (_http, request, GitHubAssetResolver.DirectAttemptTimeout, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException ||
                                      (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // ADR-0022 amendment: the canonical host may be unreachable while api.github.com answers. Only a fresh
                // download falls back (a resume keeps its Range/validator against the original URL).
                var viaApi = allowApiFallback && have == 0
                                 ? await GitHubAssetResolver.ResolveAsync(_http, a.Url, ct).ConfigureAwait(false)
                                 : null;
                if (viaApi is null)
                    return DownloadResult.Fail(DownloadErrorCodes.HttpFailed, $"{a.Url.Host}: {e.Message}");
                using var retry = new HttpRequestMessage(HttpMethod.Get, viaApi);
                GitHubAssetResolver.UseAssetMediaType(retry);
                try
                {
                    response = await _http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait
                                   (false);
                }
                catch (Exception e2) when (e2 is HttpRequestException ||
                                           (e2 is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    return DownloadResult.Fail
                        (
                         DownloadErrorCodes.HttpFailed,
                         $"{a.Url.Host}: {e2.Message} (api.github.com fallback also failed)"
                        );
                }
            }

            using (response)
            {
                if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
                    return DownloadResult.Fail
                        (DownloadErrorCodes.InsecureRedirect, $"redirected off https: {final.Scheme}://{final.Host}");
                long offset;
                if (response.StatusCode == HttpStatusCode.PartialContent && have > 0)
                {
                    var range = response.Content.Headers.ContentRange;
                    if (range is not { HasRange: true, From: { } from } || from != have || range.Length != a.Size)
                    {
                        _store.DeletePartial(a);
                        return DownloadResult.Fail
                            (
                             DownloadErrorCodes.SizeMismatch,
                             $"Content-Range {range} does not continue byte {have} of {a.Size}"
                            );
                    }

                    offset = have;
                    resumed = true;
                }
                else if (response.StatusCode == HttpStatusCode.OK)
                {
                    offset = 0; // full body: range ignored or the entity changed (If-Range) -> start over
                    resumed = false;
                }
                else
                {
                    return DownloadResult.Fail
                        (DownloadErrorCodes.HttpFailed, $"{a.Url}: HTTP {(int)response.StatusCode}");
                }

                if (response.Content.Headers.ContentLength is { } len && len != a.Size - offset)
                {
                    _store.DeletePartial(a);
                    return DownloadResult.Fail
                        (
                         DownloadErrorCodes.SizeMismatch,
                         $"server announces {len} bytes, the manifest needs {a.Size - offset} more"
                        );
                }

                // Journal first: a process killed mid-stream resumes from what is on disk.
                _store.WriteJournal
                    (
                     new DownloadJournal
                         (
                          a.Sha256, a.Size, source.Url,
                          response.Headers.ETag?.ToString(),
                          response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture),
                          source.Endpoint.Id
                         )
                    );
                var r = await CopyAsync(response, part, offset, a, progress, ct).ConfigureAwait(false);
                if (r is not null)
                {
                    if (r.Code == DownloadErrorCodes.SizeMismatch)
                        _store.DeletePartial(a); // an oversized body is not a prefix of anything: no resume
                    return r;
                }
            }
        }

        // The whole file, from disk: whatever was resumed, appended or left over is checked as one.
        if (!ArtifactStore.Matches(part, a, ct))
        {
            _store.DeletePartial(a);
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.Sha256Mismatch, $"{a.Archive} does not match the manifest's SHA-256 / size; deleted"
                );
        }

        try
        {
            return new DownloadResult(true, RuntimeErrorCodes.Ok, null, _store.Promote(a, release), resumed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return DownloadResult.Fail(DownloadErrorCodes.WriteFailed, $"cannot store the verified file: {e.Message}");
        }
    }

    /// <summary>
    ///     Streams the body to <paramref name="part" /> at <paramref name="offset" />; null when the expected size was
    ///     reached.
    /// </summary>
    private async Task<DownloadResult?> CopyAsync
    (
        HttpResponseMessage response,
        string part,
        long offset,
        ReleaseArtifact a,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct
    )
    {
        var received = offset;
        try
        {
            var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                var fs = new FileStream
                    (part, offset == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None, 1 << 16);
                await using (fs.ConfigureAwait(false))
                {
                    fs.SetLength(offset); // drop anything beyond the agreed offset
                    fs.Seek(offset, SeekOrigin.Begin);
                    var buffer = new byte[1 << 16];
                    // The idle watchdog is re-armed before every read: a stalled stream fails, a slow one does not.
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    while (true)
                    {
                        idle.CancelAfter(ReadIdleTimeout);
                        int n;
                        try
                        {
                            n = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), idle.Token).ConfigureAwait
                                    (false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            return DownloadResult.Fail
                                (
                                 DownloadErrorCodes.Incomplete,
                                 $"{a.Archive}: no data for {ReadIdleTimeout.TotalSeconds:F0} s after {received} of {a.Size} bytes; resumes next time"
                                );
                        }

                        if (n <= 0) break;
                        if (received + n > a.Size)
                            return DownloadResult.Fail
                                (
                                 DownloadErrorCodes.SizeMismatch,
                                 $"{a.Archive}: more than the manifest's {a.Size} bytes"
                                );
                        await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        received += n;
                        progress?.Report(new DownloadProgress(a.Archive, received, a.Size));
                    }

                    await fs.FlushAsync(ct).ConfigureAwait(false);
                    fs.Flush(true);
                }
            }
        }
        catch (HttpRequestException e)
        {
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.Incomplete,
                 $"{a.Archive}: connection lost after {received} of {a.Size} bytes ({e.Message}); resumes next time"
                );
        }
        catch (IOException e) when (e is not FileNotFoundException)
        {
            return DownloadResult.Fail
                (
                 received < a.Size ? DownloadErrorCodes.Incomplete : DownloadErrorCodes.WriteFailed,
                 $"{a.Archive}: stopped after {received} of {a.Size} bytes ({e.Message}); resumes next time"
                );
        }
        catch (UnauthorizedAccessException e)
        {
            return DownloadResult.Fail(DownloadErrorCodes.WriteFailed, $"{a.Archive}: {e.Message}");
        }

        if (received < a.Size)
            return DownloadResult.Fail
                (
                 DownloadErrorCodes.Incomplete,
                 $"{a.Archive}: connection ended after {received} of {a.Size} bytes; resumes next time"
                );
        return null;
    }
}
