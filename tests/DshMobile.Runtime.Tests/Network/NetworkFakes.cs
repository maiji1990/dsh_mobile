#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Network;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;

#endregion

namespace DshMobile.Runtime.Tests.Network;

/// <summary>Records what the prober actually sent (method, URL, headers) and returns a scripted response.</summary>
internal sealed class ScriptedHandler(Func<SeenRequest, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<SeenRequest> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers) headers[header.Key] = string.Join(",", header.Value);
        var seen = new SeenRequest(request.Method.Method, request.RequestUri?.AbsoluteUri ?? "", headers);
        Requests.Add(seen);
        var response = respond(seen);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }

    public static HttpResponseMessage Json(int status = 200, string type = "application/json", long? length = 2)
    {
        var content = new ByteArrayContent([123, 125]);
        content.Headers.TryAddWithoutValidation("Content-Type", type);
        if (length is { } l) content.Headers.ContentLength = l;
        return new HttpResponseMessage((HttpStatusCode)status) { Content = content };
    }

    public static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.Absolute);
        return response;
    }

    public static HttpResponseMessage Empty(int status)
    {
        var content = new ByteArrayContent([]);
        content.Headers.ContentLength = 0;
        return new HttpResponseMessage((HttpStatusCode)status) { Content = content };
    }
}

internal sealed record SeenRequest(string Method, string Url, IReadOnlyDictionary<string, string> Headers);

internal sealed class ThrowingHandler(Exception error) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        return Task.FromException<HttpResponseMessage>(error);
    }

    public static HttpRequestException Dns()
    {
        return new HttpRequestException("no host", new SocketException((int)SocketError.HostNotFound));
    }

    public static HttpRequestException Tls()
    {
        return new HttpRequestException("bad cert", new AuthenticationException("cert"));
    }
}

/// <summary>A prober whose answers (and timing) a test controls.</summary>
internal sealed class FakeProber : ISourceProber
{
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly Dictionary<string, ProbeResult> _fixed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource<ProbeResult>> _gates = new(StringComparer.Ordinal);

    /// <summary>
    ///     Every probed endpoint id, in call order, as a snapshot. <see cref="SourceSelectionService" /> probes the sources of
    ///     one kind in parallel, so a plain <see cref="List{T}" /> would silently lose records (flaky exact-count asserts).
    /// </summary>
    public IReadOnlyList<string> Calls => _calls.ToArray();

    public Func<SourceEndpoint, ProbeResult>? Answer { get; set; }

    public Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct)
    {
        _calls.Enqueue(endpoint.Id);
        if (_gates.TryGetValue(endpoint.Id, out var gate)) return gate.Task;
        if (_fixed.TryGetValue(endpoint.Id, out var result)) return Task.FromResult(result);
        if (Answer is not null) return Task.FromResult(Answer(endpoint));
        return Task.FromResult(ProbeResultOf(endpoint.Id, 50, true) with { Endpoint = endpoint });
    }

    public FakeProber Returns(string id, int latencyMs, bool reachable = true)
    {
        _fixed[id] = ProbeResultOf(id, latencyMs, reachable);
        return this;
    }

    public TaskCompletionSource<ProbeResult> Gate(string id)
    {
        var tcs = new TaskCompletionSource<ProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _gates[id] = tcs;
        return tcs;
    }

    public static ProbeResult ProbeResultOf(string id, int latencyMs, bool reachable = true)
    {
        return new ProbeResult
            (
             new SourceEndpoint(id, id, SourceKind.Npm, "https://example.invalid/", SourceRouteMode.Direct),
             reachable,
             latencyMs,
             reachable ? 200 : null,
             reachable ? ProbeCodes.Ok : ProbeCodes.Timeout,
             DateTimeOffset.UnixEpoch
            );
    }
}

/// <summary>An isolated files dir for stores.</summary>
internal sealed class TempFiles : IDisposable
{
    public TempFiles()
    {
        Dir = Directory.CreateTempSubdirectory("dshm-net-").FullName;
    }

    public string Dir { get; }

    public RuntimeLayout Layout => new(Dir, Path.Combine(Dir, "cache"), Path.Combine(Dir, "native"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, true);
        }
        catch (IOException)
        {
        }
    }
}
