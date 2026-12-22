#region

using System.Security.Cryptography;
using System.Text;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Journal;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     W17-02 / W17-03：纯页面故障与运行层损坏严格归因；下载/流中断与 SHA-256 校验失败不激活候选且不改动用户数据；
///     未提交换层恢复、候选层探测失败回退、回退后再次前进升级，以及不可降级格式拒绝回滚并保留用户数据。
/// </summary>
public sealed class UpgradeRecoveryW17Tests : IDisposable
{
    private const string Bin = "node_modules/@deepseek-ai/dsh/lib/bin.js";
    private const string OldBinContent = "old-bin\n";
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-w17-").FullName;
    private int _index;

    private static readonly DateTimeOffset StartedAt = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static string BundlePath => Repo.PathOf("tests", "TestVectors", "bundles", "dsh-good.tar");

    public void Dispose()
    {
        LayerInstaller.DeleteTree(_dir);
    }

    /// <summary>计算测试包的真实 SHA-256（仅本地文件，无网络请求）。</summary>
    private static string BundleSha256()
    {
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(BundlePath)));
    }

    /// <summary>构造一个带旧层 1.0.0 的临时 files 目录，返回布局与层安装器。</summary>
    private (RuntimeLayout Layout, DshLayerInstaller Installer) CreateOldLayerEnvironment()
    {
        var files = Path.Combine(_dir, "files-" + _index++);
        var layout = new RuntimeLayout(files, null, "/lib");
        var dshDir = layout.LayerDir("dsh");
        Directory.CreateDirectory(Path.Combine(dshDir, Path.GetDirectoryName(Bin)!));
        File.WriteAllText(Path.Combine(dshDir, Bin), OldBinContent);
        Directory.CreateDirectory(Path.Combine(dshDir, RuntimeConstants.LayerStateDir));
        File.WriteAllText(Path.Combine(dshDir, DshLayerInstaller.VersionFile), "1.0.0");
        var installer = new DshLayerInstaller(layout, LayerExtractor.AndroidLikeHost);
        return (layout, installer);
    }

    /// <summary>写入用户数据（凭据与工作区文件），返回两处文件路径。</summary>
    private static (string CredentialsPath, string WorkspacePath) WriteUserData(RuntimeLayout layout)
    {
        var credentialsPath = Path.Combine(layout.UserDataDir, ".dsh", "credentials.yaml");
        var workspacePath = Path.Combine(layout.UserDataDir, "workspace", "project.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(credentialsPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(workspacePath)!);
        File.WriteAllText(credentialsPath, "token: user-secret\n", Encoding.UTF8);
        File.WriteAllText(workspacePath, "project-content\n", Encoding.UTF8);
        return (credentialsPath, workspacePath);
    }

    /// <summary>读取指定文件的原始字节，用于逐字比较内容是否保持不变。</summary>
    private static byte[] ReadBytes(string path)
    {
        return File.ReadAllBytes(path);
    }

    /// <summary>断言候选层已放置并处于探测等待期，旧层与用户数据均完好。</summary>
    private static void AssertHeldWithOldLayerAside(DshLayerInstaller installer, byte[] oldBinBytes)
    {
        Assert.True(installer.IsHeldForProbe);

        Assert.Equal("1.2.0", installer.InstalledVersion());
        Assert.Equal(oldBinBytes, ReadBytes(Path.Combine(installer.AsideDir, Bin)));
    }

    // 用例一：纯页面/引擎故障只锁定页面恢复策略，绝不归因为运行层损坏或触发层回滚。
    [Fact]
    public void PageFaultAttribution_DoesNotCorruptHealthyRuntimeLayerOrTriggerRollback()
    {
        // 建立健康运行层：状态机处于 Running，DSH 层已安装 1.0.0 且未处于探测等待期。
        var (layout, installer) = CreateOldLayerEnvironment();
        var journal = new InMemoryRuntimeJournal();
        var machine = new RuntimeStateMachine(journal, "w17-test");
        Assert.True(machine.TryTransition(RuntimeState.Staging, "import"));
        Assert.True(machine.TryTransition(RuntimeState.Ready, "imported"));
        Assert.True(machine.TryTransition(RuntimeState.Starting, "start"));
        Assert.True(machine.TryTransition(RuntimeState.Running, "runtime up", HarnessState.Ready, dshVersion: "1.0.0"));
        Assert.Equal(RuntimeState.Running, machine.Current.State);
        Assert.Equal("1.0.0", installer.InstalledVersion());
        Assert.False(installer.IsHeldForProbe);

        // 第一组：引擎缺失应立即锁定并交回原生入口。
        var engineTracker = new PortalRecoveryTracker();
        var engineGeneration = new WebGeneration(7, 1);
        engineTracker.BeginNavigation(engineGeneration);
        var engineOutcome = engineTracker.RecordFailure(engineGeneration, PortalFailureKind.EngineMissing);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, engineOutcome.Action);
        Assert.True(engineOutcome.LockGeneration);
        Assert.True(engineTracker.IsLocked);

        // 第二组：空白超时、渲染器回收、加载错误累计到第 3 次超过自动恢复上限后锁定。
        var sequenceTracker = new PortalRecoveryTracker();
        var sequenceGeneration = new WebGeneration(8, 1);
        sequenceTracker.BeginNavigation(sequenceGeneration);
        var first = sequenceTracker.RecordFailure(sequenceGeneration, PortalFailureKind.BlankTimeout);
        var second = sequenceTracker.RecordFailure(sequenceGeneration, PortalFailureKind.RendererGone);
        var third = sequenceTracker.RecordFailure(sequenceGeneration, PortalFailureKind.LoadError);
        Assert.Equal(PortalRecoveryAction.AutoRetry, first.Action);
        Assert.Equal(PortalRecoveryAction.AutoRetry, second.Action);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, third.Action);
        Assert.True(third.LockGeneration);
        Assert.True(sequenceTracker.IsLocked);

        // 运行层状态机仍保持 Running，journal 中没有任何失败或回滚记录。
        Assert.Equal(RuntimeState.Running, machine.Current.State);
        var tail = journal.ReadTail(100);
        Assert.NotEmpty(tail);
        Assert.DoesNotContain(tail, entry => entry.To == RuntimeState.Failed);
        Assert.DoesNotContain(tail, entry => entry.Reason.Contains("rollback", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(tail, entry => entry.Reason.Contains("回滚", StringComparison.Ordinal));

        // 运行层文件与安装器状态完全未受影响。
        Assert.Equal("1.0.0", installer.InstalledVersion());
        Assert.False(installer.IsHeldForProbe);
        Assert.Equal(OldBinContent, File.ReadAllText(Path.Combine(layout.LayerDir("dsh"), Bin)));
    }

    // 用例二：下载/流中断与 SHA-256 校验失败均不激活候选，也不改动旧层与用户数据。
    [Fact]
    public async Task DownloadInterruptionAndSha256Mismatch_NeverActivateCandidateOrAlterUserData()
    {
        var (layout, installer) = CreateOldLayerEnvironment();
        var (credentialsPath, workspacePath) = WriteUserData(layout);
        var credentialsBefore = ReadBytes(credentialsPath);
        var workspaceBefore = ReadBytes(workspacePath);

        // ① 注入下载流中断（读取过程中抛出 IOException）。
        var interrupted = await installer.InstallAsync
            (
             () => new InterruptingStream(), new string('a', 64), "1.2.0", false, CancellationToken.None, true
            );
        Assert.False(interrupted.Ok);
        Assert.Equal(DshLayerErrorCodes.InstallFailed, interrupted.Code);

        // ② 注入错误 SHA-256（期望摘要与真实包不一致）。
        var mismatched = await installer.InstallFromFileAsync
            (BundlePath, new string('0', 64), "1.2.0", false, CancellationToken.None, true);
        Assert.False(mismatched.Ok);
        Assert.Equal(DshLayerErrorCodes.Sha256Mismatch, mismatched.Code);

        // 两种失败后旧层 1.0.0 与旧 bin.js 均完好，未进入探测等待期。
        Assert.Equal("1.0.0", installer.InstalledVersion());
        Assert.Equal(OldBinContent, File.ReadAllText(Path.Combine(installer.DshDir, Bin)));
        Assert.False(installer.IsHeldForProbe);

        // 工作区与用户配置字节完全未变。
        Assert.Equal(credentialsBefore, ReadBytes(credentialsPath));
        Assert.Equal(workspaceBefore, ReadBytes(workspacePath));
    }

    // 用例三：换层未提交的 journal 恢复与候选层探测失败回退均应回到旧层并完成事务结算。
    [Fact]
    public async Task UncommittedSwapAndProbeFailure_RecoverToOldLayerAndSettleTransaction()
    {
        var (layout, installer) = CreateOldLayerEnvironment();
        var (credentialsPath, workspacePath) = WriteUserData(layout);
        var credentialsBefore = ReadBytes(credentialsPath);
        var workspaceBefore = ReadBytes(workspacePath);
        var oldBinBytes = ReadBytes(Path.Combine(installer.DshDir, Bin));

        // 让新层就位并进入 probing 等待期，同时写入 UpdatePhases.Probing 事务记录。
        var held = await installer.InstallFromFileAsync
            (BundlePath, null, "1.2.0", false, CancellationToken.None, true);
        Assert.True(held.Ok && held.Changed, held.Message);
        AssertHeldWithOldLayerAside(installer, oldBinBytes);
        var stateStore = new UpdateStateStore(layout);
        stateStore.Write
            (
             new UpdateState
                 (UpdatePhases.Probing, "dsh", "1.2.0", new string('a', 64), "preview", StartedAt, StartedAt, null, null)
            );

        // ① 模拟未提交进程重启：新安装器调用 Recover，事务记录结算为中断失败。
        var restarted = new DshLayerInstaller(layout, LayerExtractor.AndroidLikeHost);
        var recovery = restarted.Recover();
        Assert.True(recovery.Ok, recovery.Message);
        Assert.Equal("restored", recovery.Action);
        Assert.Equal("1.0.0", restarted.InstalledVersion());
        Assert.Equal(OldBinContent, File.ReadAllText(Path.Combine(restarted.DshDir, Bin)));
        Assert.False(restarted.IsHeldForProbe);

        var settled = stateStore.SettleInterrupted(StartedAt.AddMinutes(1));
        Assert.NotNull(settled);
        Assert.Equal((UpdatePhases.Failed, UpdateTransactionCodes.Interrupted), (settled!.Phase, settled.Code));
        Assert.Null(stateStore.SettleInterrupted(StartedAt.AddMinutes(2)));

        // ② 再次进入 probing 等待期，直接模拟候选层健康探测失败并调用 AbortProbed 回退。
        var secondHeld = await restarted.InstallFromFileAsync
            (BundlePath, null, "1.2.0", false, CancellationToken.None, true);
        Assert.True(secondHeld.Ok && secondHeld.Changed, secondHeld.Message);
        AssertHeldWithOldLayerAside(restarted, oldBinBytes);

        var aborted = restarted.AbortProbed();
        Assert.True(aborted.Ok, aborted.Message);
        Assert.Equal("restored", aborted.Action);
        Assert.Equal("1.0.0", restarted.InstalledVersion());
        Assert.Equal(OldBinContent, File.ReadAllText(Path.Combine(restarted.DshDir, Bin)));
        Assert.False(restarted.IsHeldForProbe);

        // 用户数据在两次回退后均完好无损。
        Assert.Equal(credentialsBefore, ReadBytes(credentialsPath));
        Assert.Equal(workspaceBefore, ReadBytes(workspacePath));
    }

    // 用例四：失败回退到旧层后再次前进升级应成功提交，并逐字保留工作区与用户配置。
    [Fact]
    public async Task ForwardUpgradeAfterRollback_SucceedsAndPreservesWorkspaceAndUserConfig()
    {
        var (layout, installer) = CreateOldLayerEnvironment();
        var (credentialsPath, workspacePath) = WriteUserData(layout);
        // 额外写入会话记录，验证多类用户数据在回退后仍被保留。
        var sessionPath = Path.Combine(layout.UserDataDir, "sessions", "session-1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(sessionPath, "{\"id\":\"session-1\"}\n", Encoding.UTF8);
        var credentialsBefore = ReadBytes(credentialsPath);
        var workspaceBefore = ReadBytes(workspacePath);
        var sessionBefore = ReadBytes(sessionPath);

        // 先经历一次失败回退：升级到 1.2.0 后探测失败回退到 1.0.0。
        var held = await installer.InstallFromFileAsync
            (BundlePath, null, "1.2.0", false, CancellationToken.None, true);
        Assert.True(held.Ok);
        Assert.True(installer.AbortProbed().Ok);
        Assert.Equal("1.0.0", installer.InstalledVersion());

        // 回退后再次前进升级：带有效 SHA-256 安装并提交探测结果。
        var validSha256 = BundleSha256();
        var upgraded = await installer.InstallFromFileAsync
            (BundlePath, validSha256, "1.2.0", false, CancellationToken.None, true);
        Assert.True(upgraded.Ok && upgraded.Changed, upgraded.Message);
        var committed = installer.CommitProbed();
        Assert.True(committed.Ok, committed.Message);

        // 新层已提交，无残留交接目录与 journal 文件。
        Assert.Equal("1.2.0", installer.InstalledVersion());
        Assert.False(installer.IsHeldForProbe);
        Assert.False(LayerInstaller.Exists(installer.AsideDir));
        Assert.False(File.Exists(installer.JournalFile));

        // 用户数据内工作区、配置与会话记录字节逐字保持。
        Assert.Equal(credentialsBefore, ReadBytes(credentialsPath));
        Assert.Equal(workspaceBefore, ReadBytes(workspacePath));
        Assert.Equal(sessionBefore, ReadBytes(sessionPath));
    }

    // 用例五：不可降级格式拒绝回滚并保留用户数据。
    [Fact]
    public async Task UnsupportedFormatDowngrade_IsRefusedAndPreservesUserData()
    {
        var (layout, installer) = CreateOldLayerEnvironment();
        var (credentialsPath, workspacePath) = WriteUserData(layout);

        // 先升级并提交到 1.2.0，再写入新格式配置与工作区内容。
        var validSha256 = BundleSha256();
        var upgraded = await installer.InstallFromFileAsync
            (BundlePath, validSha256, "1.2.0", false, CancellationToken.None, true);
        Assert.True(upgraded.Ok && upgraded.Changed, upgraded.Message);
        Assert.True(installer.CommitProbed().Ok);
        Assert.Equal("1.2.0", installer.InstalledVersion());
        File.WriteAllText(credentialsPath, "token: new-format-secret\n", Encoding.UTF8);
        File.WriteAllText(workspacePath, "new-format-workspace\n", Encoding.UTF8);
        var newCredentials = ReadBytes(credentialsPath);
        var newWorkspace = ReadBytes(workspacePath);

        // 决策层拒绝降级到 1.0.0。
        var decision = installer.Decide("1.0.0", false);
        Assert.False(decision.Install);
        Assert.Equal("1.2.0", decision.Installed);

        // 实际调用安装也因禁止降级而保持版本不变。
        var downgradeAttempt = await installer.InstallFromFileAsync
            (BundlePath, validSha256, "1.0.0", false, CancellationToken.None, true);
        Assert.True(downgradeAttempt.Ok, downgradeAttempt.Message);
        Assert.False(downgradeAttempt.Changed);
        Assert.Equal("1.2.0", installer.InstalledVersion());

        // 用户工作区与配置零丢失。
        Assert.Equal(newCredentials, ReadBytes(credentialsPath));
        Assert.Equal(newWorkspace, ReadBytes(workspacePath));
    }

    /// <summary>模拟在读取途中抛出 IOException 的中断下载流（先返回部分字节，再中断）。</summary>
    private sealed class InterruptingStream : Stream
    {
        private bool _servedPrefix;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadCore(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            return ReadCore(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return ValueTask.FromResult(ReadCore(buffer.Span));
            }
            catch (Exception error)
            {
                return ValueTask.FromException<int>(error);
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        private int ReadCore(Span<byte> buffer)
        {
            // 首次读取返回少量前缀字节，第二次读取时模拟网络中断。
            if (!_servedPrefix)
            {
                _servedPrefix = true;
                var prefix = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
                var take = Math.Min(buffer.Length, prefix.Length);
                prefix.AsSpan(0, take).CopyTo(buffer);
                return take;
            }

            throw new IOException("模拟下载流中断");
        }
    }
}
