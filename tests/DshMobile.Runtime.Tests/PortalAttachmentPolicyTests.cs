using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

public sealed class PortalAttachmentPolicyTests
{
    private static readonly byte[] PngHead = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13];
    private static readonly byte[] JpegHead = [0xff, 0xd8, 0xff, 0xe0, 0, 16, 74, 70, 73, 70, 0, 1];

    // W09-04 样本 1：合法小 PNG/JPEG 通过三阶段链路并严格单次结算。
    [Fact]
    public async Task Sample1_ValidSmallPngAndJpeg_PassEvaluationCopyAndSingleSettlement()
    {
        // 阶段一：选择评估。
        var decision = PortalAttachmentPolicy.EvaluateRequest(
            pageActive: true,
            copying: false,
            hasPendingChooser: false,
            hasPendingExport: false,
            committedCount: 0,
            hasOptions: true,
            captureEnabled: false,
            mode: 0,
            acceptTypes: ["image/png", "image/jpeg"]);
        Assert.True(decision.Allowed);
        Assert.Equal("PORTAL_ATTACH_OK", decision.ReasonCode);
        Assert.False(decision.IsMultipleFallback);
        Assert.Contains("image/png", decision.AllowedMimes);
        Assert.Contains("image/jpeg", decision.AllowedMimes);

        // 阶段二：外部 content:// 来源与读授权校验。
        var source = PortalAttachmentPolicy.ValidateSourceSelection(
            isCurrent: true,
            resultOk: true,
            hasData: true,
            hasPermissionGrant: true,
            uris: [Candidate("content", "com.android.providers.media.documents")]);
        Assert.True(source.Allowed);
        Assert.Equal("PORTAL_SOURCE_OK", source.ReasonCode);

        // 阶段三：PNG/JPEG 逐字节无损复制与解码尺寸放行。
        using var pngInput = new MemoryStream(PngHead);
        using var pngOutput = new MemoryStream();
        await PortalTransfer.CopyAsync(pngInput, pngOutput, "image/png", PortalTransfer.ImageLimit, default);
        Assert.Equal(PngHead, pngOutput.ToArray());

        using var jpegInput = new MemoryStream(JpegHead);
        using var jpegOutput = new MemoryStream();
        await PortalTransfer.CopyAsync(jpegInput, jpegOutput, "image/jpeg", PortalTransfer.ImageLimit, default);
        Assert.Equal(JpegHead, jpegOutput.ToArray());

        var pngDims = PortalAttachmentPolicy.ValidateDecodedDimensions("image/png", "image/png", 640, 480);
        Assert.True(pngDims.Allowed);
        Assert.Equal("PORTAL_IMAGE_OK", pngDims.ReasonCode);
        var jpegDims = PortalAttachmentPolicy.ValidateDecodedDimensions("image/jpeg", "image/jpeg", 640, 480);
        Assert.True(jpegDims.Allowed);
        Assert.Equal("PORTAL_IMAGE_OK", jpegDims.ReasonCode);

        // 严格单次结算：二次结算返回 false 且不再回调。
        var coordinator = new PortalChooserCoordinator();
        var generation = new WebGeneration(5, 1);
        var settlements = new List<string?>();
        Assert.True(coordinator.TryBegin(1001, generation, settlements.Add));
        Assert.True(coordinator.HasPending);
        Assert.True(coordinator.TryComplete(1001, generation, "content://com.android.providers.media.documents/item/1"));
        Assert.False(coordinator.HasPending);
        Assert.Single(settlements);
        Assert.Equal("content://com.android.providers.media.documents/item/1", settlements[0]);

        Assert.False(coordinator.TryComplete(1001, generation, "content://com.android.providers.media.documents/item/2"));
        Assert.Single(settlements);
    }

    // W09-04 样本 2：中文与特殊文件名安全规范化且不产生路径穿越。
    [Fact]
    public void Sample2_ChineseAndSpecialNames_SanitizeSafelyWithoutTraversal()
    {
        Assert.Equal("设计稿_测试01", PortalTransfer.SanitizeAttachmentName("设计稿_测试 01.png"));
        Assert.Equal("evil", PortalTransfer.SanitizeAttachmentName("../../evil.png"));
        Assert.Equal("image", PortalTransfer.SanitizeAttachmentName(".png"));
        Assert.Equal("image", PortalTransfer.SanitizeAttachmentName("...png"));
        Assert.Equal("image", PortalTransfer.SanitizeAttachmentName("@@@.jpg"));
        Assert.Equal("image", PortalTransfer.SanitizeAttachmentName(null));
        Assert.Equal("image", PortalTransfer.SanitizeAttachmentName("   "));

        var longResult = PortalTransfer.SanitizeAttachmentName(new string('图', 80) + ".png");
        Assert.Equal(56, longResult.Length);
        Assert.Equal(new string('图', 56), longResult);
    }

    // W09-04 样本 3：多选请求回退为单选提示，多 URI 结果被拒绝。
    [Fact]
    public void Sample3_MultipleRequest_ShowsFallbackHintAndRejectsMultipleResultUris()
    {
        var decision = PortalAttachmentPolicy.EvaluateRequest(
            pageActive: true,
            copying: false,
            hasPendingChooser: false,
            hasPendingExport: false,
            committedCount: 0,
            hasOptions: true,
            captureEnabled: false,
            mode: 1,
            acceptTypes: null);
        Assert.True(decision.Allowed);
        Assert.True(decision.IsMultipleFallback);
        Assert.Contains("当前仅支持单张图片，暂不支持多选", decision.PromptMessage);

        var selection = PortalAttachmentPolicy.ValidateSourceSelection(
            isCurrent: true,
            resultOk: true,
            hasData: true,
            hasPermissionGrant: true,
            uris:
            [
                Candidate("content", "com.android.providers.media.documents"),
                Candidate("content", "com.google.android.apps.docs.storage")
            ]);
        Assert.False(selection.Allowed);
        Assert.Equal("PORTAL_SOURCE_COUNT", selection.ReasonCode);
    }

    // W09-04 样本 4：外部云盘放行，非 content、空授权方、本应用授权方与缺授权均拒绝。
    [Fact]
    public void Sample4_CloudAndUntrustedSources_EnforceContentAndGrantRules()
    {
        // 外部云盘 content:// + 读授权：放行。
        var cloud = PortalAttachmentPolicy.ValidateSourceSelection(
            true, true, true, true,
            [Candidate("content", "com.google.android.apps.docs.storage")]);
        Assert.True(cloud.Allowed);
        Assert.Equal("PORTAL_SOURCE_OK", cloud.ReasonCode);

        // file:// 方案：拒绝。
        var file = PortalAttachmentPolicy.ValidateSourceSelection(
            true, true, true, true,
            [Candidate("file", "com.android.providers.media.documents")]);
        Assert.False(file.Allowed);
        Assert.Equal("PORTAL_SOURCE_SCHEME", file.ReasonCode);

        // 空 authority：拒绝。
        foreach (var authority in new string?[] { "", null })
        {
            var noAuthority = PortalAttachmentPolicy.ValidateSourceSelection(
                true, true, true, true,
                [Candidate("content", authority)]);
            Assert.False(noAuthority.Allowed);
            Assert.Equal("PORTAL_SOURCE_AUTHORITY", noAuthority.ReasonCode);
        }

        // 本应用自身授权方（含 webcheck）：拒绝。
        foreach (var selfAuthority in new[] { "io.github.maiji1990.dshmobile", "io.github.maiji1990.dshmobile.webcheck" })
        {
            var self = PortalAttachmentPolicy.ValidateSourceSelection(
                true, true, true, true,
                [Candidate("content", selfAuthority)]);
            Assert.False(self.Allowed);
            Assert.Equal("PORTAL_SOURCE_SELF", self.ReasonCode);
        }

        // 缺少读授权：拒绝。
        var noGrant = PortalAttachmentPolicy.ValidateSourceSelection(
            true, true, true, false,
            [Candidate("content", "com.google.android.apps.docs.storage")]);
        Assert.False(noGrant.Allowed);
        Assert.Equal("PORTAL_SOURCE_NO_GRANT", noGrant.ReasonCode);
    }

    // W09-04 样本 5：不支持的 MIME/系统捕获与文件魔数不符被干净拒绝。
    [Fact]
    public async Task Sample5_UnsupportedMimeAndMagicMismatch_RejectCleanly()
    {
        foreach (var mime in new[] { "image/gif", "image/webp", "application/pdf" })
        {
            var rejected = PortalAttachmentPolicy.EvaluateRequest(
                pageActive: true,
                copying: false,
                hasPendingChooser: false,
                hasPendingExport: false,
                committedCount: 0,
                hasOptions: true,
                captureEnabled: false,
                mode: 0,
                acceptTypes: [mime]);
            Assert.False(rejected.Allowed);
            Assert.Equal("PORTAL_MIME_UNSUPPORTED", rejected.ReasonCode);
            Assert.Equal(PortalAttachmentPolicy.PromptText, rejected.PromptMessage);
        }

        var capture = PortalAttachmentPolicy.EvaluateRequest(
            pageActive: true, copying: false, hasPendingChooser: false, hasPendingExport: false,
            committedCount: 0, hasOptions: true, captureEnabled: true, mode: 0, acceptTypes: null);
        Assert.False(capture.Allowed);
        Assert.Equal("PORTAL_CAPTURE_UNSUPPORTED", capture.ReasonCode);

        // 宣称 PNG 但实际写入 JPEG 头：复制阶段拒绝。
        using var jpegInput = new MemoryStream(JpegHead);
        var jpegMismatch = await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(jpegInput, Stream.Null, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal("PORTAL_FILE_REJECTED", jpegMismatch.Message);

        // 宣称 PNG 但实际写入 GIF 头：复制阶段拒绝。
        byte[] gifHead = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0, 0, 0, 0, 0, 0];
        using var gifInput = new MemoryStream(gifHead);
        var gifMismatch = await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(gifInput, Stream.Null, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal("PORTAL_FILE_REJECTED", gifMismatch.Message);

        // 解码 MIME 与请求声明不一致：拒绝。
        var mimeMismatch = PortalAttachmentPolicy.ValidateDecodedDimensions("image/png", "image/jpeg", 640, 480);
        Assert.False(mimeMismatch.Allowed);
        Assert.Equal("PORTAL_IMAGE_MIME", mimeMismatch.ReasonCode);
    }

    // W09-04 样本 6：未知长度超限、空文件、非法尺寸与页面选取上限均拒绝。
    [Fact]
    public async Task Sample6_UnknownLengthOversizeEmptyAndPageLimit_RejectCleanly()
    {
        // 未知长度（CanSeek=false）分块流：超出 ImageLimit 拒绝。
        var headerChunk = new byte[65536];
        PngHead.CopyTo(headerChunk, 0);
        var zeros = new byte[65536];
        var sent = 0;
        var oversize = new ChunkedStream(() =>
        {
            sent++;
            return sent == 1 ? headerChunk : zeros;
        });
        Assert.False(oversize.CanSeek);
        var oversizeError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(oversize, Stream.Null, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal("PORTAL_FILE_REJECTED", oversizeError.Message);

        // 0 字节：拒绝为空文件。
        var emptyError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            PortalTransfer.CopyAsync(new ChunkedStream(() => null), Stream.Null, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal("PORTAL_FILE_EMPTY", emptyError.Message);

        // 解码尺寸：超像素上限与非法宽高拒绝。
        var pixels = PortalAttachmentPolicy.ValidateDecodedDimensions("image/png", "image/png", 6001, 4000);
        Assert.False(pixels.Allowed);
        Assert.Equal("PORTAL_IMAGE_PIXELS", pixels.ReasonCode);

        var size = PortalAttachmentPolicy.ValidateDecodedDimensions("image/png", "image/png", 0, 100);
        Assert.False(size.Allowed);
        Assert.Equal("PORTAL_IMAGE_SIZE", size.ReasonCode);

        // 每页选取次数上限：已提交 8 次后拒绝。
        var limitDecision = PortalAttachmentPolicy.EvaluateRequest(
            pageActive: true, copying: false, hasPendingChooser: false, hasPendingExport: false,
            committedCount: PortalAttachmentPolicy.MaxPicksPerPage, hasOptions: true, captureEnabled: false, mode: 0, acceptTypes: null);
        Assert.False(limitDecision.Allowed);
        Assert.Equal("PORTAL_ATTACH_LIMIT", limitDecision.ReasonCode);
    }

    // W09-04 样本 7：权限撤销、IO 中断、取消、重复取消与旋转换代均最多结算一次。
    [Fact]
    public async Task Sample7_PermissionRevokeIoInterruptCancelReplaceAndRotation_SettleAtMostOnce()
    {
        // 权限撤销（UnauthorizedAccessException）在第 2 块立即中断。
        var readCount = 0;
        using var revokedOutput = new MemoryStream();
        var revoked = new ChunkedStream(() =>
        {
            readCount++;
            if (readCount == 1) return PngHead;
            throw new UnauthorizedAccessException("revoked");
        });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            PortalTransfer.CopyAsync(revoked, revokedOutput, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal(PngHead.Length, revokedOutput.Length);

        // IO 中断在第 2 块立即中断。
        readCount = 0;
        using var ioOutput = new MemoryStream();
        var ioBroken = new ChunkedStream(() =>
        {
            readCount++;
            if (readCount == 1) return PngHead;
            throw new IOException("broken");
        });
        await Assert.ThrowsAsync<IOException>(() =>
            PortalTransfer.CopyAsync(ioBroken, ioOutput, "image/png", PortalTransfer.ImageLimit, default));
        Assert.Equal(PngHead.Length, ioOutput.Length);

        // 已取消的 CancellationToken：立即中断且不写入。
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var canceledOutput = new MemoryStream();
        var canceledStream = new ChunkedStream(() => PngHead);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PortalTransfer.CopyAsync(canceledStream, canceledOutput, "image/png", PortalTransfer.ImageLimit, cts.Token));
        Assert.Equal(0, canceledOutput.Length);

        // Cancel 幂等：重复两次仅回调一次 null。
        var cancelCoordinator = new PortalChooserCoordinator();
        var cancelGeneration = new WebGeneration(5, 1);
        var cancelSettlements = new List<string?>();
        Assert.True(cancelCoordinator.TryBegin(10, cancelGeneration, cancelSettlements.Add));
        Assert.True(cancelCoordinator.HasPending);
        cancelCoordinator.Cancel();
        cancelCoordinator.Cancel();
        Assert.False(cancelCoordinator.HasPending);
        Assert.Single(cancelSettlements);
        Assert.Null(cancelSettlements[0]);
        Assert.False(cancelCoordinator.TryComplete(10, cancelGeneration, "content://late/uri"));
        Assert.Single(cancelSettlements);

        // 并发 TryBegin：已有挂起及竞态时只允许一次成功。
        var busyCoordinator = new PortalChooserCoordinator();
        Assert.True(busyCoordinator.TryBegin(20, cancelGeneration, _ => { }));
        Assert.False(busyCoordinator.TryBegin(21, cancelGeneration, _ => { }));
        Assert.Equal(20, busyCoordinator.RequestCode);

        var raceCoordinator = new PortalChooserCoordinator();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attemptA = Task.Run(async () =>
        {
            await gate.Task;
            return raceCoordinator.TryBegin(31, cancelGeneration, _ => { });
        });
        var attemptB = Task.Run(async () =>
        {
            await gate.Task;
            return raceCoordinator.TryBegin(32, cancelGeneration, _ => { });
        });
        gate.SetResult();
        var raceResults = await Task.WhenAll(attemptA, attemptB);
        Assert.Equal(1, raceResults.Count(r => r));
        Assert.True(raceCoordinator.HasPending);

        // 旋转换代与错误请求号：不得结算旧回调，也不得投递到新目标。
        var rotationCoordinator = new PortalChooserCoordinator();
        var oldGeneration = new WebGeneration(5, 0);
        var newGeneration = new WebGeneration(5, 1);
        var oldSettlements = new List<string?>();
        Assert.True(rotationCoordinator.TryBegin(100, oldGeneration, oldSettlements.Add));

        // 新代次结算旧请求号：拒绝且不回调。
        Assert.False(rotationCoordinator.TryComplete(100, newGeneration, "content://new-target/old"));
        Assert.Empty(oldSettlements);
        Assert.True(rotationCoordinator.HasPending);

        // 错误请求号结算：拒绝且不回调。
        Assert.False(rotationCoordinator.TryComplete(999, oldGeneration, "content://wrong-code/uri"));
        Assert.Empty(oldSettlements);
        Assert.True(rotationCoordinator.HasPending);

        // 旧页面取消后，为新目标登记请求。
        rotationCoordinator.Cancel();
        Assert.Single(oldSettlements);
        Assert.Null(oldSettlements[0]);

        var newSettlements = new List<string?>();
        Assert.True(rotationCoordinator.TryBegin(200, newGeneration, newSettlements.Add));
        Assert.Equal(newGeneration, rotationCoordinator.BoundGeneration);

        // 旧代次/旧请求号的迟到结果绝不投递到新目标。
        Assert.False(rotationCoordinator.TryComplete(100, oldGeneration, "content://stale/1"));
        Assert.False(rotationCoordinator.TryComplete(100, newGeneration, "content://stale/2"));
        Assert.False(rotationCoordinator.TryComplete(200, oldGeneration, "content://stale/3"));
        Assert.Empty(newSettlements);
        Assert.True(rotationCoordinator.HasPending);

        // 正确代次与请求号：单次结算。
        Assert.True(rotationCoordinator.TryComplete(200, newGeneration, "content://new-target/ok"));
        Assert.Single(newSettlements);
        Assert.Equal("content://new-target/ok", newSettlements[0]);
        Assert.False(rotationCoordinator.TryComplete(200, newGeneration, "content://new-target/late"));
        Assert.Single(newSettlements);
    }

    private static PortalAttachmentPolicy.PortalSourceCandidate Candidate(string? scheme, string? authority)
        => new(scheme, authority);

    // 不可寻址、未知长度的分块流：用于验证复制边界的拒绝与中断。
    private sealed class ChunkedStream(Func<byte[]?> nextChunk) : Stream
    {
        private byte[]? _pending;
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadCore(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => ReadCore(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(ReadCore(buffer.Span));
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int ReadCore(Span<byte> destination)
        {
            if (destination.Length == 0) return 0;
            if (_pending is null || _offset >= _pending.Length)
            {
                _pending = nextChunk();
                _offset = 0;
                if (_pending is null) return 0;
            }
            var current = _pending;
            var count = Math.Min(destination.Length, current.Length - _offset);
            current.AsSpan(_offset, count).CopyTo(destination);
            _offset += count;
            return count;
        }
    }
}
