#region

using System.Globalization;
using System.Text.Json;

#endregion

namespace DshMobile.Runtime.Updates;

/// <summary>
///     Phases of one online update (vNext PR-05 / ADR-0049); only <see cref="Committed" />, <see cref="HandedOff" /> and
///     <see cref="Failed" /> are terminal.
/// </summary>
public static class UpdatePhases
{
    public const string Downloading = "DOWNLOADING";
    public const string Verified = "VERIFIED";
    public const string Stopping = "STOPPING";
    public const string Swapping = "SWAPPING";
    public const string Probing = "PROBING";
    public const string Committed = "COMMITTED";
    public const string RollingBack = "ROLLING_BACK";
    public const string Failed = "FAILED";

    /// <summary>App APK 正在移交给系统安装器（ADR-0049）；尚未完成，可被下次启动结算。</summary>
    public const string Installing = "INSTALLING";

    /// <summary>
    ///     App APK 已移交系统安装器（终态）。系统接管后会杀死本进程；下次启动不得把它误报为
    ///     <see cref="UpdateTransactionCodes.Interrupted" />。
    /// </summary>
    public const string HandedOff = "HANDED_OFF";

    public static bool IsTerminal(string phase)
    {
        return phase is Committed or HandedOff or Failed;
    }
}

/// <summary>Stable codes of the update transaction (shown as-is; never mapped to success).</summary>
public static class UpdateTransactionCodes
{
    public const string NothingToInstall = "UPDATE_NOTHING_TO_INSTALL";
    public const string HealthFailed = "UPDATE_HEALTH_FAILED";
    public const string Interrupted = "UPDATE_INTERRUPTED";
    public const string RollbackFailed = "UPDATE_ROLLBACK_FAILED";
    public const string NotSupported = "UPDATE_KIND_NOT_SUPPORTED";
    public const string Busy = "UPDATE_BUSY";

    /// <summary>本构建没有可用的 App 安装器实现（ADR-0049）。</summary>
    public const string AppInstallerUnavailable = "APP_INSTALLER_UNAVAILABLE";

    /// <summary>用户尚未授予“安装未知应用”权限；需引导至系统设置，不得绕过。</summary>
    public const string AppInstallPermissionRequired = "APP_INSTALL_PERMISSION_REQUIRED";

    /// <summary>APK 文件缺失、无法读取或结构无效。</summary>
    public const string AppApkInvalid = "APP_APK_INVALID";

    /// <summary>APK 的包名与当前应用不一致。</summary>
    public const string AppPackageMismatch = "APP_PACKAGE_MISMATCH";

    /// <summary>APK 的 versionCode 不高于当前已安装版本。</summary>
    public const string AppVersionDowngrade = "APP_VERSION_DOWNGRADE";

    /// <summary>APK 的签名证书与当前已安装应用不一致。</summary>
    public const string AppSignatureMismatch = "APP_SIGNATURE_MISMATCH";

    /// <summary>系统安装会话启动或提交失败。</summary>
    public const string AppInstallFailed = "APP_INSTALL_FAILED";

    /// <summary>用户在系统安装确认页取消。</summary>
    public const string AppInstallCancelled = "APP_INSTALL_CANCELLED";
}

/// <summary>The last (or current) update transaction, as persisted.</summary>
public sealed record UpdateState
(
    string Phase,
    string Kind,
    string Version,
    string Sha256,
    string Channel,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    string? Code,
    string? Message
);

/// <summary>
///     Durable record of the update transaction (<c>files/dshmobile-runtime/update-state.json</c>), written before each
///     phase starts. It is what the UI shows after a restart; the <b>disk state</b> of the layer is owned by the layer
///     installer's own journal (a killed health check is undone by the next sync), so this record never drives file
///     operations — <see cref="SettleInterrupted" /> only reports that a transaction did not finish.
/// </summary>
public sealed class UpdateStateStore(RuntimeLayout layout)
{
    public const string FileName = "update-state.json";

    public string FilePath => Path.Combine(layout.HostStateDir, FileName);

