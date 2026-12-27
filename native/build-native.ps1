#!/usr/bin/env pwsh
# Builds this repo's native layer with the pinned NDK (no Gradle, no DSHBox since PR-10 / ADR-0018):
#   artifacts/native/dshmobile-native/<abi>/libdshmobile_native.so   (ADR-0007, own C source, 16 KB aligned)
#   artifacts/native/proot/<abi>/*.so + SHA256SUMS                   (ADR-0014, pinned upstream PRoot sources)
# native/resolve-ndk.ps1 checks source.properties before either component builds. Extra arguments go to
# native/proot/build.ps1 (-SourceCache, -Offline).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
& (Join-Path $here 'dshmobile-native/build.ps1')
& (Join-Path $here 'proot/build.ps1') @args
