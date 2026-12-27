<#
.SYNOPSIS
Fetches LLVM's shared library as chi's release packages ship it, and returns its path.

.DESCRIPTION
Downloads the libLLVM package that the .NET Foundation publishes on nuget.org for one platform, checks it
against the SHA-512 recorded here, and unpacks the library and its license into
.tools/libllvm-<version>-<rid>. A library that's already there is used as it is. Unlike the ones that
Linux distributions and Homebrew have, it needs nothing else from the system, and unlike LLVM's own
release for Windows on ARM64, it can generate WebAssembly. On Windows x64 chi ships LLVM's own.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64')]
    [string] $RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$version = '20.1.2'
# As https://api.nuget.org/v3/registration5-semver1/libllvm.runtime.<rid>/<version>.json lists them, in base64 there.
$hash = @{
    'win-arm64' = 'a59664428a0d7476c137e1e3034edce6188941f86de143fdec18b9a006460acaa1ae75c3ef1efb91a8755ee4fa2878e12f5b5444de19545b9029148fa0be0990'
    'linux-x64' = 'ed72c54fa2794690afbb9b248d32b4564f68752156401dc22e149dc74dce409878b22ac7701e07489523f076c1da7779bf36d65e8a17cc87d029ce184736048c'
    'linux-arm64' = 'f94fc7207e2c4bd17241e322175e1ab18d7658874a8f4760ce519bc9dfdb3ecd602c0ea5a5baa282a16f9238bd361234bd5f226c1a14fd463f426232002906d7'
    'osx-arm64' = '2f4bc76849d86db68f61e575e2050559610eb6238d34ae1a2457ac40dc6c11ba6a74e137c59214b987fbbc6bc1ffb7d6b41a2c269917bfac07267af521bba6d3'
}[$RuntimeIdentifier]
$name = if ($RuntimeIdentifier.StartsWith('win-')) { 'libLLVM.dll' } elseif ($RuntimeIdentifier.StartsWith('osx-')) { 'libLLVM.dylib' } else { 'libLLVM.so' }
$folder = Join-Path (Split-Path -Parent $PSScriptRoot) ".tools/libllvm-$version-$RuntimeIdentifier"
$library = Join-Path $folder $name
if (Test-Path -LiteralPath $library) { return $library }

$partial = "$folder.partial"
if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Recurse -Force }
New-Item -ItemType Directory -Force -Path $partial | Out-Null
$package = "libllvm.runtime.$RuntimeIdentifier"
$archive = Join-Path $partial 'package.zip'
& (Join-Path $PSScriptRoot 'download.ps1') -Url "https://api.nuget.org/v3-flatcontainer/$package/$version/$package.$version.nupkg" -File $archive -Hash $hash -Algorithm SHA512

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($entry in $zip.Entries | Where-Object { $_.FullName -eq "runtimes/$RuntimeIdentifier/native/$name" -or $_.FullName -eq 'LICENSE.TXT' }) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $partial $entry.Name))
    }
} finally { $zip.Dispose() }
if (!(Test-Path -LiteralPath (Join-Path $partial $name))) { throw "$package $version has no $name" }
Remove-Item -LiteralPath $archive
Move-Item -LiteralPath $partial -Destination $folder
$library