    public UpdateState? Read()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(FilePath));
            var r = doc.RootElement;

            string S(string n)
            {
                return r.GetProperty(n).GetString() ?? "";
            }

            string? O(string n)
            {
                return r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            }

            DateTimeOffset T(string n)
            {
                return DateTimeOffset.Parse(S(n), CultureInfo.InvariantCulture);
            }

            return new UpdateState
                (
                 S("phase"), S("kind"), S("version"), S("sha256"), S("channel"), T("startedAt"), T("updatedAt"),
                 O("code"), O("message")
                );
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                    or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return new UpdateState
                (
                 UpdatePhases.Failed, "", "", "", "", DateTimeOffset.MinValue, DateTimeOffset.MinValue,
                 UpdateTransactionCodes.Interrupted, $"{FileName} unreadable: {e.Message}"
                );
        }
    }

    /// <summary>Durable write (temp file, fsync, rename). A failure is swallowed: the record is informational.</summary>
    public void Write(UpdateState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        try
        {
            Directory.CreateDirectory(layout.HostStateDir);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("phase", s.Phase);
                w.WriteString("kind", s.Kind);
                w.WriteString("version", s.Version);
                w.WriteString("sha256", s.Sha256);
                w.WriteString("channel", s.Channel);
                w.WriteString("startedAt", s.StartedAt.ToString("O", CultureInfo.InvariantCulture));
                w.WriteString("updatedAt", s.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
                if (s.Code is not null) w.WriteString("code", s.Code);
                if (s.Message is not null) w.WriteString("message", s.Message);
                w.WriteEndObject();
            }

            var tmp = FilePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(ms.ToArray());
                fs.Flush(true);
            }

            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    ///     After a restart: a record left in a non-terminal phase means the process died mid-update. It becomes
    ///     <see cref="UpdatePhases.Failed" /> / <see cref="UpdateTransactionCodes.Interrupted" /> (the layer itself was
    ///     already
    ///     restored by the installer's journal). Returns the settled record, or null when there was nothing to settle.
    /// </summary>
    public UpdateState? SettleInterrupted(DateTimeOffset now)
    {
        if (Read() is not { } s || UpdatePhases.IsTerminal(s.Phase)) return null;
        var settled = s with
        {
            Phase = UpdatePhases.Failed,
            UpdatedAt = now,
            Code = UpdateTransactionCodes.Interrupted,
            Message = $"the app stopped during {s.Phase}; the layer from before the update is kept"
        };
        Write(settled);
        return settled;
    }
}

/// <summary>
///     可在线安装的目标制品（DSH 层、Runtime 基础包与/或 App APK），以及不可安装行的原因说明
///     （ADR-0024 / ADR-0029 / ADR-0049）。层安装与 APK 安装分属不同事务，不混合执行。
/// </summary>
public sealed record UpdatePlan
    (ReleaseArtifact? Dsh, IReadOnlyList<string> Notes, ReleaseArtifact? Runtime = null, ReleaseArtifact? App = null)
{
    /// <summary>是否存在可在线安装的层制品（Runtime 或 DSH）。</summary>
    public bool HasLayerWork => Runtime is not null || Dsh is not null;

    /// <summary>是否存在可安装的 App APK 更新。</summary>
    public bool HasAppUpdate => App is not null;

    /// <summary>是否存在任意可在线安装的制品（层或 App）。</summary>
    public bool HasWork => HasLayerWork || HasAppUpdate;
}

/// <summary>
///     从已验签的版本目录规划在线安装项（vNext PR-05 / ADR-0029 / ADR-0049）：支持 DSH 层、Runtime 基础包
///     （base / node / android-side）以及两者的联合事务安装（均具备 probing 暂存旧层、健康检查通过后提交、失败自动恢复机制）；
///     App APK 作为独立目标交给 Android PackageInstaller，不与层替换混在同一事务中。
/// </summary>
public static class UpdatePlanner
{
    public static UpdatePlan Plan(IReadOnlyList<ReleaseChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var notes = new List<string>();
        ReleaseArtifact? runtime = null;
        ReleaseArtifact? dsh = null;
        ReleaseArtifact? app = null;
        foreach (var c in choices)
            switch (c.Kind)
            {
                case ReleaseKinds.Runtime:
                    runtime = c.Update;
                    foreach (var o in c.Offers.Where
                                 (o => o.BlockedBy is not null && (c.Installed is null || Versions.IsNewer
                                                                       (o.Artifact.Version, c.Installed))
                                 ))
                        notes.Add($"runtime {o.Artifact.Version}: {o.BlockedBy}");
                    break;
                case ReleaseKinds.Dsh:
                    dsh = c.Update;
                    foreach (var o in c.Offers.Where
                                 (o => o.BlockedBy is not null && (c.Installed is null || Versions.IsNewer
                                                                       (o.Artifact.Version, c.Installed))
                                 ))
                        notes.Add($"dsh {o.Artifact.Version}: {o.BlockedBy}");
                    break;
                case ReleaseKinds.Node when c.Update is { } n:
                    notes.Add
                        (
                         $"node {n.Version}: ships in the runtime bundle; {UpdateTransactionCodes.NotSupported} on its own"
                        );
                    break;
                case ReleaseKinds.App:
                    app = c.Update;
                    foreach (var o in c.Offers.Where
                                 (o => o.BlockedBy is not null && (c.Installed is null || Versions.IsNewer
                                                                       (o.Artifact.Version, c.Installed))
                                 ))
                        notes.Add($"app {o.Artifact.Version}: {o.BlockedBy}");
                    break;
            }

        return new UpdatePlan(dsh, notes, runtime, app);
    }
}
