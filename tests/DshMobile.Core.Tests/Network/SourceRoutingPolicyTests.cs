#region

using DshMobile.Core.Network;
using System.Net;

#endregion

namespace DshMobile.Core.Tests.Network;

public sealed class SourceRoutingPolicyTests
{
    private static readonly Uri Canonical =
        new("https://github.com/o/r/releases/download/v1/a.zip");

    private static SourceEndpoint Endpoint
    (
        string baseUrl,
        SourceRouteMode mode = SourceRouteMode.PrefixProxy,
        bool requiresAuth = false
    )
    {
        return new SourceEndpoint("s1", "test", SourceKind.GitHub, baseUrl, mode, RequiresAuthentication: requiresAuth);
    }

    [Fact]
    public void TryBuildUrl_Direct_ReturnsCanonical()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://github.com/", SourceRouteMode.Direct), Canonical, out var url, out var code
            );
        Assert.True(ok);
        Assert.Equal(Canonical, url);
        Assert.Null(code);
    }

    [Fact]
    public void TryBuildUrl_Prefix_JoinsBaseAndCanonical()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://gh.example.com"), Canonical, out var url, out _
            );
        Assert.True(ok);
        Assert.Equal("https://gh.example.com/https://github.com/o/r/releases/download/v1/a.zip", url!.AbsoluteUri);
    }

    [Fact]
    public void TryBuildUrl_Prefix_AcceptsBaseWithoutTrailingSlash()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://gh.example.com/"), Canonical, out var url, out _
            );
        Assert.True(ok);
        Assert.Equal("https://gh.example.com/https://github.com/o/r/releases/download/v1/a.zip", url!.AbsoluteUri);
    }

    [Fact]
    public void TryBuildUrl_Prefix_RejectsHttpBase()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("http://gh.example.com/"), Canonical, out var url, out var code
            );
        Assert.False(ok);
        Assert.Null(url);
        Assert.Equal(SourceValidationCodes.InvalidUrl, code);
    }

    [Fact]
    public void TryBuildUrl_MirrorBase_UsesHostAndPath()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://mirror.example.com/", SourceRouteMode.MirrorBase), Canonical, out var url, out _
            );
        Assert.True(ok);
        Assert.Equal("https://mirror.example.com/github.com/o/r/releases/download/v1/a.zip", url!.AbsoluteUri);
    }

    [Fact]
    public void TryBuildUrl_AuthenticatedPrefix_IsForbidden()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://gh.example.com/", requiresAuth: true), Canonical, out _, out var code
            );
        Assert.False(ok);
        Assert.Equal(SourceValidationCodes.AuthRouteForbidden, code);
    }

    [Fact]
    public void TryBuildUrl_CanonicalWithUserInfo_IsRejected()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://gh.example.com/"),
             new Uri("https://user:pass@github.com/o/r"),
             out _,
             out var code
            );
        Assert.False(ok);
        Assert.Equal(SourceValidationCodes.InvalidUrl, code);
    }

    [Fact]
    public void TryBuildUrl_CanonicalHttp_IsRejected()
    {
        var ok = SourceRoutingPolicy.TryBuildUrl
            (
             Endpoint("https://gh.example.com/"),
             new Uri("http://github.com/o/r"),
             out _,
             out var code
            );
        Assert.False(ok);
        Assert.Equal(SourceValidationCodes.InvalidUrl, code);
    }

    [Fact]
    public void AllowsForAuthenticatedRequest_OnlyDirect()
    {
        Assert.True
            (
             SourceRoutingPolicy.AllowsForAuthenticatedRequest(Endpoint("https://github.com/", SourceRouteMode.Direct))
            );
        Assert.False(SourceRoutingPolicy.AllowsForAuthenticatedRequest(Endpoint("https://gh.example.com/")));
        Assert.False
            (
             SourceRoutingPolicy.AllowsForAuthenticatedRequest
                 (Endpoint("https://mirror.example.com/", SourceRouteMode.MirrorBase))
            );
    }

    [Theory]
    [InlineData("https://registry.example.com/npm")]
    [InlineData("https://registry.example.com/npm/")]
    [InlineData("https://192.168.1.10/npm/")]
    public void ValidateCustomEndpoint_AcceptsHttps_AndNormalizesTrailingSlash(string input)
    {
        var result = SourceRoutingPolicy.ValidateCustomEndpoint(input);
        Assert.True(result.Ok, result.Code);
        Assert.EndsWith("/", result.NormalizedUrl);
        Assert.DoesNotContain("//", result.NormalizedUrl![8..]);
    }

    [Theory]
    [InlineData("http://192.168.1.10/npm", false, SourceValidationCodes.InsecureLanDisabled)]
    [InlineData("http://8.8.8.8/npm", true, SourceValidationCodes.NotPrivateAddress)]
    [InlineData("http://mirror.example.com/npm", true, SourceValidationCodes.InsecureScheme)]
    public void ValidateCustomEndpoint_RejectsCleartext(string input, bool allowLan, string expected)
    {
        var result = SourceRoutingPolicy.ValidateCustomEndpoint(input, allowLan);
        Assert.False(result.Ok);
        Assert.Equal(expected, result.Code);
    }

    [Fact]
    public void ValidateCustomEndpoint_AllowsPrivateCleartext_WhenExplicitlyEnabled()
    {
        var result = SourceRoutingPolicy.ValidateCustomEndpoint("http://192.168.1.10:8080/npm", true);
        Assert.True(result.Ok, result.Code);
        Assert.Equal("http://192.168.1.10:8080/npm/", result.NormalizedUrl);
    }

    [Theory]
    [InlineData("https://127.0.0.1/mirror/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://localhost/mirror/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://mirror.localhost/npm/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://[::1]/mirror/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://0.0.0.0/mirror/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://169.254.1.1/mirror/", SourceValidationCodes.LoopbackForbidden)]
    [InlineData("https://user:pass@mirror.example.com/", SourceValidationCodes.UserInfoForbidden)]
    [InlineData("https://mirror.example.com/npm?token=1", SourceValidationCodes.QueryForbidden)]
    [InlineData("https://mirror.example.com/a/../b/", SourceValidationCodes.UnsafePath)]
    [InlineData("https://mirror.example.com/a%2fb/", SourceValidationCodes.UnsafePath)]
    [InlineData("ftp://mirror.example.com/npm/", SourceValidationCodes.InsecureScheme)]
    [InlineData("not a url", SourceValidationCodes.InvalidUrl)]
    [InlineData("", SourceValidationCodes.InvalidUrl)]
    public void ValidateCustomEndpoint_RejectsUnsafeInput(string input, string expected)
    {
        var result = SourceRoutingPolicy.ValidateCustomEndpoint(input, true);
        Assert.False(result.Ok);
        Assert.Equal(expected, result.Code);
    }

    [Fact]
    public void ValidateCustomEndpoint_RejectsTooLongUrl()
    {
        var input = "https://mirror.example.com/" + new string('a', SourceRoutingPolicy.MaxBaseUrlLength);
        var result = SourceRoutingPolicy.ValidateCustomEndpoint(input);
        Assert.False(result.Ok);
        Assert.Equal(SourceValidationCodes.InvalidUrl, result.Code);
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.1", true)]
    [InlineData("8.8.8.8", false)]
    public void IsPrivateAddress_MatchesRfc1918(string text, bool expected)
    {
        Assert.Equal(expected, SourceRoutingPolicy.IsPrivateAddress(IPAddress.Parse(text)));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("10.0.0.1", false)]
    public void IsLoopbackOrSpecial_ClassifiesSpecialRanges(string text, bool expected)
    {
        Assert.Equal(expected, SourceRoutingPolicy.IsLoopbackOrSpecial(IPAddress.Parse(text)));
    }
}
