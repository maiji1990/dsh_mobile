#region

using DshMobile.Application.Network;
using DshMobile.Application.Runtime;
using DshMobile.Application.Shadow;
using DshMobile.Application.Updates;
using DshMobile.Runtime;
using DshMobile.Runtime.Journal;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Network;
using DshMobile.Runtime.Updates;
using Microsoft.Extensions.DependencyInjection;

#endregion

namespace DshMobile.Application;

public static class ServiceCollectionExtensions
{
    /// <summary>
    ///     Composition root for the C# layers (ADR-0007, ADR-0018). The platform supplies
    ///     <see cref="IForegroundServiceController" />, <see cref="IDiagnosticsLog" /> and, optionally, its APK assets
    ///     (<see cref="DshMobile.Runtime.Layers.IBundledAssets" />; without them the bundled DSH layer is refused).
    /// </summary>
    public static IServiceCollection AddDshMobileApplication
        (this IServiceCollection services, RuntimeLayout layout, RuntimeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(layout);
        services.AddSingleton(layout);
        services.AddSingleton(options ?? new RuntimeOptions());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IRuntimeJournal>(_ => new FileRuntimeJournal(layout.JournalFile));
        services.AddSingleton<IShadowReportSink>
            (_ => new FileShadowReportSink(Path.Combine(layout.HostStateDir, "shadow-reports.jsonl")));
        services.AddSingleton
            (sp => new RuntimeStateMachine
                 (
                  sp.GetRequiredService<IRuntimeJournal>(), RuntimeCoordinator.Implementation,
                  sp.GetRequiredService<TimeProvider>()
                 )
            );
        services.AddSingleton
            (sp => new RuntimeCoordinator
                 (
                  sp.GetRequiredService<RuntimeLayout>(),
                  sp.GetRequiredService<RuntimeStateMachine>(),
                  sp.GetRequiredService<IForegroundServiceController>(),
                  sp.GetRequiredService<IDiagnosticsLog>(),
                  sp.GetRequiredService<IShadowReportSink>(),
                  sp.GetRequiredService<RuntimeOptions>(),
                  sp.GetRequiredService<TimeProvider>(),
                  bundledAssets: sp.GetService<IBundledAssets>()
                 )
            );
        return services;
    }

    /// <summary>
    ///     Multi-source network layer (ADR-0040): config store, prober, selection and the settings coordinator. Call after
    ///     <see cref="AddDshMobileApplication" /> (it needs <see cref="RuntimeLayout" />, <see cref="TimeProvider" /> and the
    ///     log).
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="lanDenial">
    ///     Optional LAN gate (ADR-0032): hosts pass a delegate that returns <c>LAN_PERMISSION_DENIED</c> when the process may
    ///     not reach a private address, so probes report the cause instead of timing out.
    /// </param>
    public static IServiceCollection AddDshMobileNetwork
        (this IServiceCollection services, Func<Uri, string?>? lanDenial = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(sp => new SourceConfigStore(sp.GetRequiredService<RuntimeLayout>()));
        services.AddSingleton
            (sp => new SourceLatencyProber
                 (
                  proxyProvider: () => sp.GetRequiredService<SourceConfigStore>().Read().Config.Proxy,
                  time: sp.GetRequiredService<TimeProvider>(),
                  lanDenial: lanDenial
                 )
            );
        services.AddSingleton
            (sp => new SourceSelectionService
                 (
                  sp.GetRequiredService<SourceLatencyProber>(),
                  sp.GetRequiredService<SourceConfigStore>(),
                  sp.GetRequiredService<TimeProvider>(),
                  line => sp.GetRequiredService<IDiagnosticsLog>().Note(line)
                 )
            );
        services.AddSingleton
            (sp => new NetworkSettingsCoordinator
                 (
                  sp.GetRequiredService<SourceConfigStore>(),
                  sp.GetRequiredService<SourceSelectionService>(),
                  sp.GetRequiredService<RuntimeLayout>(),
                  sp.GetRequiredService<TimeProvider>(),
                  line => sp.GetRequiredService<IDiagnosticsLog>().Note(line)
                 )
            );
        services.AddSingleton<ISourceChainProvider>
            (sp =>
                 sp.GetRequiredService<SourceSelectionService>()
            );
        return services;
    }

    /// <summary>
    ///     Read-only release discovery (vNext PR-02, ADR-0022): <see cref="Updates.UpdateChecker" /> over the built-in trust
    ///     (<see cref="DshMobile.Runtime.Updates.ReleaseTrust.BuiltIn" />) and the fixed channel URLs of
    ///     <see cref="DshMobile.Runtime.Updates.ReleaseEndpoints" />, fetched anonymously with <paramref name="http" />.
    ///     Call after <see cref="AddDshMobileApplication" />.
    /// </summary>
    public static IServiceCollection AddDshMobileUpdateCheck
        (this IServiceCollection services, UpdateCheckOptions options, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        services.AddSingleton
            (sp => new UpdateChecker
                 (
                  sp.GetRequiredService<RuntimeLayout>(),
                  ReleaseTrust.BuiltIn,
                  // ADR-0044: the manifest travels the same multi-source chain as artifacts, so a network that blocks
                  // github.com can still verify updates through a configured prefix/mirror; signature trust is unchanged.
                  channel => new ChainReleaseSource
                      (
                       http,
                       ReleaseEndpoints.ManifestUrl(channel),
                       sp.GetService<ISourceChainProvider>()
                      ),
                  options,
                  sp.GetRequiredService<TimeProvider>()
                 )
            );
        return services;
    }

    /// <summary>
    ///     Online DSH layer update (vNext PR-05): <see cref="DshMobile.Runtime.Updates.ArtifactDownloader" /> into the private
    ///     update store and <see cref="Updates.UpdateCoordinator" />. <paramref name="downloadHttp" /> should have no overall
    ///     timeout (large files; every download is cancellable). Call after <see cref="AddDshMobileApplication" />.
    /// </summary>
    public static IServiceCollection AddDshMobileUpdateInstall
    (
        this IServiceCollection services,
        HttpClient downloadHttp,
        ISourceChainProvider? sources = null,
        Action<string, string>? markBad = null,
        Func<Uri, string?>? lanDenial = null
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(downloadHttp);
        services.AddSingleton
            (sp => new ArtifactDownloader
                 (
                  downloadHttp,
                  new ArtifactStore(sp.GetRequiredService<RuntimeLayout>()),
                  sources: sources ?? sp.GetService<ISourceChainProvider>(),
                  markBad: markBad ?? (sp.GetService<SourceSelectionService>() is { } selection
                                           ? selection.MarkBad
                                           : null),
                  lanDenial: lanDenial
                 )
            );
        services.AddSingleton
            (sp => new UpdateCoordinator
                 (
                  sp.GetRequiredService<RuntimeCoordinator>(),
                  sp.GetRequiredService<ArtifactDownloader>(),
                  new UpdateStateStore(sp.GetRequiredService<RuntimeLayout>()),
                  sp.GetRequiredService<TimeProvider>(),
                  // ADR-0049：Android 平台注册 IAppPackageInstaller；桌面单测/未接入平台时允许缺省。
                  sp.GetService<IAppPackageInstaller>()
                 )
            );
        return services;
    }
}
