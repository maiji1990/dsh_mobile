#region

using DshMobile.Agent.Domain;
using DshMobile.Application.Runtime;
using DshMobile.Runtime;
using DshMobile.Runtime.Plugins;

#endregion

namespace DshMobile.App.Bridge;

/// <summary>
///     应用组合根插件操作适配器（PR-07, N-07-01；ADR-0034 增强）：
///     将 <see cref="DshMobile.Agent" /> 的纯托管 <see cref="IPluginOperations" /> 契约桥接到
///     <see cref="RuntimeCoordinator" /> 的受控 PRoot/CLI 执行、本地包安全只读详情与宿主重启流程。
/// </summary>
internal sealed class RuntimePluginOperations
(
    RuntimeCoordinator runtime,
    Func<CancellationToken, Task<RuntimeStartResult>> restartHostAsync
) : IPluginOperations
{
    public bool IsFullWebUiCompatEnabled => runtime.IsFullWebUiActive;

    public IReadOnlySet<string> GetNativeTrimmedEntryIds()
    {
        return WebTrimPatchInventory.TrimmedEntryIds;
    }

    public async Task<Outcome<IReadOnlyList<PluginInstalledPackageView>>> ListInstalledPackagesAsync
        (CancellationToken ct = default)
    {
        var result = await runtime.ListProfilePluginsAsync(ct).ConfigureAwait(false);
        if (!result.Ok)
            return Outcome<IReadOnlyList<PluginInstalledPackageView>>.Fail
                (
                 MapCode(result.Code),
                 result.Diagnostic ?? result.Code
                );

        var mapped = result.Packages
                           .Select
                                (p => new PluginInstalledPackageView
                                     (
                                      p.Name,
                                      p.Version,
                                      p.HasCustomWebUi,
                                      p.IsProtected,
                                      p.HasBundleManifest,
                                      p.Description,
                                      p.Author,
                                      p.License,
                                      p.HomepageUrl,
                                      p.RepositoryUrl
                                     )
                                )
                           .ToArray();
        return Outcome<IReadOnlyList<PluginInstalledPackageView>>.Ok(mapped);
    }

    public async Task<Outcome<PluginLocalPackageDetailView>> ReadLocalPackageDetailAsync
    (
        string packageName,
        string language,
        CancellationToken ct = default
    )
    {
        var detail = await runtime.ReadLocalPluginDetailAsync(packageName, language, ct).ConfigureAwait(false);
        if (!detail.Ok)
            return Outcome<PluginLocalPackageDetailView>.Fail
                (
                 MapCode(detail.Code),
                 detail.Diagnostic ?? detail.Code
                );

        return Outcome<PluginLocalPackageDetailView>.Ok
            (
             new PluginLocalPackageDetailView
                 (
                  detail.PackageName,
                  detail.Version,
                  null,
                  detail.Description,
                  detail.Markdown,
                  detail.DocumentOrigin,
                  detail.DocumentRelativePath,
                  detail.Author,
                  detail.License,
                  detail.HomepageUrl,
                  detail.RepositoryUrl,
                  detail.HasBundleManifest,
                  detail.HasCustomWebUi
                 )
            );
    }

    public async Task<Outcome<string>> ReadLocalSduiManifestAsync(string packageName, CancellationToken ct = default)
    {
        var result = await runtime.ReadLocalPluginSduiManifestAsync(packageName, ct).ConfigureAwait(false);
        if (!result.Ok) return Outcome<string>.Fail(MapCode(result.Code), result.Diagnostic ?? result.Code);

        return result.JsonContent is { } jsonContent
                   ? Outcome<string>.Ok(jsonContent)
                   : Outcome<string>.Fail(DshFailureCode.ProtocolMismatch, "plugin_sdui.manifest_missing");
    }

    public async Task<Outcome<IReadOnlyList<PluginDtsSourceFile>>> ReadLocalDtsContractsAsync
    (
        string packageName,
        CancellationToken ct = default
    )
    {
        var result = await runtime.ReadLocalPluginDtsContractsAsync(packageName, ct).ConfigureAwait(false);
        if (!result.Ok)
            return Outcome<IReadOnlyList<PluginDtsSourceFile>>.Fail
                (
                 MapCode(result.Code),
                 result.Diagnostic ?? result.Code
                );

        return Outcome<IReadOnlyList<PluginDtsSourceFile>>.Ok
            (
             result.Files
                   .Select(file => new PluginDtsSourceFile(file.RelativePath, file.Content))
                   .ToArray()
            );
    }

    public async Task<Outcome<Unit>> InstallPackageAsync(string packageSpec, CancellationToken ct = default)
    {
        var result = await runtime.InstallProfilePluginAsync(packageSpec, ct).ConfigureAwait(false);
        return result.Ok
                   ? Outcome<Unit>.Ok(Unit.Value)
                   : Outcome<Unit>.Fail(MapCode(result.Code), result.Diagnostic ?? result.Code);
    }

    public async Task<Outcome<Unit>> UninstallPackageAsync(string packageName, CancellationToken ct = default)
    {
        var result = await runtime.UninstallProfilePluginAsync(packageName, ct).ConfigureAwait(false);
        return result.Ok
                   ? Outcome<Unit>.Ok(Unit.Value)
                   : Outcome<Unit>.Fail(MapCode(result.Code), result.Diagnostic ?? result.Code);
    }

    public async Task<Outcome<Unit>> SetPluginEnabledAsync
        (string entryId, string moduleName, bool enabled, CancellationToken ct = default)
    {
        var result = await runtime.SetProfilePluginEnabledAsync(entryId, moduleName, enabled, ct).ConfigureAwait(false);
        return result.Ok
                   ? Outcome<Unit>.Ok(Unit.Value)
                   : Outcome<Unit>.Fail(MapCode(result.Code), result.Diagnostic ?? result.Code);
    }

    public async Task<Outcome<Unit>> UpgradePackageAsync
        (string packageName, string targetVersion, CancellationToken ct = default)
    {
        var result = await runtime.UpgradeProfilePluginAsync(packageName, targetVersion, ct).ConfigureAwait(false);
        return result.Ok
                   ? Outcome<Unit>.Ok(Unit.Value)
                   : Outcome<Unit>.Fail(MapCode(result.Code), result.Diagnostic ?? result.Code);
    }

    public async Task<Outcome<Unit>> RestartDshHostAsync(CancellationToken ct = default)
    {
        var result = await restartHostAsync(ct).ConfigureAwait(false);
        return result.Ok
                   ? Outcome<Unit>.Ok(Unit.Value)
                   : Outcome<Unit>.Fail(MapCode(result.Code), result.Message ?? result.Code);
    }

    private static DshFailureCode MapCode(string code)
    {
        return code switch
               {
                   RuntimeErrorCodes.BadRequest                => DshFailureCode.InvalidState,
                   RuntimeErrorCodes.InvalidTransition         => DshFailureCode.SessionBusy,
                   RuntimeErrorCodes.NotInstalled              => DshFailureCode.Unavailable,
                   RuntimeErrorCodes.NotImplemented            => DshFailureCode.Unsupported,
                   GuestPluginService.PackageNotFoundCode      => DshFailureCode.Unavailable,
                   GuestPluginService.ShippedPackageCode       => DshFailureCode.InvalidState,
                   GuestPluginService.SduiManifestTooLargeCode => DshFailureCode.InvalidState,
                   GuestPluginService.DtsNotFoundCode          => DshFailureCode.Unavailable,
                   GuestPluginService.DtsTooLargeCode          => DshFailureCode.InvalidState,
                   _                                           => DshFailureCode.ProcessExited
               };
    }
}
