#region

using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     装前下载通道解析：显式保存的通道偏好优先，缺失或非法时按应用显示版本自动推导（预览/候选版本默认走 preview）。
/// </summary>
public sealed class ReleaseChannelResolutionTests
{
    [Theory]
    [InlineData("0.2.0-preview.5")]
    [InlineData("0.2.0-PREVIEW.1")]
    [InlineData("0.2.0-preview.1")]
    public void ResolveEffectiveChannel_PreviewVersionWithoutStoredChannel_ReturnsPreview(string version)
    {
        var result = ReleaseEndpoints.ResolveEffectiveChannel(null, version);

        Assert.Equal(ReleaseChannels.Preview, result);
    }

    [Theory]
    [InlineData("0.2.0-rc.1")]
    [InlineData("0.2.0-RC.1")]
    public void ResolveEffectiveChannel_ReleaseCandidateVersionWithoutStoredChannel_ReturnsPreview(string version)
    {
        var result = ReleaseEndpoints.ResolveEffectiveChannel(null, version);

        Assert.Equal(ReleaseChannels.Preview, result);
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveEffectiveChannel_StableOrMissingVersionWithoutStoredChannel_ReturnsStable(string? version)
    {
        var result = ReleaseEndpoints.ResolveEffectiveChannel(null, version);

        Assert.Equal(ReleaseChannels.Stable, result);
    }

    [Theory]
    [InlineData("stable")]
    [InlineData(" stable ")]
    public void ResolveEffectiveChannel_PreviewVersionWithStoredStable_ReturnsStoredStable(string stored)
    {
        var result = ReleaseEndpoints.ResolveEffectiveChannel(stored, "0.2.0-preview.5");

        Assert.Equal(ReleaseChannels.Stable, result);
    }

    [Theory]
    [InlineData("preview")]
    [InlineData(" preview ")]
    public void ResolveEffectiveChannel_StableVersionWithStoredPreview_ReturnsStoredPreview(string stored)
    {
        var result = ReleaseEndpoints.ResolveEffectiveChannel(stored, "0.2.0");

        Assert.Equal(ReleaseChannels.Preview, result);
    }

    [Theory]
    [InlineData("beta")]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveEffectiveChannel_InvalidStoredChannel_FallsBackToVersionDerivation(string stored)
    {
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveEffectiveChannel(stored, "0.2.0-preview.5"));
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveEffectiveChannel(stored, "0.2.0-rc.1"));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveEffectiveChannel(stored, "0.2.0"));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveEffectiveChannel(stored, null));
    }

    [Fact]
    public void ResolveDefaultChannel_MatchesVersionSuffixRules()
    {
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveDefaultChannel("0.2.0-preview.5"));
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveDefaultChannel("0.2.0-PREVIEW.1"));
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveDefaultChannel("0.2.0-rc.1"));
        Assert.Equal(ReleaseChannels.Preview, ReleaseEndpoints.ResolveDefaultChannel("0.2.0-RC.1"));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveDefaultChannel("0.2.0"));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveDefaultChannel(null));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveDefaultChannel(""));
        Assert.Equal(ReleaseChannels.Stable, ReleaseEndpoints.ResolveDefaultChannel("   "));
    }
}
