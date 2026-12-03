#region

using DshMobile.Application.Runtime;
using DshMobile.Application.Shadow;
using DshMobile.Application.Updates;
using DshMobile.Runtime;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Journal;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using System.Net;
using System.Security.Cryptography;
using System.Text;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>
///     ADR-0049 决策 5：<see cref="UpdateCoordinator.InstallAppAsync" /> 的完整 App 自更新编排——权限前置门禁、
///     验签下载、阶段记录（DOWNLOADING → VERIFIED → INSTALLING → HANDED_OFF）、安装器稳定错误码、互斥，以及
///     <see cref="UpdateCheckOptions.AppVersionCode" /> 与 DI 可选安装器解析。
/// </summary>
public sealed class AppUpdateCoordinatorTests : IDisposable
{
    private const string TargetVersion = "0.1.1";
    private const int TargetVersionCode = 10190;

    private readonly byte[] _apk = Encoding.UTF8.GetBytes("dshmobile-fake-apk-payload");
    private readonly List<string> _calls = [];
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-appupd-").FullName;
    private readonly FakeDshHost _host;
    private readonly InMemoryRuntimeJournal _journal = new();
    private readonly Ed25519PrivateKeyParameters _key;
    private readonly ListLog _log = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));

    public AppUpdateCoordinatorTests()
    {
        var generator = new Ed25519KeyPairGenerator();
        generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        _key = (Ed25519PrivateKeyParameters)generator.GenerateKeyPair().Private;
        _host = new FakeDshHost(_calls);
    }

    private RuntimeLayout Layout => new(Path.Combine(_dir, "files"), null, Path.Combine(_dir, "nolib"));

    private ReleaseTrust Trust => new([_key.GeneratePublicKey().GetEncoded()]);

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    private RuntimeCoordinator Runtime()
    {
        return new RuntimeCoordinator
            (
             Layout, new RuntimeStateMachine(_journal, RuntimeCoordinator.Implementation), new Foreground(), _log,
             _log, new RuntimeOptions { HostPathExists = LayerExtractor.AndroidLikeHost },
             hostFactory: (_, _, _) => _host
            );
    }

    private static byte[] AppManifest(string channel, int versionCode, string sha256, long size)
    {
        return Encoding.UTF8.GetBytes
            (
             $$"""
               {"schema":1,"channel":"{{channel}}","generatedAt":"2026-11-16T00:00:00Z","expiresAt":"2026-12-16T00:00:00Z","artifacts":[
                 {"kind":"app","version":"{{TargetVersion}}","abi":"universal","archive":"dshmobile-app-universal-{{TargetVersion}}.apk",
                  "url":"https://github.com/maiji1990/dsh_mobile/releases/download/app-{{TargetVersion}}/dshmobile-app-universal-{{TargetVersion}}.apk",
                  "sha256":"{{sha256}}","size":{{size}},"versionCode":{{versionCode}}}]}
               """
            );
    }

    private byte[] Signed(byte[] manifest)
    {
        var message = Encoding.ASCII.GetBytes(ReleaseManifestVerifier.Domain).Concat(manifest).ToArray();
        var signer = new Ed25519Signer();
        signer.Init(true, _key);
        signer.BlockUpdate(message, 0, message.Length);
        var publicKey = _key.GeneratePublicKey().GetEncoded();
        var envelope =
            $$"""{"schema":1,"signatures":[{"alg":"ed25519","keyId":"{{ReleaseTrust.KeyId(publicKey)}}","sig":"{{Convert.ToBase64String(signer.GenerateSignature())}}"}]}""";
        return Encoding.UTF8.GetBytes(envelope);
    }

    private async Task<ReleaseDiscoveryResult> Discovery(long? installedAppVersionCode = null)
    {
        var manifest = AppManifest
            (
             ReleaseChannels.Preview, TargetVersionCode, Convert.ToHexStringLower(SHA256.HashData(_apk)), _apk.Length
            );
        var result = await ReleaseDiscovery.CheckAsync
                         (
                          new Source(new ReleaseFiles(manifest, Signed(manifest))), Trust, ReleaseChannels.Preview,
                          InstalledVersionsReader.Read(Layout, "0.1.0", installedAppVersionCode), "arm64", null, _time,
                          CancellationToken.None
                         );
        Assert.True(result.Ok, $"{result.Code} {result.Message}");
        return result;
    }

    private (UpdateCoordinator U, Server S, HttpClient H, ArtifactDownloader D) Updates
        (RuntimeCoordinator runtime, IAppPackageInstaller? installer = null, byte[]? servedBody = null,
            Action? beforeRespond = null)
    {
        var server = new Server(servedBody ?? _apk, beforeRespond);
        var http = new HttpClient(server);
        var downloader = new ArtifactDownloader(http, new ArtifactStore(Layout), _ => long.MaxValue);
        return (new UpdateCoordinator(runtime, downloader, new UpdateStateStore(Layout), _time, installer), server, http,
                downloader);
    }

    // ------------------------------------------------------------------ success path

    [Fact]
    public async Task InstallAppAsync_Success_DownloadsVerifiesInstallsAndHandsOff()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller();
        var (u, _, http, d) = Updates(runtime, installer);
        using (http)
        using (d)
        using (u)
        {
            var observed = new List<(string Progress, string? State)>();
            var result = await u.InstallAppAsync
                             (
                              await Discovery(10100), ReleaseChannels.Preview,
                              new SyncProgress(p => observed.Add((p.Phase, u.LastState?.Phase))),
                              CancellationToken.None
                             );

            Assert.True(result.Ok, $"{result.Code} {result.Message}");
            Assert.Equal((UpdatePhases.HandedOff, TargetVersion), (result.Phase, result.InstalledVersion));
            Assert.Equal
                (
                 [
                     UpdatePhases.Downloading, UpdatePhases.Verified, UpdatePhases.Installing,
                     UpdatePhases.HandedOff
                 ], observed.Select(o => o.Progress).Distinct()
                );
            // 每个进度回调之前，持久化状态已经写入同一阶段。
            Assert.All(observed, o => Assert.Equal(o.Progress, o.State));
            Assert.Equal(UpdatePhases.HandedOff, u.LastState!.Phase);
            Assert.Null(u.LastState.Code);

            Assert.Equal(1, installer.Installs);
            Assert.Equal(TargetVersionCode, installer.LastArtifact!.VersionCode);
            Assert.NotNull(installer.LastPath);
            Assert.True(File.Exists(installer.LastPath));
            Assert.EndsWith(".apk", installer.LastPath!, StringComparison.Ordinal);
            Assert.False(installer.LastToken.CanBeCanceled); // 移交阶段不可取消
        }
    }

    // ------------------------------------------------------------------ preconditions

    [Fact]
    public async Task InstallAppAsync_WithoutInstaller_ReturnsAppInstallerUnavailable_WithoutDownloading()
    {
        using var runtime = Runtime();
        var (u, server, http, d) = Updates(runtime);
        using (http)
        using (d)
        using (u)
        {
            var result = await u.InstallAppAsync
                             (await Discovery(10100), ReleaseChannels.Preview, null, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Equal(UpdateTransactionCodes.AppInstallerUnavailable, result.Code);
            Assert.Equal(0, server.Requests);
            Assert.Null(u.LastState);
        }
    }

    [Fact]
    public async Task InstallAppAsync_WithoutPermission_ReturnsPermissionRequired_AndNeverDownloads()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller { Permission = false };
        var (u, server, http, d) = Updates(runtime, installer);
        using (http)
        using (d)
        using (u)
        {
            var phases = new List<string>();
            var result = await u.InstallAppAsync
                             (
                              await Discovery(10100), ReleaseChannels.Preview,
                              new SyncProgress(p => phases.Add(p.Phase)), CancellationToken.None
                             );
            Assert.False(result.Ok);
            Assert.Equal(UpdateTransactionCodes.AppInstallPermissionRequired, result.Code);
            Assert.Equal(UpdatePhases.Failed, result.Phase);
            Assert.Equal(0, server.Requests); // 不浪费流量
            Assert.Equal(0, installer.Installs);
            Assert.Equal([UpdatePhases.Failed], phases);
            Assert.Equal
                ((UpdatePhases.Failed, UpdateTransactionCodes.AppInstallPermissionRequired),
                 (u.LastState!.Phase, u.LastState.Code));
        }
    }

    [Fact]
    public async Task InstallAppAsync_WithoutAppUpdate_ReturnsNothingToInstall()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller();
        var (u, server, http, d) = Updates(runtime, installer);
        using (http)
        using (d)
        using (u)
        {
            // 已安装 versionCode 等于清单：目录判定为不可升级。
            var result = await u.InstallAppAsync
                             (await Discovery(TargetVersionCode), ReleaseChannels.Preview, null, CancellationToken.None);
            Assert.Equal(UpdateTransactionCodes.NothingToInstall, result.Code);
            Assert.Equal(0, server.Requests);
        }
    }

    // ------------------------------------------------------------------ download failures

    [Fact]
    public async Task InstallAppAsync_DownloadHashMismatch_ReturnsDownloaderCode_AndNeverInstalls()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller();
        var tampered = _apk.Select(b => (byte)(b ^ 1)).ToArray();
        var (u, _, http, d) = Updates(runtime, installer, tampered);
        using (http)
        using (d)
        using (u)
        {
            var result = await u.InstallAppAsync
                             (await Discovery(10100), ReleaseChannels.Preview, null, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Equal(DownloadErrorCodes.Sha256Mismatch, result.Code);
            Assert.Equal(UpdatePhases.Failed, result.Phase);
            Assert.Equal(0, installer.Installs);
            Assert.Equal
                ((UpdatePhases.Failed, DownloadErrorCodes.Sha256Mismatch), (u.LastState!.Phase, u.LastState.Code));
        }
    }

    [Fact]
    public async Task InstallAppAsync_CancelledDownload_ReturnsDownloadCancelled_AndNeverInstalls()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller();
        using var cancellation = new CancellationTokenSource();
        var (u, _, http, d) = Updates(runtime, installer, beforeRespond: cancellation.Cancel);
        using (http)
        using (d)
        using (u)
        {
            var result = await u.InstallAppAsync
                             (await Discovery(10100), ReleaseChannels.Preview, null, cancellation.Token);
            Assert.False(result.Ok);
            Assert.Equal(DownloadErrorCodes.Cancelled, result.Code);
            Assert.Equal(UpdatePhases.Failed, result.Phase);
            Assert.Equal(0, installer.Installs);
            Assert.Equal
                ((UpdatePhases.Failed, DownloadErrorCodes.Cancelled), (u.LastState!.Phase, u.LastState.Code));
        }
    }

    // ------------------------------------------------------------------ installer failures

    [Theory]
    [InlineData(UpdateTransactionCodes.AppSignatureMismatch)]
    [InlineData(UpdateTransactionCodes.AppVersionDowngrade)]
    [InlineData(UpdateTransactionCodes.AppInstallCancelled)]
    [InlineData(UpdateTransactionCodes.AppPackageMismatch)]
    [InlineData(UpdateTransactionCodes.AppApkInvalid)]
    [InlineData(UpdateTransactionCodes.AppInstallFailed)]
    public async Task InstallAppAsync_InstallerFailure_IsReturnedVerbatim_AndRecordedAsFailed(string installerCode)
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller
        {
            Result = new AppInstallResult(false, installerCode, "installer refused")
        };
        var (u, _, http, d) = Updates(runtime, installer);
        using (http)
        using (d)
        using (u)
        {
            var result = await u.InstallAppAsync
                             (await Discovery(10100), ReleaseChannels.Preview, null, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Equal(installerCode, result.Code);
            Assert.Equal("installer refused", result.Message);
            Assert.Equal(UpdatePhases.Failed, result.Phase);
            Assert.Null(result.InstalledVersion);
            Assert.Equal(1, installer.Installs);
            Assert.Equal((UpdatePhases.Failed, installerCode), (u.LastState!.Phase, u.LastState.Code));
        }
    }

    // ------------------------------------------------------------------ mutual exclusion

    [Fact]
    public async Task InstallAppAsync_WhileAnotherUpdateRuns_ReturnsBusy()
    {
        using var runtime = Runtime();
        var installer = new FakeAppInstaller
        {
            Entered = new TaskCompletionSource(), Gate = new TaskCompletionSource()
        };
        var (u, _, http, d) = Updates(runtime, installer);
        using (http)
        using (d)
        using (u)
        {
            var check = await Discovery(10100);
            var first = u.InstallAppAsync(check, ReleaseChannels.Preview, null, CancellationToken.None);
            await installer.Entered!.Task; // 已进入 INSTALLING，互斥锁仍被持有

            var second = await u.InstallAppAsync(check, ReleaseChannels.Preview, null, CancellationToken.None);
            Assert.False(second.Ok);
            Assert.Equal(UpdateTransactionCodes.Busy, second.Code);

            installer.Gate!.SetResult();
            var firstResult = await first;
            Assert.True(firstResult.Ok, $"{firstResult.Code} {firstResult.Message}");
            Assert.Equal(UpdatePhases.HandedOff, firstResult.Phase);
        }
    }

    // ------------------------------------------------------------------ options + DI compatibility

    [Fact]
    public async Task UpdateCheckOptions_AppVersionCode_IsForwardedToTheCatalog()
    {
        var manifest = AppManifest
            (
             ReleaseChannels.Stable, TargetVersionCode, Convert.ToHexStringLower(SHA256.HashData(_apk)), _apk.Length
            );
        var source = new FakeSource(() => new ReleaseFiles(manifest, Signed(manifest)));

        using (var outdated = new UpdateChecker
                   (
                    Layout, Trust, _ => source, new UpdateCheckOptions("0.1.0", "arm64", 10000), _time
                   ))
        {
            var result = await outdated.CheckAsync(ReleaseChannels.Stable, CancellationToken.None);
            Assert.True(result.Ok, $"{result.Code} {result.Message}");
            Assert.Equal(TargetVersion, result.Choices.Single(c => c.Kind == ReleaseKinds.App).Update?.Version);
        }

        // 同一清单 + 已装 versionCode 等于目标：必须被 versionCode 防降级拦截。
        using (var current = new UpdateChecker
                   (
                    Layout, Trust, _ => source, new UpdateCheckOptions("0.1.0", "arm64", TargetVersionCode), _time
                   ))
        {
            var result = await current.CheckAsync(ReleaseChannels.Stable, CancellationToken.None);
            Assert.True(result.Ok, $"{result.Code} {result.Message}");
            var app = result.Choices.Single(c => c.Kind == ReleaseKinds.App);
            Assert.Null(app.Update);
            Assert.Equal
                ($"versionCode {TargetVersionCode} is not newer than installed {TargetVersionCode}",
                 Assert.Single(app.Offers).BlockedBy);
        }
    }

    [Fact]
    public async Task AddDshMobileUpdateInstall_WithoutRegisteredInstaller_ResolvesAndReportsUnavailable()
    {
        // 不引入 DI 容器实现包：直接调用 AddDshMobileUpdateInstall 注册的工厂，验证可选 IAppPackageInstaller 缺失时
        // 解析结果仍为非空且如实返回 APP_INSTALLER_UNAVAILABLE。
        using var runtime = Runtime();
        using var http = new HttpClient(new Server(_apk));
        using var downloader = new ArtifactDownloader(http, new ArtifactStore(Layout), _ => long.MaxValue);
        var services = new ServiceCollection();
        services.AddDshMobileUpdateInstall(new HttpClient(new Server(_apk)));
        var factory = services.Single(d => d.ServiceType == typeof(UpdateCoordinator)).ImplementationFactory;
        Assert.NotNull(factory);

        var provider = new FakeServiceProvider
            (new Dictionary<Type, object>
             {
                 [typeof(RuntimeCoordinator)] = runtime,
                 [typeof(ArtifactDownloader)] = downloader,
                 [typeof(RuntimeLayout)] = Layout,
                 [typeof(TimeProvider)] = _time
             });
        using var coordinator = Assert.IsType<UpdateCoordinator>(factory(provider));
        var result = await coordinator.InstallAppAsync
                         (await Discovery(10100), ReleaseChannels.Preview, null, CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal(UpdateTransactionCodes.AppInstallerUnavailable, result.Code);
    }

    // ------------------------------------------------------------------ fakes

    private sealed class FakeAppInstaller : IAppPackageInstaller
    {
        public bool Permission { get; set; } = true;

        public AppInstallResult Result { get; set; } =
            new(true, RuntimeErrorCodes.Ok, "system installer opened");

        public int Installs { get; private set; }

        public string? LastPath { get; private set; }

        public ReleaseArtifact? LastArtifact { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public TaskCompletionSource? Entered { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public bool CanRequestPackageInstalls()
        {
            return Permission;
        }

        public async Task<AppInstallResult> InstallApkAsync
            (string apkPath, ReleaseArtifact artifact, CancellationToken ct)
        {
            Installs++;
            LastPath = apkPath;
            LastArtifact = artifact;
            LastToken = ct;
            Entered?.TrySetResult();
            if (Gate is not null) await Gate.Task;
            return Result;
        }
    }

    private sealed class Foreground : IForegroundServiceController
    {
        public void Acquire()
        {
        }

        public void Release()
        {
        }
    }

    private sealed class ListLog : IDiagnosticsLog, IShadowReportSink
    {
        public void Note(string line)
        {
        }

        public void Report(ShadowReport report)
        {
        }
    }

    /// <summary>最小服务提供器：只用于调用组合根注册的工厂，未登记的类型（如 IAppPackageInstaller）返回 null。</summary>
    private sealed class FakeServiceProvider(IReadOnlyDictionary<Type, object> services) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            return services.TryGetValue(serviceType, out var service) ? service : null;
        }
    }

    private sealed class Server(byte[] body, Action? beforeRespond = null) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            beforeRespond?.Invoke();
            return Task.FromResult
                (
                 new HttpResponseMessage(HttpStatusCode.OK)
                     { Content = new ByteArrayContent(body), RequestMessage = request }
                );
        }
    }

    private sealed class Source(ReleaseFiles files) : IReleaseSource
    {
        public Task<ReleaseFiles> FetchAsync(CancellationToken ct)
        {
            return Task.FromResult(files);
        }
    }

    private sealed class FakeSource(Func<ReleaseFiles> files) : IReleaseSource
    {
        public Task<ReleaseFiles> FetchAsync(CancellationToken ct)
        {
            return Task.FromResult(files());
        }
    }

    private sealed class SyncProgress(Action<UpdateProgress> on) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value)
        {
            on(value);
        }
    }
}
