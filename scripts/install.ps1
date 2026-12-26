<#
.SYNOPSIS
Builds chi from this repository and installs it, so `chi` works from any terminal and editor.

.DESCRIPTION
Builds the C runtime with CMake and chi with scripts/build-chi.ps1, puts them into <Prefix>/bin
(replacing what was there) with the standard library and LLVM's library, records where clang is
in <Prefix>/bin/toolchain.json, checks the installed chi with no CHIMERA_* variables set, and adds
<Prefix>/bin to your PATH. Run it again after pulling changes to update chi. It needs the .NET 10
SDK for the C# compiler that builds chi first, CMake, Ninja and LLVM 20 (on Windows,
scripts/setup-llvm-windows.ps1 downloads LLVM into .tools). chi itself doesn't need .NET.

It also builds the target kits this machine can build, for chi build --target (the Windows kits on
Windows, this machine's Linux kit on Linux), and installs them in <Prefix>/bin/targets with any
other kits in build/targets, such as a Linux kit built in WSL with scripts/build-target-kit.sh.

.PARAMETER Prefix
Where to install; chi goes in <Prefix>/bin. The default is ~/.chimera.

.PARAMETER NoPath
Don't change PATH.

.PARAMETER Uninstall
Remove <Prefix> and its PATH entry instead of installing.
#>
[CmdletBinding()]
param(
    [string] $Prefix = (Join-Path $HOME '.chimera'),
    [switch] $NoPath,
    [switch] $Uninstall
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$binPath = Join-Path ([IO.Path]::GetFullPath($Prefix)) 'bin'

function Invoke-Checked {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
}

function Set-UserPath {
    param([bool] $Present)
    if ($onWindows) {
        $current = [Environment]::GetEnvironmentVariable('Path', 'User')
        $entries = @(if ($current) { $current.Split(';') | Where-Object { $_ -and $_.TrimEnd('\') -ne $binPath.TrimEnd('\') } })
        if ($Present) { $entries = @($binPath) + $entries }
        [Environment]::SetEnvironmentVariable('Path', ($entries -join ';'), 'User')
    }
}

if ($Uninstall) {
    if (!$NoPath) { Set-UserPath $false }
    if (Test-Path -LiteralPath $Prefix) { Remove-Item -LiteralPath $Prefix -Recurse -Force }
    Write-Host "Removed $Prefix$(if ($onWindows -and !$NoPath) { ' and its PATH entry' })."
    return
}

$architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$os = if ($onWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
$rid = "$os-$architecture"
$exe = if ($onWindows) { '.exe' } else { '' }

# clang from LLVM 20: CHIMERA_CLANG, this repository's .tools, the usual install locations, or PATH.
$candidates = @($env:CHIMERA_CLANG)
$candidates += Get-ChildItem -Path (Join-Path $repoPath '.tools') -Filter "llvm-20*" -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName "bin/clang$exe" }
if ($onWindows) { $candidates += Join-Path $env:ProgramFiles 'LLVM/bin/clang.exe' }
elseif ($IsMacOS) { $candidates += '/opt/homebrew/opt/llvm@20/bin/clang', '/usr/local/opt/llvm@20/bin/clang', '/opt/homebrew/opt/llvm/bin/clang', '/usr/local/opt/llvm/bin/clang' }
else { $candidates += '/usr/lib/llvm-20/bin/clang', '/usr/bin/clang-20' }
$candidates += (Get-Command "clang-20", "clang" -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
$clang = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } |
    Where-Object { (& $_ --version 2>&1 | Out-String) -match 'version 20\.' } | Select-Object -First 1
if (!$clang) {
    $hint = if ($onWindows) { 'run scripts/setup-llvm-windows.ps1' } elseif ($IsMacOS) { 'run `brew install llvm@20`' } else { 'install the clang-20 and llvm-20 packages' }
    throw "clang from LLVM 20 wasn't found; $hint, or set CHIMERA_CLANG"
}
$clang = (Resolve-Path -LiteralPath $clang).Path

# LLVM's shared C library: CHIMERA_LLVM_LIBRARY, or the one that comes with clang. chi gets a copy of it on
# Windows and a link to it elsewhere. LLVM's release for Windows on ARM64 can't generate WebAssembly, so
# there chi gets the one that release packages have.
$llvm = $env:CHIMERA_LLVM_LIBRARY
if (!$llvm -and $rid -eq 'win-arm64') { $llvm = & (Join-Path $PSScriptRoot 'fetch-llvm.ps1') -RuntimeIdentifier $rid }
if (!$llvm) {
    $clangDirectory = Split-Path -Parent $clang
    if (!$onWindows) {
        # /usr/bin/clang-20 links to the LLVM install that holds the library.
        $clangReal = (Get-Item -LiteralPath $clang).ResolveLinkTarget($true)
        if ($clangReal) { $clangDirectory = Split-Path -Parent $clangReal.FullName }
    }
    $names = if ($onWindows) { @('LLVM-C.dll') } elseif ($IsMacOS) { @('libLLVM.dylib') } else { @('libLLVM.so.20.1', 'libLLVM.so.20', 'libLLVM-20.so', 'libLLVM.so') }
    $libraryDirectory = if ($onWindows) { $clangDirectory } else { Join-Path $clangDirectory '../lib' }
    $llvm = $names | ForEach-Object { Join-Path $libraryDirectory $_ } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$llvm) { throw "LLVM 20's shared library wasn't found with $clang; set CHIMERA_LLVM_LIBRARY to its full path" }
$llvm = (Resolve-Path -LiteralPath $llvm).Path

# CMake and Ninja, from PATH or, on Windows, from Visual Studio.
if (!(Get-Command cmake -ErrorAction SilentlyContinue) -or !(Get-Command ninja -ErrorAction SilentlyContinue)) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if ($onWindows -and (Test-Path -LiteralPath $vswhere)) {
        $studio = & $vswhere -latest -products * -property installationPath
        $tools = Join-Path $studio 'Common7/IDE/CommonExtensions/Microsoft/CMake'
        $env:PATH = (Join-Path $tools 'CMake/bin') + [IO.Path]::PathSeparator + (Join-Path $tools 'Ninja') + [IO.Path]::PathSeparator + $env:PATH
    }
    if (!(Get-Command cmake -ErrorAction SilentlyContinue) -or !(Get-Command ninja -ErrorAction SilentlyContinue)) { throw 'CMake and Ninja are needed to build the runtime' }
}

Write-Host "Installing chi $rid into $binPath"
Write-Host "  clang: $clang"
Write-Host "  LLVM:  $llvm"

# CMake also needs LLVM's other tools, such as llvm-rc on Windows, from beside clang.
$env:PATH = (Split-Path -Parent $clang) + [IO.Path]::PathSeparator + $env:PATH
$buildPath = Join-Path $repoPath "build/install-$rid"
$runtimeName = if ($onWindows) { 'chimera_runtime.lib' } else { 'libchimera_runtime.a' }
Push-Location $repoPath
try {
    Invoke-Checked cmake @('-S', $repoPath, '-B', $buildPath, '-G', 'Ninja', '-DCMAKE_BUILD_TYPE=Release', "-DCMAKE_C_COMPILER=$clang", '-DBUILD_TESTING=OFF')
    Invoke-Checked cmake @('--build', $buildPath, '--parallel')
    # Everything is made in a folder of its own, which then takes the place of the installed one.
    $stagePath = Join-Path $buildPath 'bin'
    if (Test-Path -LiteralPath $stagePath) { Remove-Item -LiteralPath $stagePath -Recurse -Force }
    & (Join-Path $PSScriptRoot 'build-chi.ps1') -Output $stagePath -Runtime (Join-Path $buildPath "lib/$runtimeName") -Llvm $llvm -LinkLlvm -Clang $clang
    [IO.File]::WriteAllText((Join-Path $stagePath 'toolchain.json'), ([ordered]@{ clang = $clang } | ConvertTo-Json))

    # Target kits, for chi build --target: those this machine builds, and any others already in build/targets.
    $kitsPath = Join-Path $repoPath 'build/targets'
    if ($onWindows) {
        foreach ($target in 'win-x64', 'win-arm64') { & (Join-Path $PSScriptRoot 'build-target-kit.ps1') -Target $target -Clang $clang }
    }
    elseif (!$IsMacOS) {
        Invoke-Checked env @("CHIMERA_CLANG=$clang", 'bash', (Join-Path $PSScriptRoot 'build-target-kit.sh'), $rid)
    }
    foreach ($kit in Get-ChildItem -LiteralPath $kitsPath -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path (Join-Path $_.FullName 'kit.txt') }) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stagePath 'targets') | Out-Null
        Copy-Item -LiteralPath $kit.FullName -Destination (Join-Path $stagePath "targets/$($kit.Name)") -Recurse
        Write-Host "  kit:   $($kit.Name)"
    }

    # The old folder makes room under another name, which works even while an editor runs `chi lsp` from it. What
    # can't be deleted yet is deleted by the next installation.
    $parentPath = Split-Path -Parent $binPath
    New-Item -ItemType Directory -Force -Path $parentPath | Out-Null
    $oldPath = $null
    if (Test-Path -LiteralPath $binPath) {
        $oldPath = "$binPath.old-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
        try { Move-Item -LiteralPath $binPath -Destination $oldPath }
        catch { throw "$binPath couldn't be replaced, and is as it was: $($_.Exception.Message) If a terminal or a program is working in it, close that and run this again." }
    }
    Move-Item -LiteralPath $stagePath -Destination $binPath
    foreach ($old in Get-ChildItem -LiteralPath $parentPath -Directory -Filter 'bin.old-*') { Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    if ($oldPath -and (Test-Path -LiteralPath $oldPath)) { Write-Host 'An editor still runs the chi that was there; restart it to use this one.' }

    # The installed chi must work without the development variables.
    $chi = Join-Path $binPath "chi$exe"
    $saved = @{}
    foreach ($name in 'CHIMERA_CLANG', 'CHIMERA_LLVM_LIBRARY', 'CHIMERA_RUNTIME_LIBRARY', 'CHIMERA_AR', 'CHIMERA_STD', 'CHIMERA_TARGETS') {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $null)
    }
    try {
        Invoke-Checked $chi @('doctor')
        $program = Join-Path $buildPath "hello$exe"
        $output = & $chi run (Join-Path $repoPath 'tests/run/hello.chi') -o $program
        if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -ne 'Hello, world!') { throw 'the installed chi failed to build and run tests/run/hello.chi' }
        # A build with this machine's kit runs here too.
        if (Test-Path (Join-Path $binPath "targets/$rid/kit.txt")) {
            $kitProgram = Join-Path $buildPath "hello-kit$exe"
            Invoke-Checked $chi @('build', (Join-Path $repoPath 'tests/run/hello.chi'), '--target', $rid, '-o', $kitProgram)
            $output = & $kitProgram
            if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -ne 'Hello, world!') { throw "the installed chi's $rid kit failed to build tests/run/hello.chi" }
        }
    }
    finally {
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    }
}
finally {
    Pop-Location
}

if ($NoPath) {
    Write-Host "Installed. Run $chi, or add $binPath to PATH."
}
elseif ($onWindows) {
    Set-UserPath $true
    Write-Host "Installed, and added $binPath to your user PATH. Open a new terminal, and restart editors, to use ``chi``."
}
else {
    Write-Host "Installed. Add this line to your shell's profile (such as ~/.bashrc or ~/.zshrc), then open a new terminal:"
    Write-Host "  export PATH=`"$binPath`:`$PATH`""
}
