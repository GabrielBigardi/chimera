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
$ProgressPreference = 'SilentlyContinue'
$version = '20.1.2'
# As https://api.nuget.org/v3/registration5-semver1/libllvm.runtime.<rid>/<version>.json lists them.
$hash = @{
    'win-arm64' = 'pZZkQooNdHbBN+HjA07c5hiJQfht4UP97Bi5oAZGCsqhrnXD7x77kah1XuT6KHjhL1tURN4ZVFuQKRSPoL4JkA=='
    'linux-x64' = '7XLFT6J5RpCvu5skjTK0Vk9odSFWQB3CLhSdx03OQJh4sirHcB4HSJUj8HbB2nd5vzbWXooXzIfQKc4YRzYEjA=='
    'linux-arm64' = '+U/HIH4sS9FyQeMiF14asY12WIdKj0dgzlGbyd/bPs1gLA6lpbqigqFvkji9NhI0vV8ibBoU/UY/QmIyACkG1w=='
    'osx-arm64' = 'L0vHaEnYbbaPYeV14gUFWWEOtiONNK4aJFesQNxsEbpqdOE3xZIUuYf7vGvB/7fWtBosJpkXv6wHJnr1Ibum0w=='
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
$url = "https://api.nuget.org/v3-flatcontainer/$package/$version/$package.$version.nupkg"
Write-Host "Downloading $url"
# Windows PowerShell 5.1 may not offer TLS 1.2 by default.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
for ($attempt = 1; ; $attempt++) {
    try { Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing; break }
    catch { if ($attempt -eq 3) { throw } else { Start-Sleep -Seconds (5 * $attempt) } }
}
$sha = [Security.Cryptography.SHA512]::Create()
$stream = [IO.File]::OpenRead($archive)
try { $actual = [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose(); $sha.Dispose() }
if ($actual -ne $hash) { throw "$package $version doesn't match its SHA-512; the download may be damaged" }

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
