<#
.SYNOPSIS
Packages a published chi as a release archive: artifacts/release/chi-<rid>.zip on Windows, or
artifacts/release/chi-<rid>.tar.gz elsewhere.

.DESCRIPTION
Run scripts/build.ps1 -Configuration Release -RuntimeIdentifier <rid> -Publish first. The archive
holds what goes in <prefix>/bin: chi, its runtime library, and the LLVM it generates code with
(from the libLLVM package, published with chi). On Windows it also holds clang, lld-link and
llvm-ar from LLVM 20, found beside CHIMERA_CLANG or in .tools, so linking needs nothing else but
Visual Studio's C++ libraries. On Linux and macOS, the system's clang links. The archive's names
carry no version, so a release's assets can be linked as releases/latest/download/<name>.

Every archive also holds the target kits in artifacts/targets (or build/targets), in
<prefix>/bin/targets, so chi build --target can link for those targets from any machine. Each kit
is built on its own operating system with scripts/build-target-kit.ps1 or .sh.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string] $RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$publishPath = Join-Path $repoPath "artifacts/publish/$RuntimeIdentifier"
$releasePath = Join-Path $repoPath 'artifacts/release'
$windows = $RuntimeIdentifier.StartsWith('win-')
$exe = if ($windows) { '.exe' } else { '' }
if (!(Test-Path -LiteralPath (Join-Path $publishPath "chi$exe"))) {
    throw "$publishPath has no chi$exe; run scripts/build.ps1 -Configuration Release -RuntimeIdentifier $RuntimeIdentifier -Publish first"
}

$stagePath = Join-Path $releasePath "stage-$RuntimeIdentifier"
if (Test-Path -LiteralPath $stagePath) { Remove-Item -LiteralPath $stagePath -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stagePath | Out-Null
Copy-Item -Path (Join-Path $publishPath '*') -Destination $stagePath -Recurse

# The LLVM license covers the libLLVM published with chi, and on Windows clang and lld too.
$packages = (& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
$license = Get-ChildItem -Path (Join-Path $packages.Trim() 'libllvm') -Filter 'LICENSE.TXT' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$license) { throw "LLVM's LICENSE.TXT wasn't found in the libLLVM package under $packages; run dotnet restore" }
Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $stagePath 'LLVM-LICENSE.txt')

if ($windows) {
    $architecture = $RuntimeIdentifier.Split('-')[1]
    $candidates = @()
    if ($env:CHIMERA_CLANG) { $candidates += Split-Path -Parent $env:CHIMERA_CLANG }
    $candidates += Join-Path $repoPath ".tools/llvm-20.1.8-$architecture/bin"
    $llvmBin = $candidates | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'lld-link.exe') } | Select-Object -First 1
    if (!$llvmBin) { throw "LLVM 20's clang, lld-link and llvm-ar weren't found; run scripts/setup-llvm-windows.ps1 -Architecture $architecture" }
    $version = & (Join-Path $llvmBin 'clang.exe') --version
    if (($version -join "`n") -notmatch 'clang version 20\.') { throw "$llvmBin has $($version[0]), not LLVM 20" }
    foreach ($tool in 'clang.exe', 'lld-link.exe', 'llvm-ar.exe') {
        Copy-Item -LiteralPath (Join-Path $llvmBin $tool) -Destination $stagePath
    }
}

# Target kits, for chi build --target.
$kitsPath = @((Join-Path $repoPath 'artifacts/targets'), (Join-Path $repoPath 'build/targets')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if ($kitsPath) {
    foreach ($kit in Get-ChildItem -LiteralPath $kitsPath -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'kit.txt') }) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stagePath 'targets') | Out-Null
        Copy-Item -LiteralPath $kit.FullName -Destination (Join-Path $stagePath "targets/$($kit.Name)") -Recurse
        Write-Host "Added the $($kit.Name) kit"
    }
}

$archiveName = if ($windows) { "chi-$RuntimeIdentifier.zip" } else { "chi-$RuntimeIdentifier.tar.gz" }
$archivePath = Join-Path $releasePath $archiveName
if (Test-Path -LiteralPath $archivePath) { Remove-Item -LiteralPath $archivePath }
if ($windows) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stagePath, $archivePath, [IO.Compression.CompressionLevel]::Optimal, $false)
} else {
    # Tar keeps the executable permission of chi.
    & tar -czf $archivePath -C $stagePath .
    if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
}
Remove-Item -LiteralPath $stagePath -Recurse -Force
$hash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = [math]::Round((Get-Item -LiteralPath $archivePath).Length / 1MB, 1)
Write-Host "Packaged $archivePath ($size MB, sha256 $hash)"
