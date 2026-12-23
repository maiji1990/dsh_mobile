using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

public sealed class PortalTransferTests
{
    [Theory]
    [InlineData("/api/session.export?sessionId=abc-1&includeDescendants=true", true)]
    [InlineData("/api/session.markdown?sessionId=abc_2", true)]
    [InlineData("/api/session.markdown?sessionId=abc&token=no", false)]
    [InlineData("/api/session.export?sessionId=.", false)]
    [InlineData("/api/session.export?sessionId=abc&includeDescendants=false", false)]
    [InlineData("/api/session.markdown?sessionId=%2F", false)]
    [InlineData("/api/session.markdown?sessionId=abc#secret", false)]
    [InlineData("/api/session.export?sessionId=abc&includeDescendants=true\n", false)]
    public void ExportIsBoundToCurrentPortAndExactRoute(string path, bool allowed)
    {
        var raw = "http://127.0.0.1:4231" + path;
        Assert.Equal(allowed, PortalTransfer.Export(raw, 4231) != null);
        Assert.Null(PortalTransfer.Export(raw, 4232));
        Assert.Null(PortalTransfer.Export("blob:" + raw, 4231));
    }

    [Fact]
    public async Task HandlesPartialReadsOversizeInvalidAndCanceledTransfers()
    {
        byte[] data = [0xff, 0xd8, 0xff, 0xe0, 1, 2];
        using var dest = new MemoryStream();
        await PortalTransfer.CopyAsync(new MemoryStream(data), dest, "image/jpeg", 6, default);
        Assert.Equal(data, dest.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(new MemoryStream(data), Stream.Null, "image/png", 6, default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(new MemoryStream(data), Stream.Null, "image/jpeg", 5, default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(Stream.Null, Stream.Null, "text/markdown", 1, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PortalTransfer.CopyAsync(new MemoryStream(data), Stream.Null, "image/jpeg", 6, new(true)));
    }
}
