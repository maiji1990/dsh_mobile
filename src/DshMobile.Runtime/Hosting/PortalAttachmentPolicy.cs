namespace DshMobile.Runtime.Hosting;

/// <summary>
/// 受限门户页附件授权与来源校验的纯托管策略。
/// </summary>
public static class PortalAttachmentPolicy
{
    /// <summary>
    /// 单张图片大小上限（字节）。
    /// </summary>
    public const int MaxImageBytes = PortalTransfer.ImageLimit;

    /// <summary>
    /// 单张图片解码像素上限。
    /// </summary>
    public const long MaxImagePixels = 24_000_000L;

    /// <summary>
    /// 每个页面最多允许的选取次数。
    /// </summary>
    public const int MaxPicksPerPage = 8;

    /// <summary>
    /// 支持的图片 MIME 类型。
    /// </summary>
    public static IReadOnlyList<string> SupportedMimeTypes { get; } = ["image/png", "image/jpeg"];

    /// <summary>
    /// 统一的附件选择提示文案。
    /// </summary>
    public const string PromptText = "仅支持单张 PNG 或 JPEG 图片，每页最多选取 8 次。";

    /// <summary>
    /// 附件选择请求的评估结果。
    /// </summary>
    public sealed record PortalAttachmentRequestDecision(
        bool Allowed,
        string ReasonCode,
        bool IsMultipleFallback,
        IReadOnlyList<string> AllowedMimes,
        string PromptMessage,
        string? RejectionHint);

    /// <summary>
    /// 评估一次文件选择请求是否允许以及允许的 MIME 与提示文案。
    /// </summary>
    public static PortalAttachmentRequestDecision EvaluateRequest(
        bool pageActive,
        bool copying,
        bool hasPendingChooser,
        bool hasPendingExport,
        int committedCount,
        bool hasOptions,
        bool captureEnabled,
        int mode,
        IEnumerable<string>? acceptTypes)
    {
        // 页面未激活：拒绝。
        if (!pageActive)
            return Reject("PORTAL_ATTACH_INACTIVE");

        // 正在复制或已有未结算的选择/导出：拒绝。
        if (copying || hasPendingChooser || hasPendingExport)
            return Reject("PORTAL_ATTACH_BUSY");

        // 达到每页选取次数上限：拒绝。
        if (committedCount >= MaxPicksPerPage)
            return Reject("PORTAL_ATTACH_LIMIT");

        // 无可用选项或请求了不支持的系统捕获：拒绝。
        if (!hasOptions || captureEnabled)
            return Reject("PORTAL_CAPTURE_UNSUPPORTED");

        // 选择模式仅支持单选（0）与多选（1）。
        if (mode is < 0 or > 1)
            return Reject("PORTAL_MODE_UNSUPPORTED");

        // 归一化并过滤 accept 类型：空白视为接受 PNG/JPEG 子集。
        var accepted = acceptTypes?
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().ToLowerInvariant())
            .Distinct()
            .ToList() ?? [];

        if (accepted.Count > 0)
        {
            // 仅允许通配、image/* 与具体 PNG/JPEG；出现其他类型且无任一可接受匹配时拒绝。
            var matches = new List<string>();
            foreach (var type in accepted)
            {
                if (type is "image/*" or "*/*" or "image/png" or "image/jpeg")
                {
                    if (type is "image/png" or "image/jpeg") matches.Add(type);
                    else
                    {
                        // 通配类型允许 PNG 与 JPEG。
                        matches.Add("image/png");
                        matches.Add("image/jpeg");
                    }
                }
                else if (type is "image/gif" or "image/webp" or "image/bmp" or "image/tiff" or "image/svg+xml")
                {
                    // 明确不支持的类型，继续检查是否有其他可接受匹配。
                    continue;
                }
            }

            // 若没有任何可接受的 PNG/JPEG 匹配，返回不支持 MIME。
            if (matches.Count == 0) return Reject("PORTAL_MIME_UNSUPPORTED");
            matches = matches.Distinct().ToList();
            accepted = matches;
            if (accepted.Count == 0) return Reject("PORTAL_MIME_UNSUPPORTED");

            var allowed = allowedFor(accepted);
            return Allow(allowed, mode);
        }

        // 无 accept 限制时，默认允许 PNG 与 JPEG。
        return Allow([.. SupportedMimeTypes], mode);

        static IEnumerable<string> allowedFor(List<string> acceptedTypes)
            => SupportedMimeTypes.Where(t => acceptedTypes.Contains(t));

        static PortalAttachmentRequestDecision Allow(IEnumerable<string> allowedMimes, int requestMode)
        {
            var mimes = allowedMimes.ToList();
            if (requestMode == 1)
            {
                return new PortalAttachmentRequestDecision(
                    true,
                    "PORTAL_ATTACH_OK",
                    true,
                    mimes,
                    "当前仅支持单张图片，暂不支持多选；将为您打开单选授权（8 MiB 以内的 PNG 或 JPEG）。",
                    null);
            }

            return new PortalAttachmentRequestDecision(
                true,
                "PORTAL_ATTACH_OK",
                false,
                mimes,
                "选择一张图片交给当前本机 DSH 页面？仅支持 8 MiB 以内的 PNG 或 JPEG。",
                null);
        }

