[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$version = '20.1.8'
$archiveArch = if ($Architecture -eq 'arm64') { 'aarch64' } else { 'x86_64' }
$archiveName = "clang+llvm-$version-$archiveArch-pc-windows-msvc.tar.xz"
$expectedHash = if ($Architecture -eq 'arm64') {
    '0df3e81e8fe26370dd2b60b9e009d81cd130d3fdc41b257434aa663c5d9f0c13'
} else {
    'f229769f11d6a6edc8ada599c0cda964b7dee6ab1a08c6cf9dd7f513e85b107f'
}
$toolsPath = Join-Path $repoPath '.tools'
$installPath = Join-Path $toolsPath "llvm-$version-$Architecture"
$clangPath = Join-Path $installPath 'bin/clang.exe'
$libraryPath = Join-Path $installPath 'bin/LLVM-C.dll'
$markerPath = Join-Path $installPath '.verified-sha256'

if (!(Test-Path -LiteralPath $markerPath) -or
    (Get-Content -LiteralPath $markerPath -Raw).Trim() -ne $expectedHash -or
    !(Test-Path -LiteralPath $clangPath) -or !(Test-Path -LiteralPath $libraryPath)) {
    New-Item -ItemType Directory -Path $toolsPath, $installPath -Force | Out-Null
    $archivePath = Join-Path $toolsPath $archiveName
    if (!(Test-Path -LiteralPath $archivePath)) {
        $url = "https://github.com/llvm/llvm-project/releases/download/llvmorg-$version/$archiveName"
        Write-Host "Downloading LLVM $version for Windows $Architecture"
        curl.exe --fail --location --retry 3 --silent --show-error --output $archivePath $url
        if ($LASTEXITCODE -ne 0) { throw 'LLVM download failed' }
    }
    $actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) { throw 'LLVM archive SHA-256 does not match the official release digest' }
    # Only executables, DLLs and Clang's resource files are needed; omit static LLVM SDK libraries.
    tar --extract --file $archivePath --directory $installPath --strip-components 1 --include '*/bin/*' --include '*/lib/clang/*'
    if ($LASTEXITCODE -ne 0) { throw 'LLVM extraction failed' }
    if (!(Test-Path -LiteralPath $clangPath) -or !(Test-Path -LiteralPath $libraryPath)) {
        throw 'LLVM archive did not contain clang.exe and LLVM-C.dll'
    }
    Set-Content -LiteralPath $markerPath -Value $expectedHash -Encoding ascii
}

$env:CHIMERA_CLANG = $clangPath
$env:CHIMERA_LLVM_LIBRARY = $libraryPath
$env:PATH = "$(Join-Path $installPath 'bin');$env:PATH"
if ($env:GITHUB_ENV) {
    "CHIMERA_CLANG=$clangPath" | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
    "CHIMERA_LLVM_LIBRARY=$libraryPath" | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
    (Join-Path $installPath 'bin') | Out-File -FilePath $env:GITHUB_PATH -Encoding utf8 -Append
}
& $clangPath --version
if ($LASTEXITCODE -ne 0) { throw 'clang failed to start' }
