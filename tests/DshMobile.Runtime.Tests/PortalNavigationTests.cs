using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

public sealed class PortalNavigationTests
{
    private static readonly WebGeneration Active = new(4, 2);

    [Fact]
    public void OnlyKnownBootDocumentsCanEvaluateCordisExpressions()
    {
        const string head = "<script type=\"module\" src=\"./assets/index-DhwETCdw.js\"></script>";
        const string boot = "<script>globalThis[\"__DSH_BOOT__\"] = {};</script>";
        Assert.Empty(PortalNavigation.BootScripts(System.Text.Encoding.UTF8.GetBytes(boot)));
        Assert.Empty(PortalNavigation.BootScripts(System.Text.Encoding.UTF8.GetBytes(head)));
        var policy = PortalNavigation.BootScripts(System.Text.Encoding.UTF8.GetBytes(head + boot));
        Assert.Contains("'unsafe-eval'", policy);
        Assert.Contains("'sha256-", policy);
        Assert.DoesNotContain("unsafe-inline", policy);
        Assert.DoesNotContain("DSH_BOOT", policy);
        Assert.NotEqual(policy, PortalNavigation.BootScripts(System.Text.Encoding.UTF8.GetBytes(head + boot.Replace("{}", "[]"))));
    }

    [Fact]
    public void RawRequests_AreBoundToAnIssuedLocalTarget()
    {
        var vectors = Repo.Vectors("webui-navigation.json");
        var origin = vectors.GetProperty("origin").GetString()!;
        var ticket = origin + "/__dshmobile/launch?nonce=" + new string('0', 32);
        var rows = vectors.GetProperty("rows");
        Assert.Equal(48, rows.GetArrayLength());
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
}
