<#
.SYNOPSIS
Fetches the released chi that builds the compiler in this repository, and returns its path.

.DESCRIPTION
The compiler is written in Chimera, so it takes a chi to build it: this release, whose package is
downloaded from GitHub, checked against the SHA-256 recorded here, and unpacked into
.tools/chi-<version>-<rid>. One that's already there is used as it is.

The compiler's own source, in selfhost, can only use what this release knows: its language, and its
standard library, which it's built with the first time. To use something newer there, release a chi that
has it first, then put that one's version and hashes here.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64')]
    [string] $RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$version = '0.9.0'
# As the release's SHA256SUMS has them.
$hashes = @{
    'win-x64' = '03acd463f8efd5bf4da35e6a2bafdcb2695400090130a1169e18a8974a93eb7b'
    'win-arm64' = 'bf64722e3da472103d53a0172859313740c244fb2f09347127f9d2298d5db26c'
    'linux-x64' = '4672a78edc34dd4b302e0e93b8c7941df736e17e9c89e63805ac5c49120a4d4a'
    'linux-arm64' = 'b55ddfb79b58325603c6315ade365d6a2fed416966c0b44c8a1997c3b77f36b6'
    'osx-arm64' = 'c074dec721d3a24cbe8d98b84f605c7d073f360b750558b8f39b9424868d18d4'
}
if (!$RuntimeIdentifier) {
    $os = if ($PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
    $RuntimeIdentifier = "$os-$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())"
}
$hash = $hashes[$RuntimeIdentifier]
if (!$hash) { throw "there's no chi $version for $RuntimeIdentifier" }
$windows = $RuntimeIdentifier.StartsWith('win-')
$folder = Join-Path (Split-Path -Parent $PSScriptRoot) ".tools/chi-$version-$RuntimeIdentifier"
$chi = Join-Path $folder $(if ($windows) { 'chi.exe' } else { 'chi' })
if (Test-Path -LiteralPath $chi) { return $chi }

$partial = "$folder.partial"
if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $partial 'chi') | Out-Null
$name = "chi-$RuntimeIdentifier$(if ($windows) { '.zip' } else { '.tar.gz' })"
$archive = Join-Path $partial $name
& (Join-Path $PSScriptRoot 'download.ps1') -Url "https://github.com/GabrielBigardi/chimera/releases/download/v$version/$name" -File $archive -Hash $hash
if ($windows) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, (Join-Path $partial 'chi'))
} else {
    # Tar keeps chi's executable permission.
    & tar -xzf $archive -C (Join-Path $partial 'chi')
    if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
}
Move-Item -LiteralPath (Join-Path $partial 'chi') -Destination $folder
Remove-Item -LiteralPath $partial -Recurse -Force
if (!(Test-Path -LiteralPath $chi)) { throw "$name has no chi" }
$chi
