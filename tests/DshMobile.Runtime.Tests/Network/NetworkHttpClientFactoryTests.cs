#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Network;
using System.Net;

#endregion

namespace DshMobile.Runtime.Tests.Network;

public sealed class NetworkHttpClientFactoryTests
{
    [Fact]
    public void TryCreateProxy_Disabled_YieldsNoProxy()
    {
        Assert.True(NetworkHttpClientFactory.TryCreateProxy(null, out var none, out var code));
        Assert.Null(none);
        Assert.Null(code);
        Assert.True(NetworkHttpClientFactory.TryCreateProxy(NetworkProxyConfig.Disabled, out _, out _));
    }

    [Fact]
    public void TryCreateProxy_HttpProxy_BypassesLoopback()
    {
        var ok = NetworkHttpClientFactory.TryCreateProxy
            (new NetworkProxyConfig(true, "http://192.168.1.2:7890"), out var proxy, out var code);

        Assert.True(ok);
        Assert.Null(code);
        var web = Assert.IsType<WebProxy>(proxy);
        Assert.True(web.BypassProxyOnLocal);
        Assert.Contains
            (web.BypassList, entry => entry != null && entry.Contains("127\\.0\\.0\\.1", StringComparison.Ordinal));
        Assert.Contains
            (web.BypassList, entry => entry != null && entry.Contains("localhost", StringComparison.Ordinal));
        Assert.Contains(web.BypassList, entry => entry != null && entry.Contains("::1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", NetworkProxyCodes.Unsupported)]
    [InlineData("ftp://proxy.example.com:21", NetworkProxyCodes.Invalid)]
    [InlineData("not a url", NetworkProxyCodes.Invalid)]
    [InlineData("http://user:pass@proxy.example.com:3128", NetworkProxyCodes.Invalid)]
    public void TryCreateProxy_RejectsUnsupportedOrUnsafeInput(string url, string expected)
    {
        var ok = NetworkHttpClientFactory.TryCreateProxy
            (new NetworkProxyConfig(true, url), out var proxy, out var code);

        Assert.False(ok);
        Assert.Null(proxy);
        Assert.Equal(expected, code);
    }

    [Fact]
    public void CreateProbeHandler_UsesProbeBudgetsAndNoRedirects()
    {
        using var handler = NetworkHttpClientFactory.CreateProbeHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(TimeSpan.FromSeconds(3), handler.ConnectTimeout);
        Assert.Equal(TimeSpan.Zero, handler.PooledConnectionLifetime);
    }

    [Fact]
    public void CreateDownloadHandler_UsesSixSecondConnectBudget()
    {
        using var handler = NetworkHttpClientFactory.CreateDownloadHandler();

        Assert.True(handler.AllowAutoRedirect);
        Assert.Equal(5, handler.MaxAutomaticRedirections);
        Assert.Equal(TimeSpan.FromSeconds(6), handler.ConnectTimeout);
    }

    [Fact]
    public void CreateSmallClient_HasThirtySecondOverallTimeout()
    {
        using var handler = new HttpClientHandler();
        using var client = NetworkHttpClientFactory.CreateSmallClient(handler: handler);

        Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);
    }
}
