# Build the isolated arm64 performance fixture. No device access.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $BaselineArm64)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../../../..')).Path
$old = (Resolve-Path -LiteralPath $BaselineArm64).Path
$lab = Join-Path $root ('artifacts/runtime/chroot-perf-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$app = Join-Path $lab 'app'
$abi = Join-Path $app 'arm64-v8a'
$android = Join-Path $root 'src/DshMobile.Android'
if (Test-Path -LiteralPath $lab) { throw 'Use a new directory.' }
if (!(Test-Path (Join-Path $root 'DshMobile.slnx'))) { throw 'Run from the evidence tree.' }
$hashes = @{
    'libproot' = 'a0e21b0481a557595f487f18e18f7d9aa3b70db3d1469d20bd035f85e5dbaa52'
    'libproot-loader' = '95a47c09e5401637ce034304362bd179682fba470a9dab78d8be0a56d1f0745c'
}
foreach ($name in $hashes.Keys) {
    if ((Get-FileHash -LiteralPath (Join-Path $old "$name.so")).Hash -ne $hashes[$name]) {
        throw "Expected the pinned 5.1.107.90 $name.so from the baseline build."
    }
}
Write-Host "Scratch directory: $lab"
[void][IO.Directory]::CreateDirectory($abi)
$paths = @('src/DshMobile.Runtime','src/DshMobile.Native','src/DshMobile.Core','src/DshMobile.Application','runtime-bundle/plugins')
$files = git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- $paths
if ($LASTEXITCODE -or !$files) { throw 'Cannot enumerate the build sources.' }
foreach ($f in $files) {
    $original = Join-Path $root $f
    if (![IO.File]::Exists($original)) { continue }
    $target = Join-Path $lab $f
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($original, $target)
}
$base = [IO.File]::ReadAllText((Join-Path $root 'Directory.Build.props')).Replace('$(MSBuildThisFileDirectory)</RepoRoot>', '$(MSBuildThisFileDirectory)..\..\..\</RepoRoot>')
[IO.File]::WriteAllText((Join-Path $lab 'Directory.Build.props'), $base)
$port = Join-Path $lab 'src/DshMobile.Runtime/RuntimeConstants.cs'
$src = [IO.File]::ReadAllText($port)
if (!$src.Contains('3080')) { throw 'Review the fixture port.' }
[IO.File]::WriteAllText($port, $src.Replace('3080', '13890'))
$builder = Join-Path $lab 'src/DshMobile.Runtime/Guest/ProotCommandBuilder.cs'
$src = [IO.File]::ReadAllText($builder)
foreach ($name in $hashes.Keys) {
    $original = 'Path.Combine(layout.NativeLibraryDir, "'+$name+'.so")'
    if (!$src.Contains($original)) { throw "Review the fixture loader path for $name." }
    $src = $src.Replace($original,'Path.Combine(layout.NativeLibraryDir, System.Environment.GetEnvironmentVariable("CHROOT_COMPARE") == "A" ? "'+$name+'90.so" : "'+$name+'.so")')
    Copy-Item -LiteralPath (Join-Path $old "$name.so") -Destination (Join-Path $abi ($name+'90.so'))
}
[IO.File]::WriteAllText($builder, $src)
foreach ($name in 'libproot','libproot-loader','libandroid-shmem','libtalloc') {
    Copy-Item -LiteralPath (Join-Path $root "artifacts/native/proot/arm64-v8a/$name.so") -Destination $abi
}
foreach ($name in 'libdshmobile_native','libdshmobile_chroot') {
    Copy-Item -LiteralPath (Join-Path $root "artifacts/native/dshmobile-native/arm64-v8a/$name.so") -Destination $abi
}
foreach ($name in 'Perf.csproj','AndroidManifest.xml','PerfActivity.cs') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$name.txt") -Destination (Join-Path $app $name)
}
[void][IO.Directory]::CreateDirectory((Join-Path $app 'Resources/xml'))
Copy-Item -LiteralPath (Join-Path $android 'Resources/xml/network_security_config.xml') -Destination (Join-Path $app 'Resources/xml')
[void][IO.Directory]::CreateDirectory((Join-Path $app 'Assets'))
foreach ($name in 'dshmobile','toolchain-cache') {
    Copy-Item -LiteralPath (Join-Path $android "Assets/$name") -Recurse -Destination (Join-Path $app 'Assets')
}
Get-ChildItem -File $abi | Get-FileHash | ForEach-Object { Write-Host "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))" }
dotnet build (Join-Path $app 'Perf.csproj') -c Debug --nologo -v:q
if ($LASTEXITCODE) { throw 'Build failed.' }
Get-ChildItem (Join-Path $app 'bin/Debug') -Recurse -Filter '*-Signed.apk' | Select-Object -ExpandProperty FullName
