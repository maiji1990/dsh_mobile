using System.Net;
using System.Net.Sockets;
using System.Text;
using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

/// <summary>
///     门户导出策略回归：覆盖导航与下载归类、导出文件名规范化，以及导出成功、空间不足、
///     下载中断、跨源重定向拒绝、取消选择器和页面销毁等路径。
/// </summary>
public sealed class PortalExportPolicyTests
{
    private const int Port = 4231;
    private const string LaunchToken = "launch-token-secret-123";
    private const string UpstreamCookieValue = "dsh-auth-test=upstream-cookie-secret";
    private const string UpstreamSetCookie = UpstreamCookieValue + "; Path=/; HttpOnly";

    private static readonly WebGeneration Active = new(1, 1);
    private static readonly string Crlf = string.Concat((char)13, (char)10);

    [Fact]
    public void ClassifyNavigationOrDownload_CoversExportsExternalLinksRejectedSchemesPopupsAndGenerations()
    {
        var origin = FormattableString.Invariant($"http://127.0.0.1:{Port}");
        var markdown = origin + "/api/session.markdown?sessionId=abc_1";
        var zip = origin + "/api/session.export?sessionId=abc-1&includeDescendants=true";

        var trustedMarkdown = Classify(markdown);
        Assert.Equal(PortalNavigationOrDownloadCategory.TrustedExport, trustedMarkdown.Category);
        Assert.Equal("PORTAL_EXPORT_TRUSTED", trustedMarkdown.ReasonCode);
        Assert.Equal("text/markdown", trustedMarkdown.ExportMime);

        var trustedZip = Classify(zip);
        Assert.Equal(PortalNavigationOrDownloadCategory.TrustedExport, trustedZip.Category);
        Assert.Equal("PORTAL_EXPORT_TRUSTED", trustedZip.ReasonCode);
        Assert.Equal("application/zip", trustedZip.ExportMime);

        var external = Classify("https://example.org/docs");
        Assert.Equal(PortalNavigationOrDownloadCategory.ExternalHttpConfirm, external.Category);
        Assert.Equal("PORTAL_EXTERNAL_CONFIRM", external.ReasonCode);

        foreach (var raw in new[]
                 {
                     "https://example.org/docs?token=abc",
                     "https://example.org/docs?nonce=abc",
                     "https://user@example.org/docs",
                     "http://example.org/docs",
                     FormattableString.Invariant($"http://127.0.0.1:{Port + 1}/api/session.markdown?sessionId=abc_1"),
                     origin + "/settings",
                     origin + "/api/session.export?sessionId=abc-1&includeDescendants=false"
                 })
        {
            var decision = Classify(raw);
            Assert.Equal(PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture, decision.Category);
            Assert.Equal("PORTAL_UNTRUSTED_OR_DISALLOWED", decision.ReasonCode);
        }

        var blob = Classify("blob:http://127.0.0.1:4231/not-allowed");
        Assert.Equal(PortalNavigationOrDownloadCategory.RejectedBlobOrData, blob.Category);
        Assert.Equal("PORTAL_EXPORT_BLOB_UNSUPPORTED", blob.ReasonCode);

        foreach (var raw in new[]
                 {
                     "data:text/html,hello",
                     "javascript:alert(1)",
                     "file:///etc/passwd",
                     "content://provider/item",
                     "intent://scan#Intent;end"
                 })
        {
            var decision = Classify(raw);
            Assert.Equal(PortalNavigationOrDownloadCategory.RejectedBlobOrData, decision.Category);
            Assert.Equal("PORTAL_SCHEME_REJECTED", decision.ReasonCode);
        }

        var popup = PortalExportPolicy.ClassifyNavigationOrDownload(markdown, Port, Active, Active, true, true);
        Assert.Equal(PortalNavigationOrDownloadCategory.RejectedNewWindow, popup.Category);
        Assert.Equal("PORTAL_POPUP_REJECTED", popup.ReasonCode);
        Assert.False(string.IsNullOrWhiteSpace(popup.RejectionHint));
        Assert.DoesNotContain("诊断", popup.RejectionHint!, StringComparison.Ordinal);

        var externalLogin = Classify(
            "https://auth.deepseek.com/oauth2/authorize?client_id=dsh_app" +
            "&redirect_uri=http%3A%2F%2F127.0.0.1%3A3456%2Fcallback" +
            "&response_type=code&state=xyz_123");
        Assert.Equal(PortalNavigationOrDownloadCategory.ExternalHttpConfirm, externalLogin.Category);
        Assert.Equal("PORTAL_EXTERNAL_CONFIRM", externalLogin.ReasonCode);

        foreach (var raw in new[]
                 {
                     "https://example.org/auth?access_token=secret123",
                     "https://example.org/auth?token=secret123",
                     "https://example.org/auth?state=%ZZ"
                 })
        {
            var decision = Classify(raw);
            Assert.Equal(PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture, decision.Category);
            Assert.Equal("PORTAL_UNTRUSTED_OR_DISALLOWED", decision.ReasonCode);
        }

        var noGesture = PortalExportPolicy.ClassifyNavigationOrDownload(
            "https://example.org/docs", Port, Active, Active, false, false);
        Assert.Equal(PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture, noGesture.Category);
        Assert.Equal("PORTAL_USER_GESTURE_REQUIRED", noGesture.ReasonCode);

        var noGestureExport = PortalExportPolicy.ClassifyNavigationOrDownload(
            markdown, Port, Active, Active, false, false);
        Assert.Equal(PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture, noGestureExport.Category);
        Assert.Equal("PORTAL_USER_GESTURE_REQUIRED", noGestureExport.ReasonCode);

        foreach (var (bound, current) in new[]
                 {
                     (new WebGeneration(1, 1), new WebGeneration(2, 1)),
                     (new WebGeneration(1, 1), new WebGeneration(1, 2)),
                     (default, default),
                     (Active, default)
                 })
        {
            var decision = PortalExportPolicy.ClassifyNavigationOrDownload(
                markdown, Port, bound, current, true, false);
            Assert.Equal(PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture, decision.Category);
            Assert.Equal("PORTAL_GENERATION_MISMATCH", decision.ReasonCode);
        }
    }

