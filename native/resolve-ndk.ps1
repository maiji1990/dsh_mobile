# An explicit ndk.dir is authoritative. CI images may set ANDROID_NDK_HOME to a
# different preinstalled revision even after sdkmanager installs the pinned one.
param([Parameter(Mandatory)][string]$Revision)
$ErrorActionPreference = 'Stop'

function Get-AndroidLocalProperty([string]$Key) {
    $file = Join-Path $PSScriptRoot 'local.properties'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return }
    foreach ($line in Get-Content -LiteralPath $file) {
        if ($line.StartsWith("$Key=", [StringComparison]::Ordinal)) {
            return $line.Substring($Key.Length + 1).Replace('\:', ':').Replace('\\', '\')
        }
    }
}

function Test-AndroidNdkRevision([string]$Directory) {
    if (-not $Directory) { return $false }
    $file = Join-Path $Directory 'source.properties'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
    $values = @(foreach ($line in Get-Content -LiteralPath $file) {
        if ($line -cmatch '^\s*Pkg\.Revision\s*=(.*)$') { $Matches[1].Trim() }
    })
    return $values.Count -eq 1 -and $values[0] -ceq $Revision
}

$ndk = Get-AndroidLocalProperty 'ndk.dir'
if (-not $ndk) {
    if (Test-AndroidNdkRevision $env:ANDROID_NDK_HOME) { return $env:ANDROID_NDK_HOME }
    $sdk = Get-AndroidLocalProperty 'sdk.dir'
    if (-not $sdk) { $sdk = $env:ANDROID_HOME }
    if ($sdk) { $ndk = Join-Path $sdk "ndk/$Revision" }
}
if (-not (Test-AndroidNdkRevision $ndk)) {
    throw "NDK $Revision not found or source.properties has a different Pkg.Revision (ndk.dir / ANDROID_NDK_HOME / sdk.dir / ANDROID_HOME)"
}
return $ndk
