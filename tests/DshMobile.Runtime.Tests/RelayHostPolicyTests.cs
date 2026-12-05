#region

using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.A11y;
using DshMobile.Runtime.Automation.Relay.Exec.Direct;
using DshMobile.Runtime.Automation.Relay.Exec.Shizuku;
using DshMobile.Runtime.Automation.Relay.Interlock;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     切片 S1：<see cref="RelayHost" /> 暴露的策略控制接口与 <c>PolicyChanged</c> 事件；
///     停止会话必须把限时托管回落安全审批并清空授权。
/// </summary>
public sealed class RelayHostPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "relay-policy-" + Guid.NewGuid().ToString("N"));

    public RelayHostPolicyTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private RelayHost NewHost
        (TimeProvider? time = null, IDirectPlatform? direct = null, long? inlineWaitMs = null)
    {
        return new RelayHost
            (
             new RelayHostPlatform
             {
                 FilesDir = _root,
                 SelfPackage = "org.example.dshmobile",
                 SdkInt = 35,
                 Prefs = new MemoryPrefs(),
                 A11y = Stub.Of<IA11yPlatform>(),
                 Direct = direct ?? Stub.Of<IDirectPlatform>(),
                 Audio = Stub.Of<IAudioRecorder>(),
                 Projection = Stub.Of<IProjectionPlatform>(),
                 Shizuku = Stub.Of<IShizukuPlatform>(),
                 DeviceFacts = () => new RelaySystemFacts
                     (35, true, true, false, false, false, new HashSet<string>(), false),
                 UiInForeground = () => true,
                 AppInForeground = () => false,
                 ApprovalInlineWaitMs = inlineWaitMs ?? InterlockQueue.InlineApprovalWaitMs,
                 Time = time ?? TimeProvider.System
             }
            );
    }

    [Fact]
    public void PolicyModeControls_ForwardEvents_AndStopClearsTheTimedSession()
    {
        using var host = NewHost();
        host.StartInline();
        Assert.Equal(RelayRuntimePhase.Running, host.Phase);

        var seen = new List<RelayPolicyStatus>();
        host.PolicyChanged += seen.Add;
        Assert.Equal(RelayPolicyMode.SafeAsk, host.PolicyStatus.Mode);

        host.SetPolicyMode(RelayPolicyMode.TimedSession, TimeSpan.FromMinutes(5), 3);
        var timed = host.PolicyStatus;
        Assert.Equal(RelayPolicyMode.TimedSession, timed.Mode);
        Assert.Equal(3, timed.MaxSteps);
        Assert.Equal(3, timed.RemainingSteps);
        Assert.Single(seen);

        host.SetPolicyMode(RelayPolicyMode.ReadOnly);
        Assert.Equal(RelayPolicyMode.ReadOnly, host.PolicyStatus.Mode);
        Assert.Equal(2, seen.Count);

        host.RevokeSessionGrants();
        Assert.Equal(3, seen.Count);
        Assert.False(host.PolicyStatus.HasActiveSessionGrants);

        // 停止会话：限时托管回落安全审批，并再次触发事件。
        host.SetPolicyMode(RelayPolicyMode.TimedSession, TimeSpan.FromMinutes(5), 3);
        Assert.Equal(4, seen.Count);
        host.Stop();
        Assert.Equal(RelayRuntimePhase.Stopped, host.Phase);
        Assert.Equal(RelayPolicyMode.SafeAsk, host.PolicyStatus.Mode);
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public async Task ApprovalAnsweredThroughResolveApproval_AfterNineSeconds_StillSucceeds()
    {
        var time = new FakeTimeProvider();
        using var host = NewHost(time, DirectStub.WithNoApps(), inlineWaitMs: 0);
        host.StartInline();
        Assert.Equal(RelayRuntimePhase.Running, host.Phase);

        var staging = Path.Combine(_root, "drop");
        Directory.CreateDirectory(staging);
        var temp = Path.Combine(staging, "late.json");
        File.WriteAllText
            (
             temp, """{"v":1,"id":"late","capability":"pkg.query","args":{},"ttlMs":30000}""",
             new UTF8Encoding(false)
            );
        File.Move(temp, Path.Combine(host.Paths.InboxDir, "late.json"));

        // Mailbox 要求文件在注入的单调时钟上“安静”SettleMs 后才处理。FakeTimeProvider 不会自己走，
        // 而 Mailbox 第一次看到 late.json 的时刻可能晚于固定的两次推进（线程池 / FileSystemWatcher 调度有抖动）；
        // 那时 _firstSeen 会被记在已经推进过的时间上，之后时钟不再前进，文件就永远跨不过 SettleMs，
        // 不会出现 request accepted。因此在文件仍留在 inbox（尚未被 Mailbox 领走）期间持续小步推进时钟；
        // 一旦文件进了 processing，审批窗口已从 gateStartedAt 起算，必须停止推进，否则会把 26.5 秒截止时刻推过去。
        var inboxFile = Path.Combine(host.Paths.InboxDir, "late.json");

        static string FileNames(string dir)
        {
            return Directory.Exists(dir)
                       ? string.Join(", ", Directory.EnumerateFiles(dir).Select(Path.GetFileName))
                       : "<missing>";
        }

        static string ReadLogText(string path)
        {
            try
            {
                using var stream = new FileStream
                    (path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException)
            {
                return "<relay.log is being written>";
            }
        }

        var sw = Stopwatch.StartNew();
        while (host.ApprovalRouting?.Request is null && sw.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (File.Exists(inboxFile)) time.Advance(TimeSpan.FromMilliseconds(350));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var request = host.ApprovalRouting?.Request;
        if (request is null)
            Assert.Fail
                (
                 $"审批请求未在 {sw.Elapsed} 内路由：phase={host.Phase}, " +
                 $"inbox=[{FileNames(host.Paths.InboxDir)}], outbox=[{FileNames(host.Paths.OutboxDir)}]"
                );

        Assert.Equal("pkg.query", request.Prompt.Capability);

        // 内联等待结束到停放续体接管之间有一个交接空档；易逝目标的迟到答案会被丢弃。
        // 先确认卡片仍在等待（Awaiting = true）再作答，避免把点击答进空档后一直等到真实超时。
        var awaitingBy = Stopwatch.StartNew();
        while (!request.Awaiting && awaitingBy.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(request.Awaiting, "审批卡片未进入等待状态");

        // 超过旧的 8 秒内联等待，再通过宿主公开的 ResolveApproval 回答。
        long MonoNow()
        {
            return time.GetTimestamp() * 1000 / time.TimestampFrequency;
        }

        var windowAtCard = request.Prompt.DeadlineAtMs - MonoNow();
        time.Advance(TimeSpan.FromMilliseconds(9_000));
        var windowAfterNine = request.Prompt.DeadlineAtMs - MonoNow();
        var resolved = host.ResolveApproval(InterlockChoice.AllowOnce, request.Id);
        var reply = await ReplyCode(host, "late");
        if (reply != "ok")
        {
            var logPath = Path.Combine(host.Paths.LogsDir, "relay.log");
            Assert.Fail
                (
                 $"reply={reply}, resolved={resolved}, windowAtCard={windowAtCard}ms, " +
                 $"windowAfterNine={windowAfterNine}ms, requestId={request.Id}, waited={sw.Elapsed} | " +
                 "relay.log: " + ReadLogText(logPath).Replace("\r", "").Replace("\n", " | ")
                );
        }
        host.Stop();
    }

    private static async Task<string> ReplyCode(RelayHost host, string id)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            var path = Path.Combine(host.Paths.OutboxDir, id + ".json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse
                    (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
                return doc.RootElement.GetProperty("ok").GetBoolean()
                           ? "ok"
                           : doc.RootElement.GetProperty("error").GetProperty("code").GetString()!;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("no reply for " + id);
    }

    private sealed class MemoryPrefs : IRelayPrefs
    {
        private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);

        public string? GetString(string file, string key)
        {
            return _strings.GetValueOrDefault(file + "/" + key);
        }

        public void PutString(string file, string key, string value)
        {
            _strings[file + "/" + key] = value;
        }

        public bool GetBoolean(string file, string key, bool defValue)
        {
            return defValue;
        }
    }

    /// <summary>Direct 平台替身：pkg.query 返回空的应用列表，其余成员返回默认值。</summary>
    public class DirectStub : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "LaunchableApps") return Array.Empty<(string, string)>();
            if (targetMethod?.Name == "get_AppPackage") return "org.example.dshmobile";
            var type = targetMethod?.ReturnType;
            return type is null || type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }

        public static IDirectPlatform WithNoApps()
        {
            return Create<IDirectPlatform, DirectStub>();
        }
    }

    /// <summary>返回默认值的接口替身（null / false / 0）。</summary>
    public class Stub : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod?.ReturnType;
            return type is null || type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }

        public static T Of<T>() where T : class
        {
            return Create<T, Stub>();
        }
    }
}