    [Fact]
    public void SanitizeAndResolveUniqueExportFilename_PreventsTraversalAndSilentOverwrite()
    {
        Assert.Equal("evil.zip", PortalTransfer.SanitizeExportFilename("../../evil.zip", "application/zip"));
        Assert.Equal("evil.zip", PortalTransfer.SanitizeExportFilename("../../evil.zip"));

        var windowsPath = "C:" + (char)92 + "temp" + (char)92 + "note.md";
        Assert.Equal("note.md", PortalTransfer.SanitizeExportFilename(windowsPath, "text/markdown"));
        Assert.Equal("note.md", PortalTransfer.SanitizeExportFilename(windowsPath));

        Assert.Equal("中文会话.zip", PortalTransfer.SanitizeExportFilename("中文 会话!@#.zip", "application/zip"));
        Assert.Equal("中文会话.zip", PortalTransfer.SanitizeExportFilename("中文 会话!@#.zip"));
        Assert.Equal("DSH-session.md", PortalTransfer.SanitizeExportFilename("...md", "text/markdown"));
        Assert.Equal("DSH-session.md", PortalTransfer.SanitizeExportFilename("...md"));
        Assert.Equal("DSH-session.md", PortalTransfer.SanitizeExportFilename(null, "text/markdown"));

        Assert.Equal("report.md", PortalTransfer.SanitizeExportFilename("report.zip", "text/markdown"));
        Assert.Equal("report.zip", PortalTransfer.SanitizeExportFilename("report.md", "application/zip"));
        Assert.Equal("report.zip", PortalTransfer.SanitizeExportFilename("report.bin", "application/zip"));
        Assert.Equal("report.md", PortalTransfer.SanitizeExportFilename("report.bin"));

        Assert.Equal
        (
            "DSH-session (2).zip",
            PortalTransfer.ResolveUniqueExportFilename
            (
                "DSH-session.zip",
                ["DSH-session.zip", "dsh-session (1).zip"],
                "application/zip"
            )
        );
        Assert.Equal
        (
            "evil (1).zip",
            PortalTransfer.ResolveUniqueExportFilename("../../evil.zip", ["EVIL.ZIP"], "application/zip")
        );
    }

