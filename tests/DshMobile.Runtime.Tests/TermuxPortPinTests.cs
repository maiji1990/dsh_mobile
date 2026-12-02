namespace DshMobile.Runtime.Tests;

/// <summary>
///     PR-TERM-0 (ADR-0041): the Termux port is pinned before any code lands. These literals are the contract that the
///     first translated files must carry in their headers (upstream path + commit + Apache-2.0); a deliberate upstream
///     bump
///     updates the docs and this test together.
/// </summary>
public sealed class TermuxPortPinTests
{
    private const string UpstreamCommit = "5b657c6adf4304e5198951ce815fe0205dcac29c";

    private static string Read(params string[] parts)
    {
        return File.ReadAllText(Repo.PathOf(parts));
    }

    [Fact]
    public void Upstreams_RegisterTermuxWithCommitModulesAndLicense()
    {
        var upstreams = Read("docs", "UPSTREAMS.md");

        Assert.Contains("termux/termux-app", upstreams, StringComparison.Ordinal);
        Assert.Contains(UpstreamCommit, upstreams, StringComparison.Ordinal);
        Assert.Contains("v0.118.3", upstreams, StringComparison.Ordinal);
        Assert.Contains("terminal-emulator", upstreams, StringComparison.Ordinal);
        Assert.Contains("terminal-view", upstreams, StringComparison.Ordinal);
        Assert.Contains("Apache-2.0", upstreams, StringComparison.Ordinal);
    }

    [Fact]
    public void InAppLicenses_MentionTermux()
    {
        var strings = Read("src", "DshMobile.Android", "Resources", "values", "strings.xml");

        Assert.Contains("Termux terminal-emulator / terminal-view", strings, StringComparison.Ordinal);
        Assert.Contains("Apache-2.0", strings, StringComparison.Ordinal);
    }

    [Fact]
    public void AdrAndPlan_ArePresent()
    {
        var adr = Read("docs", "ADR", "0041-native-terminal-termux-port.md");
        Assert.Contains("已接受", adr, StringComparison.Ordinal);
        Assert.Contains("v0.118.3", adr, StringComparison.Ordinal);

        var plan = Read("docs", "plan", "DSH_Mobile_原生终端移植任务清单.md");
        Assert.Contains("PR-TERM-1", plan, StringComparison.Ordinal);
        Assert.Contains
            ("ACCEPTANCE_TERMINAL", plan + Read("docs", "native", "ACCEPTANCE_TERMINAL.md"), StringComparison.Ordinal);
    }
}