        static PortalAttachmentRequestDecision Reject(string reasonCode)
            => new(false, reasonCode, false, [], PromptText, PromptText);
    }

    /// <summary>
    /// 来源 URI 的最小描述（仅方案与授权方，不含任何凭证）。
    /// </summary>
    public sealed record PortalSourceCandidate(string? Scheme, string? Authority);

    /// <summary>
    /// 校验系统返回的图片选择结果：必须唯一、来自系统内容提供方且不属于本应用自身授权方。
    /// </summary>
    public static (bool Allowed, string ReasonCode) ValidateSourceSelection(
        bool isCurrent,
        bool resultOk,
        bool hasData,
        bool hasPermissionGrant,
        IReadOnlyList<PortalSourceCandidate> uris)
    {
        if (!isCurrent) return (false, "PORTAL_SOURCE_STALE");
        if (!resultOk) return (false, "PORTAL_SOURCE_CANCELLED");
        if (!hasData) return (false, "PORTAL_SOURCE_NO_DATA");
        if (!hasPermissionGrant) return (false, "PORTAL_SOURCE_NO_GRANT");
        if (uris.Count != 1) return (false, "PORTAL_SOURCE_COUNT");

        var candidate = uris[0];
        if (!string.Equals(candidate.Scheme, "content", StringComparison.Ordinal))
            return (false, "PORTAL_SOURCE_SCHEME");
        if (string.IsNullOrEmpty(candidate.Authority))
            return (false, "PORTAL_SOURCE_AUTHORITY");
        if (candidate.Authority.StartsWith("io.github.maiji1990.dshmobile", StringComparison.Ordinal))
            return (false, "PORTAL_SOURCE_SELF");

        return (true, "PORTAL_SOURCE_OK");
    }

    /// <summary>
    /// 校验解码结果：MIME 必须与请求时声明一致，宽高为正且总像素不超过上限。
    /// </summary>
    public static (bool Allowed, string ReasonCode) ValidateDecodedDimensions(
        string? decodedMime, string expectedMime, int width, int height)
    {
        if (!string.Equals(decodedMime, expectedMime, StringComparison.Ordinal))
            return (false, "PORTAL_IMAGE_MIME");
        if (width <= 0 || height <= 0)
            return (false, "PORTAL_IMAGE_SIZE");
        if ((long)width * height > MaxImagePixels)
            return (false, "PORTAL_IMAGE_PIXELS");

        return (true, "PORTAL_IMAGE_OK");
    }
}

/// <summary>
/// 单会话文件选择协调器：登记挂起的授权请求并在代次与请求号匹配时单次结算。
/// </summary>
public sealed class PortalChooserCoordinator
{
    private Action<string?>? _settle;
    private readonly object _gate = new();

    /// <summary>
    /// 当前挂起请求号。
    /// </summary>
    public int RequestCode { get; private set; }

    /// <summary>
    /// 当前挂起请求绑定的代次。
    /// </summary>
    public WebGeneration BoundGeneration { get; private set; }

    /// <summary>
    /// 是否存在未结算的挂起请求。
    /// </summary>
    public bool HasPending => _settle != null;

    /// <summary>
    /// 尝试登记一次授权请求：若已有未结算会话则拒绝并返回 false。
    /// </summary>
    public bool TryBegin(int requestCode, WebGeneration generation, Action<string?> settle)
    {
        lock (_gate)
        {
            if (_settle != null) return false;

            RequestCode = requestCode;
            BoundGeneration = generation;
            _settle = settle;
            return true;
        }
    }

    /// <summary>
    /// 尝试结算挂起请求：仅当请求号与代次均匹配时取出回调并清空状态后单次调用回调；
    /// 否则（代次不符、请求号不符或已结算）不回调也不触发取消，返回 false。
    /// </summary>
    public bool TryComplete(int requestCode, WebGeneration currentGeneration, string? snapshotUri)
    {
        Action<string?>? callback;
        lock (_gate)
        {
            if (_settle == null || requestCode != RequestCode || currentGeneration != BoundGeneration)
                return false;

            callback = _settle;
            _settle = null;
            RequestCode = 0;
            BoundGeneration = default;
        }

        callback(snapshotUri);
        return true;
    }

    /// <summary>
    /// 取消挂起请求：若存在挂起会话则取出回调、清空状态并单次调用回调(null)；可幂等重复调用。
    /// </summary>
    public void Cancel()
    {
        Action<string?>? callback;
        lock (_gate)
        {
            if (_settle == null) return;

            callback = _settle;
            _settle = null;
            RequestCode = 0;
            BoundGeneration = default;
        }

        callback(null);
    }
}
