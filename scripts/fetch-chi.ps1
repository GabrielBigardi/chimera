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
$version = '0.7.0'
# As the release's SHA256SUMS has them.
$hashes = @{
    'win-x64' = '0cd7fe0f3440f5b68b3138d2e359972227596d4effeaa34f0a380aec30685a84'
    'win-arm64' = '3c28a306bb2d4483edf0831b89e1e2f8e59717e4bda0653291b6f4af45ebdc33'
    'linux-x64' = 'a70bf52f27380fb14d9e50639de93021bf9932f4e41cf7038b9b689d26e36ffd'
    'linux-arm64' = '9686b203d4ecb7eeb5100d47655744e207e2411258e9a4b392e1b66d784e20b5'
    'osx-arm64' = 'd4d1448a1e31085a6ecc7ca885db836a2af156ad9a8b0963c15f56d6b8988d82'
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
