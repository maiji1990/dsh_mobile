<#
.SYNOPSIS
    发布前净构建并执行 APK 产物零业务 WebView 门禁检查（PR-09 / F27 防护）。
.DESCRIPTION
    清理 src/DshMobile.Android 的 obj/<Configuration> 与 bin/<Configuration>，消除增量构建在
    classes*.dex 中残留已删除 Java 调用包装类型（F27）的风险；随后构建 APK 并通过
    NoBusinessWebViewGateTests（DSHM_VERIFY_APK_PATH）校验最终签名 APK 产物。

    默认行为与旧版完全一致。发布构建可额外传 -DisplayVersion / -VersionBuild，
    并用 -RequireReleaseSigning 启用正式签名门禁（ADR-0023、ADR-0049）；密码不会写入日志。
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",

    [switch]$NoRestore,

    [switch]$NoBuildTests,

    [switch]$VerifyOnly,

    [string]$ApkPath = "",

    # 发布版本覆盖（对应 -p:ApplicationDisplayVersion / -p:DshVersionBuild）。
    [string]$DisplayVersion = "",

    [string]$VersionBuild = "",

    # 正式签名门禁：缺任一签名输入时由 ReleaseSigning.props 报错，绝不回退调试签名。
    [switch]$RequireReleaseSigning,

    [string]$SigningKeyStore = "",

    [string]$SigningKeyAlias = "",

    [string]$SigningStorePass = "",

    [string]$SigningKeyPass = "",

    # 可选：把最终签名 APK 复制到指定路径（例如 CI 的上传文件名）。
    [string]$OutputApkPath = ""
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$androidProject = Join-Path $repoRoot "src\DshMobile.Android"
$agentTestsProject = Join-Path $repoRoot "tests\DshMobile.Agent.Tests"

# 构建日志只显示参数名，绝不输出密码值。
function Get-LogSafeBuildArguments {
    param([string[]]$Arguments)

    $safeArguments = foreach ($argumentText in $Arguments) {
        if ($argumentText -match '^-p:(AndroidSigningStorePass|AndroidSigningKeyPass)=') {
            $propertyName = ($argumentText -split '=', 2)[0]
            "$propertyName=***"
        }
        else {
            $argumentText
        }
    }
    return @($safeArguments)
}

if (-not $VerifyOnly) {
    foreach ($sub in @("obj", "bin")) {
        $targetDir = Join-Path $androidProject (Join-Path $sub $Configuration)
        if (Test-Path -LiteralPath $targetDir) {
            Write-Host "[clean] Removing $targetDir"
            Remove-Item -LiteralPath $targetDir -Recurse -Force
        }
    }

    $buildArgs = @("build", $androidProject, "-c", $Configuration)
    if ($NoRestore) {
        $buildArgs += "--no-restore"
    }

    if (-not [string]::IsNullOrWhiteSpace($DisplayVersion)) {
        $buildArgs += "-p:ApplicationDisplayVersion=$DisplayVersion"
    }
    if (-not [string]::IsNullOrWhiteSpace($VersionBuild)) {
        $buildArgs += "-p:DshVersionBuild=$VersionBuild"
    }

    # 密码优先使用显式参数；未提供时回退到环境变量，且只在传参时使用，不落日志。
    $effectiveStorePass = $SigningStorePass
    if ([string]::IsNullOrEmpty($effectiveStorePass)) {
        $effectiveStorePass = $env:DSHM_APK_STORE_PASS
    }
    $effectiveKeyPass = $SigningKeyPass
    if ([string]::IsNullOrEmpty($effectiveKeyPass)) {
        $effectiveKeyPass = $env:DSHM_APK_KEY_PASS
    }

    if ($RequireReleaseSigning) {
        $buildArgs += "-p:DshRequireReleaseSigning=true"
        if (-not [string]::IsNullOrWhiteSpace($SigningKeyStore)) {
            $buildArgs += "-p:AndroidSigningKeyStore=$SigningKeyStore"
        }
        if (-not [string]::IsNullOrWhiteSpace($SigningKeyAlias)) {
            $buildArgs += "-p:AndroidSigningKeyAlias=$SigningKeyAlias"
        }
        if (-not [string]::IsNullOrEmpty($effectiveStorePass)) {
            $buildArgs += "-p:AndroidSigningStorePass=$effectiveStorePass"
        }
        if (-not [string]::IsNullOrEmpty($effectiveKeyPass)) {
            $buildArgs += "-p:AndroidSigningKeyPass=$effectiveKeyPass"
        }
    }

    $logSafeBuildArgs = Get-LogSafeBuildArguments -Arguments $buildArgs
    Write-Host "[build] dotnet $($logSafeBuildArgs -join ' ')"
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }
}

