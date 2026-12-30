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
$version = '0.8.1'
# As the release's SHA256SUMS has them.
$hashes = @{
    'win-x64' = '38c3e72d93497bbb7e51f8b5e587dbd1949ff73c7ba778040e98c75468734ed5'
    'win-arm64' = '403c0d6fa263f10c0fb2f80723dd827d15ffc27fb80e5f7f1ede69a06c6c6ae1'
    'linux-x64' = '1f0ce34784540776cc343ef88d454855f64cbf5ebc0d0098b19fc2f60b441841'
    'linux-arm64' = 'bd92dbba9c34fe28584c36b761a911ce00d91f223a3911c43eeac8a0a4116891'
    'osx-arm64' = '47d80219c34a04da66228b80c9953048dcd2e9e47fab5b3df1c8c44ec19fb30a'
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