    [Fact]
    public async Task ExportAsync_NormalAndDiskFullOrInterruptedStream_PropagatesErrorWithZeroTempLeftover()
    {
        var newline = Environment.NewLine;
        var markdown = Encoding.UTF8.GetBytes("# 会话导出" + newline + newline + "正文内容" + newline);
        var largeMarkdown = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("# 大文件" + newline, 16000)));
        var zip = BuildZipBytes();

        await using var upstream = new FakeUpstream(async (method, target, stream, ct) =>
        {
            if (IsLaunchRedeem(method, target))
            {
                await WriteResponseAsync(
                    stream, 303, "See Other",
                    ["Location: /", "Set-Cookie: " + UpstreamSetCookie], [], ct);
                return;
            }

            if (target.StartsWith("/api/session.markdown?sessionId=md-normal", StringComparison.Ordinal))
            {
                await WriteResponseAsync(
                    stream, 200, "OK",
                    ["Content-Type: text/markdown; charset=utf-8"], markdown, ct);
                return;
            }

            if (target.StartsWith("/api/session.export?sessionId=zip-normal", StringComparison.Ordinal))
            {
                await WriteResponseAsync(
                    stream, 200, "OK",
                    ["Content-Type: application/zip"], zip, ct);
                return;
            }

            if (target.StartsWith("/api/session.markdown?sessionId=large-markdown", StringComparison.Ordinal))
            {
                await WriteResponseAsync(
                    stream, 200, "OK",
                    ["Content-Type: text/markdown; charset=utf-8"], largeMarkdown, ct);
                return;
            }

            if (target.StartsWith("/api/session.markdown?sessionId=broken-length", StringComparison.Ordinal))
            {
                var head = "HTTP/1.1 200 OK" + Crlf +
                           "Content-Type: text/markdown; charset=utf-8" + Crlf +
                           "Content-Length: 2048" + Crlf +
                           "Connection: close" + Crlf + Crlf;
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(new string('a', 128)), ct);
                await stream.FlushAsync(ct);
                return;
            }

            await WriteResponseAsync(
                stream, 404, "Not Found",
                ["Content-Type: text/plain; charset=utf-8"], Encoding.ASCII.GetBytes("missing"), ct);
        });

        using var proxy = CreateProxy(upstream.Port);
        var port = await RedeemAsync(proxy);
        var origin = FormattableString.Invariant($"http://127.0.0.1:{port}");
        var markdownUrl = origin + "/api/session.markdown?sessionId=md-normal";
        var zipUrl = origin + "/api/session.export?sessionId=zip-normal&includeDescendants=true";
        var largeUrl = origin + "/api/session.markdown?sessionId=large-markdown";
        var brokenUrl = origin + "/api/session.markdown?sessionId=broken-length";

        var working = Directory.CreateTempSubdirectory("dshm-export-");
        try
        {
            var markdownResult = await ExportToTempAndReadAsync(proxy, markdownUrl, Active, working.FullName);
            Assert.Equal(markdown, markdownResult);

            var zipResult = await ExportToTempAndReadAsync(proxy, zipUrl, Active, working.FullName);
            Assert.Equal(zip, zipResult);
            Assert.Equal(new byte[] { 0x50, 0x4B, 0x03, 0x04 }, zipResult[..4]);
            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));
            AssertUpstreamOnlyReceivesDshAuthCookie(upstream, "/api/session.markdown", "/api/session.export");
            AssertNoCredentialLeakToUpstream(upstream);

            // 空间不足模拟：首次写入后抛磁盘已满异常，必须原样传播。
            var diskFull = new DiskFullAfterFirstWriteStream();
            var diskFullError = await Assert.ThrowsAsync<IOException>(() =>
                proxy.ExportAsync(largeUrl, Active, diskFull, default));
            Assert.Contains("No space left on device", diskFullError.Message, StringComparison.Ordinal);
            Assert.True(diskFull.Writes >= 2, $"期望首次写入成功后再次写入失败，实际写入次数：{diskFull.Writes}");
            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));

            // 上游声明 2048 字节却只发送 128 字节后断开，导出必须明确失败且无临时残留。
            var brokenError = await CaptureAsync(() =>
                ExportToTempAndReadAsync(proxy, brokenUrl, Active, working.FullName));
            Assert.NotNull(brokenError);
            Assert.True(
                brokenError is IOException or HttpRequestException,
                $"实际异常：{brokenError.GetType().Name}");
            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));

            // 复制源读取中断必须抛出 IOException。
            await Assert.ThrowsAsync<IOException>(() =>
                PortalTransfer.CopyAsync(
                    new InterruptedReadStream(markdown), Stream.Null, "text/markdown",
                    PortalTransfer.ExportLimit, default));
            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));
        }
        finally
        {
            TryDeleteDirectory(working.FullName);
        }
    }

    [Fact]
    public async Task ExportAsync_RejectsUpstreamCrossOriginRedirectWithoutLeakingCredentialsOrCookies()
    {
        var outsideListener = new TcpListener(IPAddress.Loopback, 0);
        outsideListener.Start();
        var outsidePort = ((IPEndPoint)outsideListener.LocalEndpoint).Port;
        var outsideCount = new int[1];
        var outsideStop = new CancellationTokenSource();
        var outsideAccept = Task.Run(async () =>
        {
            try
            {
                while (!outsideStop.IsCancellationRequested)
                {
                    var client = await outsideListener.AcceptTcpClientAsync(outsideStop.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref outsideCount[0]);
                    client.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException)
            {
            }
        });

        try
        {
            await using var upstream = new FakeUpstream(async (method, target, stream, ct) =>
            {
                if (IsLaunchRedeem(method, target))
                {
                    await WriteResponseAsync(
                        stream, 303, "See Other",
                        ["Location: /", "Set-Cookie: " + UpstreamSetCookie], [], ct);
                    return;
                }

                if (target.StartsWith("/api/session.export?sessionId=redirect-local", StringComparison.Ordinal))
                {
                    var location = FormattableString.Invariant(
                        $"http://127.0.0.1:{outsidePort}/steal?token=leak");
                    await WriteResponseAsync(
                        stream, 302, "Found",
                        ["Location: " + location, "Set-Cookie: leak=1"], [], ct);
                    return;
                }

                if (target.StartsWith("/api/session.export?sessionId=redirect-remote-303", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(
                        stream, 303, "See Other",
                        ["Location: https://outside.invalid/steal?token=leak", "Set-Cookie: leak=1"], [], ct);
                    return;
                }

                if (target.StartsWith("/api/session.export?sessionId=redirect-remote", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(
                        stream, 302, "Found",
                        ["Location: https://outside.invalid/steal?token=leak", "Set-Cookie: leak=1"], [], ct);
                    return;
                }

                await WriteResponseAsync(
                    stream, 404, "Not Found",
                    ["Content-Type: text/plain; charset=utf-8"], Encoding.ASCII.GetBytes("missing"), ct);
            });

            using var proxy = CreateProxy(upstream.Port);
            var port = await RedeemAsync(proxy);
            var origin = FormattableString.Invariant($"http://127.0.0.1:{port}");
            var localRedirect = origin + "/api/session.export?sessionId=redirect-local&includeDescendants=true";
            var remoteRedirect = origin + "/api/session.export?sessionId=redirect-remote&includeDescendants=true";
            var remoteRedirect303 = origin + "/api/session.export?sessionId=redirect-remote-303&includeDescendants=true";

            var first = await Assert.ThrowsAsync<InvalidDataException>(() =>
                proxy.ExportAsync(localRedirect, Active, Stream.Null, default));
            Assert.Equal("PORTAL_EXPORT_DENIED", first.Message);

            var second = await Assert.ThrowsAsync<InvalidDataException>(() =>
                proxy.ExportAsync(remoteRedirect, Active, Stream.Null, default));
            Assert.Equal("PORTAL_EXPORT_DENIED", second.Message);

            var third = await Assert.ThrowsAsync<InvalidDataException>(() =>
                proxy.ExportAsync(remoteRedirect303, Active, Stream.Null, default));
            Assert.Equal("PORTAL_EXPORT_DENIED", third.Message);

            await Task.Delay(200);
            Assert.Equal(0, Volatile.Read(ref outsideCount[0]));
            AssertUpstreamOnlyReceivesDshAuthCookie(upstream, "/api/session.export");
            AssertNoCredentialLeakToUpstream(upstream);
        }
        finally
        {
            await outsideStop.CancelAsync().ConfigureAwait(false);
            outsideListener.Stop();
            await outsideAccept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            outsideStop.Dispose();
        }
    }

    [Fact]
    public async Task ExportAsync_CancelPickerAndPageTeardown_StopImmediatelyAndLeaveZeroTempFiles()
    {
        var markdown = Encoding.UTF8.GetBytes("# 回复" + Environment.NewLine + Environment.NewLine + "内容");
        var stallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var upstream = new FakeUpstream(async (method, target, stream, ct) =>
        {
            if (IsLaunchRedeem(method, target))
            {
                await WriteResponseAsync(
                    stream, 303, "See Other",
                    ["Location: /", "Set-Cookie: " + UpstreamSetCookie], [], ct);
                return;
            }

            if (target.StartsWith("/api/session.markdown?sessionId=stall-export", StringComparison.Ordinal))
            {
                stallStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return;
            }

            if (target.StartsWith("/api/session.markdown?sessionId=plain-export", StringComparison.Ordinal))
            {
                await WriteResponseAsync(
                    stream, 200, "OK",
                    ["Content-Type: text/markdown; charset=utf-8"], markdown, ct);
                return;
            }

            await WriteResponseAsync(
                stream, 404, "Not Found",
                ["Content-Type: text/plain; charset=utf-8"], Encoding.ASCII.GetBytes("missing"), ct);
        });

        using var proxy = CreateProxy(upstream.Port);
        var port = await RedeemAsync(proxy);
        var origin = FormattableString.Invariant($"http://127.0.0.1:{port}");
        var stallUrl = origin + "/api/session.markdown?sessionId=stall-export";
        var plainUrl = origin + "/api/session.markdown?sessionId=plain-export";

        var working = Directory.CreateTempSubdirectory("dshm-export-");
        try
        {
            // 已取消的令牌必须立即触发取消异常。
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    proxy.ExportAsync(plainUrl, Active, Stream.Null, canceled.Token));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    PortalTransfer.CopyAsync(
                        new MemoryStream(markdown), Stream.Null, "text/markdown",
                        PortalTransfer.ExportLimit, canceled.Token));
            }

            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));

            // 选择器取消必须单次结算 null。
            var coordinator = new PortalChooserCoordinator();
            var settlements = new List<string?>();
            Assert.True(coordinator.TryBegin(42, Active, settlements.Add));
            coordinator.Cancel();
            coordinator.Cancel();
            Assert.False(coordinator.HasPending);
            Assert.Single(settlements);
            Assert.Null(settlements[0]);

            // 导出挂起后模拟页面销毁，进行中的导出必须立刻终止。
            using var exportCts = new CancellationTokenSource();
            var exportTask = ExportToTempAndReadAsync(proxy, stallUrl, Active, working.FullName, exportCts.Token);
            await stallStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            proxy.RevokeAll();

            var error = await CaptureAsync(() => exportTask.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.NotNull(error);
            Assert.False(error is TimeoutException, $"导出等待超时：{error}");
            Assert.True(
                error is InvalidOperationException or OperationCanceledException or IOException or HttpRequestException or InvalidDataException,
                $"实际异常：{error.GetType().Name}");

            await exportCts.CancelAsync().ConfigureAwait(false);
            await CaptureAsync(() => exportTask).ConfigureAwait(false);
            Assert.Empty(Directory.EnumerateFileSystemEntries(working.FullName));

            // 门户已吊销后，再次导出必须立即报告陈旧代次。
            var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                proxy.ExportAsync(plainUrl, Active, Stream.Null, default));
            Assert.Equal("PORTAL_STALE", stale.Message);
        }
        finally
        {
            TryDeleteDirectory(working.FullName);
        }
    }

    private static PortalExportDecision Classify(string raw)
    {
        return PortalExportPolicy.ClassifyNavigationOrDownload(raw, Port, Active, Active, true, false);
    }

    private static LoopbackPortalProxy CreateProxy(int upstreamPort)
    {
        return new LoopbackPortalProxy
        (
            () => upstreamPort,
            new TestTokenSource(LaunchToken),
            () => true,
            generation: () => Active
        )
        {
            Restricted = true
        };
    }

    private static async Task<int> RedeemAsync(LoopbackPortalProxy proxy)
    {
        var launch = proxy.TryIssueLaunchUri()!;
        Assert.NotNull(launch);
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false
        };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(launch).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        return launch.Port;
    }

    private static async Task<byte[]> ExportToTempAndReadAsync(
        LoopbackPortalProxy proxy, string raw, WebGeneration bound, string directory,
        CancellationToken ct = default)
    {
        var path = Path.Combine(directory, "export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await proxy.ExportAsync(raw, bound, file, ct).ConfigureAwait(false);
            }

            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private static void AssertUpstreamOnlyReceivesDshAuthCookie(FakeUpstream upstream, params string[] paths)
    {
        var exportRequests = upstream.Requests
            .Where(request => paths.Any(path => request.Target.StartsWith(path, StringComparison.Ordinal)))
            .ToArray();
        Assert.NotEmpty(exportRequests);
        foreach (var request in exportRequests)
        {
            Assert.True(request.Headers.TryGetValue("Cookie", out var cookie), $"缺少 Cookie：{request.Target}");
            Assert.Equal(UpstreamCookieValue, cookie);
            Assert.StartsWith("dsh-auth-", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("__dshmobile_portal", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain(LaunchToken, cookie, StringComparison.Ordinal);
            Assert.False(request.Headers.ContainsKey("Authorization"));
        }
    }

    private static void AssertNoCredentialLeakToUpstream(FakeUpstream upstream)
    {
        foreach (var request in upstream.Requests)
        {
            Assert.False(request.Headers.ContainsKey("Authorization"));
            foreach (var value in request.Headers.Values)
            {
                Assert.DoesNotContain("__dshmobile_portal", value, StringComparison.Ordinal);
                Assert.DoesNotContain(LaunchToken, value, StringComparison.Ordinal);
            }
        }
    }

    private static byte[] BuildZipBytes()
    {
        // ZIP 魔数由 ASCII 字节 P、K 与 0x03、0x04 组成。
        var head = new byte[] { 0x50, 0x4B, 0x03, 0x04 };
        var bytes = new byte[head.Length + 6];
        head.CopyTo(bytes, 0);
        bytes[head.Length] = 0x14;
        bytes[head.Length + 1] = 0x00;
        bytes[head.Length + 2] = 0x00;
        bytes[head.Length + 3] = 0x00;
        bytes[head.Length + 4] = 0x08;
        bytes[head.Length + 5] = 0x00;
        return bytes;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsLaunchRedeem(string method, string target)
    {
        return method == "GET" && target.StartsWith("/?token=", StringComparison.Ordinal);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, int status, string reason, string[] headers, byte[] body, CancellationToken ct)
    {
        var builder = new StringBuilder();
        builder.Append(FormattableString.Invariant($"HTTP/1.1 {status} {reason}")).Append(Crlf);
        builder.Append(FormattableString.Invariant($"Content-Length: {body.Length}")).Append(Crlf);
        builder.Append("Connection: close").Append(Crlf);
        foreach (var header in headers) builder.Append(header).Append(Crlf);
        builder.Append(Crlf);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct).ConfigureAwait(false);
        if (body.Length > 0) await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private sealed class TestTokenSource(string? token) : IDshTokenSource
    {
        private readonly string? _token = token;
        private readonly long _revision = token is null ? 0 : 1;

        public string? Token => _token;

        public long? TokenRevision => _token is null ? null : _revision;

        public event EventHandler? TokenChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class FakeUpstream : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, string, NetworkStream, CancellationToken, Task> _handler;
        private readonly List<Task> _clients = [];
        private readonly List<CapturedRequest> _requests = [];
        private readonly object _gate = new();
        private readonly Task _acceptTask;

        public FakeUpstream(Func<string, string, NetworkStream, CancellationToken, Task> handler)
        {
            _handler = handler;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public IReadOnlyList<CapturedRequest> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            await _acceptTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Task[] clients;
            lock (_gate)
            {
                clients = [.. _clients];
            }

            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    tcp.NoDelay = true;
                    var task = HandleClientAsync(tcp);
                    lock (_gate)
                    {
                        _clients.Add(task);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException)
            {
            }
        }

        private async Task HandleClientAsync(TcpClient tcp)
        {
            using (tcp)
            {
                try
                {
                    await using var stream = tcp.GetStream();
                    var head = await ReadHeadAsync(stream, _cts.Token).ConfigureAwait(false);
                    if (head is null) return;
                    var end = head.IndexOf(Crlf, StringComparison.Ordinal);
                    var requestLine = end >= 0 ? head[..end] : head;
                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2) return;
                    var headers = ParseHeaders(head);
                    lock (_gate)
                    {
                        _requests.Add(new CapturedRequest(parts[0], parts[1], headers));
                    }

                    await _handler(parts[0], parts[1], stream, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                catch (SocketException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[64 * 1024];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
                if (read == 0) return null;
                var previous = total;
                total += read;
                for (var i = Math.Max(0, previous - 3); i + 3 < total; i++)
                {
                    if (buffer[i] == 13 && buffer[i + 1] == 10 &&
                        buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    {
                        return Encoding.ASCII.GetString(buffer, 0, i + 4);
                    }
                }
            }

            return null;
        }

        private static Dictionary<string, string> ParseHeaders(string head)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var lines = head.Split(Crlf);
            for (var index = 1; index < lines.Length; index++)
            {
                var colon = lines[index].IndexOf(':');
                if (colon <= 0) continue;
                var name = lines[index][..colon].Trim();
                var value = lines[index][(colon + 1)..].Trim();
                if (name.Length == 0) continue;
                headers[name] = headers.TryGetValue(name, out var existing) ? existing + "; " + value : value;
            }

            return headers;
        }
    }

    private sealed record CapturedRequest(string Method, string Target, Dictionary<string, string> Headers);

    private sealed class DiskFullAfterFirstWriteStream : Stream
    {
        private int _writes;

        public int Writes => Volatile.Read(ref _writes);

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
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
            if (Interlocked.Increment(ref _writes) > 1)
                throw new IOException("No space left on device");
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _writes) > 1)
                return ValueTask.FromException(new IOException("No space left on device"));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class InterruptedReadStream(byte[] firstChunk) : Stream
    {
        private bool _served;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadCore(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            return ReadCore(buffer);
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return ValueTask.FromResult(ReadCore(buffer.Span));
            }
            catch (Exception error)
            {
                return ValueTask.FromException<int>(error);
            }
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

        private int ReadCore(Span<byte> destination)
        {
            if (!_served)
            {
                _served = true;
                var take = Math.Min(destination.Length, firstChunk.Length);
                firstChunk.AsSpan(0, take).CopyTo(destination);
                return take;
            }

            throw new IOException("读取流中断");
        }
    }
}
