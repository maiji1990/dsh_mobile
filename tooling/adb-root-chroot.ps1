# Run only from a trusted checkout. Does not enable adb root or install an APK.
[CmdletBinding()]
param(
    [ValidateRange(1, 1800)][int]$Seconds = 120,
    [ValidateRange(0, 9999)][int]$AndroidUser = 0,
    [ValidatePattern('^io\.github\.maiji1990\.dshmobile(?:\.[a-zA-Z0-9_]+)*$')]
    [string]$Package = 'io.github.maiji1990.dshmobile',
    [string]$Serial,
    [string]$Apk
)
$ErrorActionPreference = 'Stop'
$device = @()
if ($Serial) { $device = @('-s', $Serial) }
$uidText = adb @device shell id -u
if ($LASTEXITCODE -ne 0 -or "$uidText".Trim() -ne '0') {
    throw 'This device must already have an authorized root adb shell.'
}
$abiText = adb @device shell getprop ro.product.cpu.abi
$abi = "$abiText".Trim()
if ($LASTEXITCODE -ne 0 -or $abi -notin 'arm64-v8a', 'x86_64') { throw 'Unsupported device ABI.' }
$name = 'libdshmobile_chroot.so'
if ($Apk) {
    # Never take the reference digest from the connected phone.
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Apk).Path)
    try {
        $entry = $zip.GetEntry("lib/$abi/$name")
        if (!$entry) { throw "No $name for $abi in this APK." }
        $stream = $entry.Open()
        try { $digest = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash }
        finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
} else {
    $binary = Join-Path $PSScriptRoot "../artifacts/native/dshmobile-native/$abi/$name"
    if (!(Test-Path -LiteralPath $binary -PathType Leaf)) {
        throw 'Supply -Apk <trusted APK> or build the native launcher first.'
    }
    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $binary).Hash
}

$scriptText = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'adb-root-chroot.sh')).Replace([string][char]13, '')
$scriptText | adb @device shell -T /system/bin/sh -s -- $Package $Seconds $AndroidUser $digest.ToLowerInvariant()
if ($LASTEXITCODE -ne 0) { throw 'Pairing failed or was interrupted.' }