if ([string]::IsNullOrWhiteSpace($ApkPath)) {
    $apkOutputDir = Join-Path $androidProject "bin\$Configuration\net11.0-android"
    if (-not (Test-Path -LiteralPath $apkOutputDir)) {
        throw "APK output directory not found: $apkOutputDir"
    }

    $signedApks = @(Get-ChildItem -LiteralPath $apkOutputDir -Filter "*-Signed.apk" -File)
    if ($signedApks.Count -eq 0) {
        throw "No *-Signed.apk found under $apkOutputDir"
    }
    if ($signedApks.Count -gt 1) {
        throw "Expected 1 *-Signed.apk under $apkOutputDir, found $($signedApks.Count): $($signedApks.FullName -join ', ')"
    }
    $ApkPath = $signedApks[0].FullName
}
else {
    $ApkPath = (Resolve-Path -LiteralPath $ApkPath).Path
}

$apkItem = Get-Item -LiteralPath $ApkPath
$apkSha256 = (Get-FileHash -LiteralPath $ApkPath -Algorithm SHA256).Hash
Write-Host "[apk]   $ApkPath ($($apkItem.Length) B, SHA-256: $apkSha256)"

$previousVerifyPath = $env:DSHM_VERIFY_APK_PATH
try {
    $env:DSHM_VERIFY_APK_PATH = $ApkPath
    $testArgs = @(
        "test", $agentTestsProject,
        "-c", $Configuration,
        "--filter", "FullyQualifiedName~NoBusinessWebViewGateTests"
    )
    if ($NoBuildTests) {
        $testArgs += @("--no-build", "--no-restore")
    }
    elseif ($NoRestore) {
        $testArgs += "--no-restore"
    }

    Write-Host "[gate]  dotnet $($testArgs -join ' ')"
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) {
        throw "NoBusinessWebViewGateTests APK verification failed with exit code $LASTEXITCODE"
    }
}
finally {
    if ($null -eq $previousVerifyPath) {
        Remove-Item Env:DSHM_VERIFY_APK_PATH -ErrorAction SilentlyContinue
    }
    else {
        $env:DSHM_VERIFY_APK_PATH = $previousVerifyPath
    }
}

# 门禁通过后再复制产物，避免把未通过校验的 APK 当作发布候选。
if (-not [string]::IsNullOrWhiteSpace($OutputApkPath)) {
    $resolvedOutputPath = [System.IO.Path]::GetFullPath($OutputApkPath)
    $resolvedSourcePath = [System.IO.Path]::GetFullPath($ApkPath)
    if ($resolvedOutputPath -ne $resolvedSourcePath) {
        $outputDirectory = Split-Path -Parent $resolvedOutputPath
        if (-not [string]::IsNullOrWhiteSpace($outputDirectory) -and -not (Test-Path -LiteralPath $outputDirectory)) {
            New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
        }
        Copy-Item -LiteralPath $ApkPath -Destination $resolvedOutputPath -Force
        Write-Host "[copy]  $resolvedOutputPath"
    }
    $ApkPath = $resolvedOutputPath
}

Write-Host "[ok]    Clean $Configuration APK verified (zero business WebView)."
