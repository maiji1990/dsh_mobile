using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

public sealed class PortalNavigationTests
{
    private static readonly WebGeneration Active = new(4, 2);

    [Fact]
    public void OnlyKnownBootDocumentsCanEvaluateCordisExpressions()
    {
        static string Policy(string html) =>
            PortalNavigation.BootScripts(System.Text.Encoding.UTF8.GetBytes(html), out _);

        const string boot = "<script>globalThis[\"__DSH_BOOT__\"] = {};</script>";
        foreach (var row in Repo.Vectors("webui-boot.json").GetProperty("cases").EnumerateArray())
        {
            var head = row.GetProperty("tag").GetString()!;
            var expected = row.GetProperty("allow").GetBoolean();
            Assert.Empty(Policy(head));
            var policy = Policy(head + boot);
            if (!expected)
            {
                Assert.Empty(policy);
                continue;
            }

            Assert.Contains("'unsafe-eval'", policy);
            Assert.Contains("'sha256-", policy);
            Assert.DoesNotContain("unsafe-inline", policy);
            Assert.DoesNotContain("DSH_BOOT", policy);
            Assert.NotEqual(policy, Policy(head + boot.Replace("{}", "[]")));
            Assert.Empty(Policy(head + "globalThis[\"__DSH_BOOT__\"]<script>0</script>"));
            Assert.Empty(Policy(head + boot.Replace("<script>", "<script>// ")));
            Assert.Empty(Policy(head + boot + "<script>unfinished"));
            Assert.Empty(Policy(head + boot + string.Concat(Enumerable.Repeat("<script>1</script>", 160))));
        }
    }

    [Fact]
    public void RawRequests_AreBoundToAnIssuedLocalTarget()
    {
        var vectors = Repo.Vectors("webui-navigation.json");
        var origin = vectors.GetProperty("origin").GetString()!;
        var ticket = origin + "/__dshmobile/launch?nonce=" + new string('0', 32);
        var rows = vectors.GetProperty("rows");
        Assert.Equal(54, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            var kind = Enum.Parse<PortalRequestKind>(row[0].GetString()!);
            var raw = row[1].GetString()!;
            var expected = Enum.Parse<PortalDecision>(row[2].GetString()!);
            Assert.Equal(expected, PortalNavigation.Decide(raw, kind, 48001, Active, Active, ticket, true));
            Assert.Equal(PortalDecision.Deny,
                PortalNavigation.Decide(raw, kind, 48001, Active, new(5, 2), ticket, true));
            Assert.Equal(PortalDecision.Deny,
                PortalNavigation.Decide(raw, kind, 48001, Active, new(4, 3), ticket, true));
        }
    }

    [Fact]
    public void RevokedLaunchOrUnconfirmedExternalActionCannotNavigate()
    {
        const string root = "http://127.0.0.1:48001/";
        var target = root + "__dshmobile/launch?nonce=" + new string('1', 32);
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(target, PortalRequestKind.Launch,
            48001, Active, Active, null, true));
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide("https://example.org/docs",
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, false));
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(root, PortalRequestKind.Navigate,
            48001, default, default, null, true));
        foreach (var port in new[] { -1, 0, 65536 })
            Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(root, PortalRequestKind.Navigate,
                port, Active, Active, null, false));
    }

    [Fact]
    public void ExternalLink_EnforcesLengthEncodingAndRedirectUriSafety()
    {
        // 超长外部 URL（> 2048 字符）必须拒绝。
        var longPath = new string('a', 2048);
        var longUrl = "https://example.org/" + longPath;
        Assert.True(longUrl.Length > 2048);
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(longUrl,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        // 双重百分号编码的敏感凭据键（%2574oken -> token）必须拒绝。
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(
            "https://example.org/auth?%2574oken=secret123",
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(
            "https://example.org/auth?access_token=secret123",
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(
            "https://example.org/auth?nonce=abc",
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        // redirect_uri 含 nonce=、token= 或 javascript: 等危险协议必须拒绝。
        var encodedRedirectWithNonce =
            "https://example.org/auth?redirect_uri=" +
            Uri.EscapeDataString("http://127.0.0.1:3456/callback?nonce=abc");
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(encodedRedirectWithNonce,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        var encodedRedirectWithToken =
            "https://example.org/auth?redirect_uri=" +
            Uri.EscapeDataString("https://example.org/callback?token=abc");
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(encodedRedirectWithToken,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        var encodedRedirectWithJavascript =
            "https://example.org/auth?redirect_uri=" +
            Uri.EscapeDataString("javascript:alert(1)");
        Assert.Equal(PortalDecision.Deny, PortalNavigation.Decide(encodedRedirectWithJavascript,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        // 普通外部 OAuth 登录链接 + 合法 redirect_uri 与较长路径段应放行确认。
        var oauth =
            "https://auth.deepseek.com/oauth2/authorize_long_endpoint_segment_for_mobile_login" +
            "?client_id=dsh_app&redirect_uri=http%3A%2F%2F127.0.0.1%3A3456%2Fcallback" +
            "&response_type=code&state=xyz_123";
        Assert.Equal(PortalDecision.ConfirmExternally, PortalNavigation.Decide(oauth,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));

        // 真机登录授权 URL 的完整 OAuth 参数集（含 PKCE、回环 redirect_uri 与展示参数）必须放行确认。
        var fullOAuth =
            "https://auth.deepseek.com/oauth2/authorize" +
            "?authorize_id=login_abc123" +
            "&client_id=dsh_app" +
            "&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM" +
            "&code_challenge_method=S256" +
            "&state=xyz_123" +
            "&redirect_uri=http%3A%2F%2F127.0.0.1%3A43210%2Fcallback" +
            "&locale=zh_CN" +
            "&login_source=web" +
            "&theme=dark" +
            "&scope=openid%20profile" +
            "&response_type=code" +
            "&prompt=login";
        Assert.Equal(PortalDecision.ConfirmExternally, PortalNavigation.Decide(fullOAuth,
            PortalRequestKind.ExternalLink, 48001, Active, Active, null, true));
    }
}
