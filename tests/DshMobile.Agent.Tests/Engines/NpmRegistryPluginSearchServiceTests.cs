#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

#endregion

namespace DshMobile.Agent.Tests.Engines;

public sealed class NpmRegistryPluginSearchServiceTests
{
    [Fact]
    public async Task SearchAsync_ParsesValidPackages_FiltersInvalidNames_SanitizesUrlsAndSecrets()
    {
        Uri? capturedUri = null;
        var payload = """
                      {
                        "total": 42,
                        "objects": [
                          {
                            "package": {
                              "name": "@deepseek-ai/dsh-timer",
                              "version": "1.2.3",
                              "description": "延时任务插件 token=sk-live-secret-12345",
                              "keywords": ["dsh", "timer", "DSH", "  ", "cron"],
                              "date": "2026-06-01T12:00:00.000Z",
                              "links": {
                                "npm": "https://www.npmjs.com/package/@deepseek-ai/dsh-timer"
                              },
                              "publisher": {
                                "username": "deepseek"
                              }
                            }
                          },
                          {
                            "package": {
                              "name": "community-dsh-helper",
                              "version": "not-semver-tag",
                              "description": "社区辅助插件",
                              "keywords": ["helper"],
                              "date": "invalid-date",
                              "links": {
                                "npm": "javascript:alert(1)"
                              },
                              "publisher": {
                                "username": "alice"
                              }
                            }
                          },
                          {
                            "package": {
                              "name": "@deepseek-ai/dsh-timer",
                              "version": "1.2.2",
                              "description": "重复包名应去重"
                            }
                          },
                          {
                            "package": {
                              "name": "../evil-traversal",
                              "version": "1.0.0",
                              "description": "非法路径穿越"
                            }
                          },
                          {
                            "package": {
                              "name": "bad; rm -rf /",
                              "version": "1.0.0",
                              "description": "非法命令注入"
                            }
                          },
                          {
                            "package": {
                              "name": "UpperCasePkg",
                              "version": "1.0.0",
                              "description": "非法大写包名"
                            }
                          }
                        ]
                      }
                      """;

        using var handler = new StubHttpMessageHandler
            ((req, _) =>
             {
                 capturedUri = req.RequestUri;
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent(payload, Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.SearchAsync("  dsh timer  ", 99);

        Assert.True(outcome.IsOk);
        Assert.NotNull(capturedUri);
        Assert.Equal("https", capturedUri!.Scheme);
        Assert.Equal("registry.npmjs.org", capturedUri.Host);
        Assert.Equal("/-/v1/search", capturedUri.AbsolutePath);
        Assert.Contains("text=dsh%20timer", capturedUri.Query, StringComparison.Ordinal);
        Assert.Contains("size=30", capturedUri.Query, StringComparison.Ordinal);

        var result = outcome.Value!;
        Assert.Equal(42, result.TotalCount);
        Assert.Equal(2, result.Items.Count);

        var official = result.Items[0];
        Assert.Equal("@deepseek-ai/dsh-timer", official.PackageName);
        Assert.Equal("1.2.3", official.Version);
        Assert.Equal("@deepseek-ai/dsh-timer@1.2.3", official.RecommendedInstallSpec);
        Assert.True(official.IsOfficialScope);
        Assert.False(official.IsInstalled);
        Assert.Null(official.InstalledVersion);
        Assert.Equal("deepseek", official.Publisher);
        Assert.Equal
            (
             DateTimeOffset.Parse("2026-06-01T12:00:00.000Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(),
             official.PublishedAtUnixMs
            );
        Assert.Equal("https://www.npmjs.com/package/@deepseek-ai/dsh-timer", official.NpmUrl);
        Assert.Equal(["dsh", "timer", "cron"], official.Keywords);
        Assert.DoesNotContain("sk-live-secret-12345", official.Description, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", official.Description, StringComparison.Ordinal);

        var community = result.Items[1];
        Assert.Equal("community-dsh-helper", community.PackageName);
        Assert.Equal("community-dsh-helper", community.RecommendedInstallSpec);
        Assert.False(community.IsOfficialScope);
        Assert.Null(community.PublishedAtUnixMs);
        Assert.Null(community.NpmUrl);
    }

    [Fact]
    public async Task SearchAsync_EmptyQueryUsesDefaultDiscoveryQuery_AndClampsMinLimit()
    {
        Uri? capturedUri = null;
        using var handler = new StubHttpMessageHandler
            ((req, _) =>
             {
                 capturedUri = req.RequestUri;
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent("""{"objects":[],"total":0}""", Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.SearchAsync("   ", 0);

        Assert.True(outcome.IsOk);
        Assert.NotNull(capturedUri);
        Assert.Contains
            (
             $"text={Uri.EscapeDataString(NpmRegistryPluginSearchService.DefaultDiscoveryQuery)}", capturedUri!.Query,
             StringComparison.Ordinal
            );
        Assert.Contains("size=1", capturedUri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task SearchAsync_NonSuccessStatus_ReturnsStableTransportFailure
        (HttpStatusCode statusCode, bool expectedRetryable)
    {
        using var handler = new StubHttpMessageHandler
            ((_, _) =>
                 Task.FromResult(new HttpResponseMessage(statusCode))
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.SearchAsync("dsh");

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.TransportLost, outcome.Error!.Code);
        Assert.Equal($"plugins.catalog_http_{(int)statusCode}", outcome.Error.DiagnosticKey);
        Assert.Equal(expectedRetryable, outcome.Error.Retryable);
    }

    [Theory]
    [InlineData("{invalid json")]
    [InlineData("null")]
    [InlineData("""{"total":5}""")]
    public async Task SearchAsync_MalformedJsonOrMissingObjects_ReturnsProtocolMismatch(string body)
    {
        using var handler = new StubHttpMessageHandler
            ((_, _) =>
                 Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent(body, Encoding.UTF8, "application/json")
                      }
                     )
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.SearchAsync("dsh");

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.ProtocolMismatch, outcome.Error!.Code);
    }

    [Fact]
    public async Task SearchAsync_HttpRequestException_ReturnsTransportLost()
    {
        using var handler = new StubHttpMessageHandler
            ((_, _) =>
                 throw new HttpRequestException("DNS lookup failed")
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.SearchAsync("dsh");

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.TransportLost, outcome.Error!.Code);
        Assert.True(outcome.Error.Retryable);
    }

    [Fact]
    public async Task SearchAsync_InternalTimeoutReturnsTimeoutFailure_WhileCallerCancellationPropagates()
    {
        using var timeoutHandler = new StubHttpMessageHandler
            (async (_, ct) =>
             {
                 await Task.Delay(TimeSpan.FromSeconds(5), ct);
                 return new HttpResponseMessage(HttpStatusCode.OK);
             }
            );
        using var timeoutService = new NpmRegistryPluginSearchService(timeoutHandler, TimeSpan.FromMilliseconds(40));

        var timeoutOutcome = await timeoutService.SearchAsync("dsh");
        Assert.False(timeoutOutcome.IsOk);
        Assert.Equal(DshFailureCode.Timeout, timeoutOutcome.Error!.Code);
        Assert.True(timeoutOutcome.Error.Retryable);

        using var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        using var slowService = new NpmRegistryPluginSearchService(timeoutHandler, TimeSpan.FromSeconds(10), false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>
            (() => slowService.SearchAsync("dsh", ct: callerCts.Token));
    }

    [Fact]
    public async Task GetPackageDetailAsync_ParsesReadmeVersionsDshManifestAndFiltersUnsafeUrls()
    {
        Uri? capturedUri = null;
        var versionsJson = new StringBuilder();
        var timesJson = new StringBuilder();
        for (var i = 1; i <= 18; i++)
        {
            if (i > 1)
            {
                versionsJson.Append(',');
                timesJson.Append(',');
            }

            var v = $"1.0.{i}";
            versionsJson.Append
                (
                 CultureInfo.InvariantCulture, $$$"""
                                                  "{{{v}}}": {
                                                    "version": "{{{v}}}",
                                                    "description": "DSH UI 增强插件 v{{{v}}}",
                                                    "license": "MIT",
                                                    "author": { "name": "Alice" },
                                                    "homepage": "{{{(i == 18 ? "https://example.com/dsh-ui" : "http://insecure.example")}}}",
                                                    "repository": { "type": "git", "url": "git+https://github.com/example/dsh-ui.git" },
                                                    "dsh": {
                                                      "bundle": { "patch": "./patch.yml" },
                                                      "client": "./dist/client.js"
                                                    }
                                                  }
                                                  """
                );
            timesJson.Append(CultureInfo.InvariantCulture, $"\"{v}\":\"2026-06-{i:D2}T00:00:00.000Z\"");
        }

        // 加入一个非法非精确版本键验证过滤
        versionsJson.Append(",\"bad-tag\":{\"version\":\"bad-tag\"}");

        var payload = $$$"""
                         {
                           "name": "@thirdparty/dsh-ui-ext",
                           "description": "Fallback description",
                           "readme": "\uFEFF# DSH UI Ext\n\n支持自定义面板。",
                           "keywords": ["dsh", "ui", "DSH"],
                           "dist-tags": { "latest": "1.0.18" },
                           "versions": { {{{versionsJson}}} },
                           "time": { {{{timesJson}}} }
                         }
                         """;

        using var handler = new StubHttpMessageHandler
            ((req, _) =>
             {
                 capturedUri = req.RequestUri;
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent(payload, Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.GetPackageDetailAsync("@thirdparty/dsh-ui-ext");

        Assert.True(outcome.IsOk);
        Assert.NotNull(capturedUri);
        Assert.Equal("https", capturedUri!.Scheme);
        Assert.Equal("registry.npmjs.org", capturedUri.Host);
        Assert.Contains("%40thirdparty%2Fdsh-ui-ext", capturedUri.OriginalString, StringComparison.Ordinal);

        var detail = outcome.Value!;
        Assert.Equal("@thirdparty/dsh-ui-ext", detail.PackageName);
        Assert.Equal("1.0.18", detail.LatestVersion);
        Assert.Equal("@thirdparty/dsh-ui-ext@1.0.18", detail.RecommendedInstallSpec);
        Assert.Equal("DSH UI 增强插件 v1.0.18", detail.Description);
        Assert.Equal("# DSH UI Ext\n\n支持自定义面板。", detail.ReadmeMarkdown);
        Assert.Equal("MIT", detail.License);
        Assert.Equal("Alice", detail.Author);
        Assert.Equal("https://example.com/dsh-ui", detail.HomepageUrl);
        Assert.Equal("https://github.com/example/dsh-ui", detail.RepositoryUrl);
        Assert.Equal("https://www.npmjs.com/package/@thirdparty/dsh-ui-ext", detail.NpmUrl);
        Assert.True(detail.HasBundleManifest);
        Assert.True(detail.HasCustomWebUi);
        Assert.False(detail.IsOfficialScope);
        Assert.Equal(15, detail.AvailableVersions.Count);
        Assert.Equal("1.0.18", detail.AvailableVersions[0]);
        Assert.Equal("1.0.4", detail.AvailableVersions[^1]);
    }

    [Fact]
    public async Task GetPackageDetailAsync_FiltersNonHttpsLinks_RejectsInvalidPackageNamesWithZeroHttp()
    {
        var httpCalls = 0;
        var payload = """
                      {
                        "name": "plain-pkg",
                        "description": "普通包",
                        "readme": "ERROR: No README data found!",
                        "homepage": "javascript:alert(1)",
                        "repository": { "url": "http://insecure.example/repo.git" },
                        "dist-tags": { "latest": "0.2.0" },
                        "versions": {
                          "0.2.0": { "version": "0.2.0" }
                        }
                      }
                      """;

        using var handler = new StubHttpMessageHandler
            ((_, _) =>
             {
                 httpCalls++;
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent(payload, Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var badOutcome = await service.GetPackageDetailAsync("../evil");
        Assert.False(badOutcome.IsOk);
        Assert.Equal(DshFailureCode.InvalidState, badOutcome.Error!.Code);
        Assert.Equal(0, httpCalls);

        var okOutcome = await service.GetPackageDetailAsync("plain-pkg");
        Assert.True(okOutcome.IsOk);
        Assert.Equal(1, httpCalls);
        Assert.Null(okOutcome.Value!.ReadmeMarkdown);
        Assert.Null(okOutcome.Value.HomepageUrl);
        Assert.Null(okOutcome.Value.RepositoryUrl);
        Assert.False(okOutcome.Value.HasBundleManifest);
        Assert.False(okOutcome.Value.HasCustomWebUi);
    }

    [Fact]
    public async Task GetLatestVersionsAsync_UsesLightweightAcceptHeader_DeduplicatesAndToleratesFailures()
    {
        var requestedPackages = new List<string>();
        var acceptHeaders = new List<string>();
        using var handler = new StubHttpMessageHandler
            ((request, _) =>
             {
                 var packageName = request.RequestUri!.AbsolutePath.TrimStart('/');
                 lock (requestedPackages)
                 {
                     requestedPackages.Add(packageName);
                     acceptHeaders.Add(request.Headers.Accept.ToString());
                 }

                 if (packageName == "missing-plugin")
                     return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                 if (packageName == "broken-plugin")
                     return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent
                              ("""{"dist-tags":{"latest":"2.0.0"}}""", Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.GetLatestVersionsAsync
                          (
                           ["good-plugin", "good-plugin", "missing-plugin", "broken-plugin", "../evil"]
                          );

        Assert.True(outcome.IsOk);
        Assert.Equal(3, outcome.Value!.Count);
        Assert.Equal(3, requestedPackages.Count);

        var good = Assert.Single(outcome.Value!, item => item.PackageName == "good-plugin");
        Assert.Equal("2.0.0", good.LatestVersion);
        Assert.Null(good.DiagnosticCode);

        var missing = Assert.Single(outcome.Value!, item => item.PackageName == "missing-plugin");
        Assert.Null(missing.LatestVersion);
        Assert.Equal("plugins.update_check_not_found", missing.DiagnosticCode);

        var broken = Assert.Single(outcome.Value!, item => item.PackageName == "broken-plugin");
        Assert.Null(broken.LatestVersion);
        Assert.Equal("plugins.update_check_http_500", broken.DiagnosticCode);

        Assert.All
            (
             acceptHeaders.Select
                 (header => header
                           .Split(',', StringSplitOptions.RemoveEmptyEntries)
                           .Select(token => MediaTypeWithQualityHeaderValue.Parse(token.Trim()))
                           .ToList()
                 ),
             accept =>
             {
                 var lightweight = Assert.Single
                     (accept, mediaType => mediaType.MediaType == "application/vnd.npm.install-v1+json");
                 // 省略 q 等价于 q=1（RFC 9110 §12.5.1），但 .NET 解析结果为 null 而非 1.0。
                 Assert.True
                     (
                      lightweight.Quality is null or 1.0,
                      $"install-v1+json 的 Quality 应为 null 或 1.0，实际为 {lightweight.Quality?.ToString(CultureInfo.InvariantCulture) ?? "null"}"
                     );

                 var full = Assert.Single(accept, mediaType => mediaType.MediaType == "application/json");
                 Assert.Equal(0.8, full.Quality);

                 // 同时钉住实际线上格式（分号后带空格的 "application/json; q=0.8"），结构断言与格式断言互为兜底。
                 Assert.Equal(2, accept.Count);
                 Assert.StartsWith
                     ("application/vnd.npm.install-v1+json", accept[0].ToString(), StringComparison.Ordinal);
                 Assert.False(accept[0].ToString().Contains("; q=", StringComparison.Ordinal));
                 Assert.Equal("application/json; q=0.8", accept[1].ToString());
             }
            );
    }

    /// <summary>
    ///     记录原始 <see cref="HttpRequestHeaders.Accept" /> 文本，验证其真实格式（分号后带空格），
    ///     并确认收窄空格的写法同样匹配——避免后人误以为字符串必须写成 <c>application/json;q=0.8</c>。
    /// </summary>
    [Fact]
    public async Task GetLatestVersionsAsync_StaysOnOfficialRegistryHost()
    {
        Uri? captured = null;
        using var handler = new StubHttpMessageHandler
            ((request, _) =>
             {
                 captured = request.RequestUri;
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent
                              ("""{"dist-tags":{"latest":"1.2.3"}}""", Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.GetLatestVersionsAsync(["some-plugin"]);

        Assert.True(outcome.IsOk);
        Assert.NotNull(captured);
        Assert.Equal("https", captured!.Scheme);
        Assert.Equal("registry.npmjs.org", captured.Host);
        Assert.Equal("/some-plugin", captured.AbsolutePath);
    }

    [Fact]
    public async Task
        GetLatestVersionsAsync_AcceptHeaderWireFormat_IsSpaceAfterSemicolonWhileWhitespaceInsensitiveMatchAlsoHolds()
    {
        var acceptHeaders = new List<string>();
        using var handler = new StubHttpMessageHandler
            ((request, _) =>
             {
                 acceptHeaders.Add(request.Headers.Accept.ToString());
                 return Task.FromResult
                     (
                      new HttpResponseMessage(HttpStatusCode.OK)
                      {
                          Content = new StringContent
                              ("""{"dist-tags":{"latest":"2.0.0"}}""", Encoding.UTF8, "application/json")
                      }
                     );
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.GetLatestVersionsAsync(["good-plugin"]);

        Assert.True(outcome.IsOk);
        var header = Assert.Single(acceptHeaders);
        Assert.Equal("application/vnd.npm.install-v1+json, application/json; q=0.8", header);
        Assert.DoesNotContain("application/json;q=0.8", header, StringComparison.Ordinal);
        var normalized = header.Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.Contains("application/vnd.npm.install-v1+json", normalized, StringComparison.Ordinal);
        Assert.Contains("application/json;q=0.8", normalized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetLatestVersionsAsync_InvalidLatestTag_ReturnsStableDiagnostic()
    {
        using var handler = new StubHttpMessageHandler
            ((_, _) => Task.FromResult
                 (
                  new HttpResponseMessage(HttpStatusCode.OK)
                  {
                      Content = new StringContent
                          ("""{"dist-tags":{"latest":"latest"}}""", Encoding.UTF8, "application/json")
                  }
                 )
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var outcome = await service.GetLatestVersionsAsync(["tagged-plugin"]);

        Assert.True(outcome.IsOk);
        var item = Assert.Single(outcome.Value!);
        Assert.Null(item.LatestVersion);
        Assert.Equal("plugins.update_check_invalid_version", item.DiagnosticCode);
    }

    [Fact]
    public async Task GetLatestVersionsAsync_EmptyOrInvalidNames_DoNotCallHttp()
    {
        var httpCalls = 0;
        using var handler = new StubHttpMessageHandler
            ((_, _) =>
             {
                 httpCalls++;
                 return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
             }
            );
        using var service = new NpmRegistryPluginSearchService(handler);

        var emptyOutcome = await service.GetLatestVersionsAsync([]);
        Assert.True(emptyOutcome.IsOk);
        Assert.Empty(emptyOutcome.Value!);

        var invalidOutcome = await service.GetLatestVersionsAsync(["../evil", "Bad Name", ""]);
        Assert.True(invalidOutcome.IsOk);
        Assert.Empty(invalidOutcome.Value!);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task GetLatestVersionsAsync_CallerCancellation_PropagatesOperationCanceled()
    {
        using var handler = new StubHttpMessageHandler
            ((_, _) =>
                 Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))
            );
        using var service = new NpmRegistryPluginSearchService(handler);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>
            (() => service.GetLatestVersionsAsync(["any-plugin"], cancellation.Token));
    }

    private sealed class StubHttpMessageHandler
        (Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync
            (HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return handler(request, cancellationToken);
        }
    }
}
