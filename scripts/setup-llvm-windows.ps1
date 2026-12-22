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
$markerPath = Join-Path $installPath '.verified-sha256'

function Test-LlvmInstallation {
    param([string] $Path)

    $expectedMachine = if ($Architecture -eq 'arm64') { 0xaa64 } else { 0x8664 }
    try {
        # An x64 executable can run under ARM64 emulation, but its DLL cannot be
        # loaded by an ARM64 .NET process. Check the actual PE machine types.
        foreach ($name in @('clang.exe', 'lld-link.exe', 'LLVM-C.dll')) {
            $filePath = Join-Path $Path "bin/$name"
            if (!(Test-Path -LiteralPath $filePath -PathType Leaf)) { return $false }
            $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead($filePath))
            try {
                if ($reader.ReadUInt16() -ne 0x5a4d) { return $false }
                $reader.BaseStream.Position = 0x3c
                $offset = $reader.ReadInt32()
                if ($offset -lt 0x40 -or $offset -gt $reader.BaseStream.Length - 6) { return $false }
                $reader.BaseStream.Position = $offset
                if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expectedMachine) {
                    return $false
                }
            } finally {
                $reader.Dispose()
            }
        }
        if (!(Test-Path -LiteralPath (Join-Path $Path 'lib/clang/20/include/stddef.h') -PathType Leaf)) {
            return $false
        }
        $clangVersion = & (Join-Path $Path 'bin/clang.exe') --version 2>&1
        if ($LASTEXITCODE -ne 0 -or ($clangVersion -join "`n") -notmatch '(?m)^clang version 20\.1\.8(?:\s|$)') {
            return $false
        }
        $lldVersion = & (Join-Path $Path 'bin/lld-link.exe') --version 2>&1
        return $LASTEXITCODE -eq 0 -and ($lldVersion -join "`n") -match '^LLD 20\.1\.8(?:\s|$)'
    } catch {
        Write-Verbose "Ignoring unusable LLVM installation at ${Path}: $_"
        return $false
    }
}

function Get-VerifiedLlvmArchive {
    param([string] $Url, [string] $ArchivePath, [string] $Hash, [int] $TimeoutSeconds = 180)

    if ((Test-Path -LiteralPath $ArchivePath -PathType Leaf) -and
        (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash.ToLowerInvariant() -eq $Hash) {
        return
    }

    # Never treat a cancelled or incomplete transfer as a finished archive.
    $partialPath = "$ArchivePath.partial"
    $toolsPrefix = [System.IO.Path]::GetFullPath($toolsPath) + [System.IO.Path]::DirectorySeparatorChar
    if (![System.IO.Path]::GetFullPath($ArchivePath).StartsWith($toolsPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'LLVM download path must stay inside the repository tools directory'
    }
    try {
        Write-Host "Downloading LLVM $version for Windows $Architecture ($TimeoutSeconds seconds per attempt, one retry)"
        Write-Host $Url
        # Show curl's transfer meter; fail on a stalled connection and bound retries.
        curl.exe --fail --location --show-error --connect-timeout 20 --max-time $TimeoutSeconds `
            --speed-limit 102400 --speed-time 30 --retry 1 --retry-delay 2 --retry-max-time ($TimeoutSeconds + 5) `
            --output $partialPath $Url
        if ($LASTEXITCODE -ne 0) { throw "LLVM download failed (curl exit code $LASTEXITCODE)" }
        $actualHash = (Get-FileHash -LiteralPath $partialPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -ne $Hash) { throw 'LLVM archive SHA-256 does not match the official release digest' }
        Move-Item -LiteralPath $partialPath -Destination $ArchivePath -Force
    } finally {
        if (Test-Path -LiteralPath $partialPath) { Remove-Item -LiteralPath $partialPath -Force }
    }
}

# GitHub's Windows x64 image already includes the pinned toolchain. Reuse an
# installation only when its version, native architecture and required files match.
$candidates = @()
if ($env:ProgramFiles) { $candidates += Join-Path $env:ProgramFiles 'LLVM' }
$clangCommand = Get-Command clang.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($clangCommand) { $candidates += Split-Path -Parent (Split-Path -Parent $clangCommand.Source) }
$selectedPath = $null
foreach ($candidate in ($candidates | Select-Object -Unique)) {
    # A repository cache must pass the digest marker check below.
    if ([System.IO.Path]::GetFullPath($candidate) -eq [System.IO.Path]::GetFullPath($installPath)) { continue }
    if (Test-LlvmInstallation $candidate) {
        $selectedPath = $candidate
        Write-Host "Using installed LLVM $version for Windows $Architecture at $selectedPath"
        break
    }
}

if (!$selectedPath) {
    if (!(Test-Path -LiteralPath $markerPath) -or
        (Get-Content -LiteralPath $markerPath -Raw).Trim() -ne $expectedHash -or
        !(Test-LlvmInstallation $installPath)) {
        New-Item -ItemType Directory -Path $toolsPath, $installPath -Force | Out-Null
        $archivePath = Join-Path $toolsPath $archiveName
        $url = "https://github.com/llvm/llvm-project/releases/download/llvmorg-$version/$archiveName"
        Get-VerifiedLlvmArchive -Url $url -ArchivePath $archivePath -Hash $expectedHash
        Write-Host "Extracting verified LLVM $version archive"
        # Only executables, DLLs and Clang's resource files are needed; omit static LLVM SDK libraries.
        tar --extract --file $archivePath --directory $installPath --strip-components 1 --include '*/bin/*' --include '*/lib/clang/*'
        if ($LASTEXITCODE -ne 0) { throw 'LLVM extraction failed' }
        if (!(Test-LlvmInstallation $installPath)) { throw 'LLVM archive did not contain a usable native LLVM 20.1.8 toolchain' }
        Set-Content -LiteralPath $markerPath -Value $expectedHash -Encoding ascii
    }
    $selectedPath = $installPath
    Write-Host "Using verified LLVM $version for Windows $Architecture at $selectedPath"
}

$clangPath = Join-Path $selectedPath 'bin/clang.exe'
$libraryPath = Join-Path $selectedPath 'bin/LLVM-C.dll'
$env:CHIMERA_CLANG = $clangPath
# LLVM's release for Windows on ARM64 can't generate WebAssembly, so there scripts/build.ps1 and
# scripts/install.ps1 use the LLVM library from the libLLVM package, which chi is published with.
if ($Architecture -ne 'arm64') { $env:CHIMERA_LLVM_LIBRARY = $libraryPath }
$env:PATH = "$(Join-Path $selectedPath 'bin');$env:PATH"
if ($env:GITHUB_ENV) {
    "CHIMERA_CLANG=$clangPath" | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append
    if ($Architecture -ne 'arm64') { "CHIMERA_LLVM_LIBRARY=$libraryPath" | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append }
    (Join-Path $selectedPath 'bin') | Out-File -FilePath $env:GITHUB_PATH -Encoding utf8 -Append
}
& $clangPath --version
if ($LASTEXITCODE -ne 0) { throw 'clang failed to start' }
