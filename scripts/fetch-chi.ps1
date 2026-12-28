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
$version = '0.8.0'
# As the release's SHA256SUMS has them.
$hashes = @{
    'win-x64' = '66ba3ceb1bcf93cae6ccec1164f460446c5f76157d1f129835427fb9a41c1ae9'
    'win-arm64' = '153a9acb3902cedb996cd8d7c5d8e325e77690b3fe5e59b823375035aff56c75'
    'linux-x64' = '316f892cabf2dc5dca707d0552fceedc3b2027c9da685251d1137a7b20274591'
    'linux-arm64' = '560bba98d936315d851c2ba3c05b74a130db5f13143a6fa12d195395e24c0d8e'
    'osx-arm64' = '0ebbfc44fb541c0803841469db0b3c7dfc238442f99e7f5fb7aba3c1a0601989'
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
