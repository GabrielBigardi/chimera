<#
.SYNOPSIS
Builds a Windows target kit: everything chi needs to link programs for that target on any machine
(chi build --target win-x64), with no Visual Studio or Windows SDK there.

.DESCRIPTION
The kit holds the Chimera runtime compiled for the target, the entry point every program starts
at (runtime/targets/windows/start.c), LLVM's compiler-rt builtins, and import libraries for the
C library (ucrtbase.dll, part of Windows 10 and later) and common system DLLs, made from the names
the DLLs on this machine export. Run it on Windows with LLVM 20 and the Windows SDK's headers
(Visual Studio Build Tools with the C++ workload). scripts/build-target-kit.sh builds Linux kits.

.PARAMETER Target
win-x64 or win-arm64.

.PARAMETER Output
The kit's folder; build/targets/<target> by default.

.PARAMETER Clang
LLVM 20's clang; by default CHIMERA_CLANG, the LLVM in .tools, or clang on PATH.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64')][string] $Target,
    [string] $Output,
    [string] $Clang
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (!$Output) { $Output = Join-Path $repo "build\targets\$Target" }
$clang = if ($Clang) { $Clang } elseif ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG }
    elseif (Test-Path (Join-Path $repo '.tools\llvm-20.1.8-x64\bin\clang.exe')) { Join-Path $repo '.tools\llvm-20.1.8-x64\bin\clang.exe' }
    else { (Get-Command clang -ErrorAction Stop).Source }
$bin = Split-Path -Parent $clang
$triple = @{ 'win-x64' = 'x86_64-pc-windows-msvc'; 'win-arm64' = 'aarch64-pc-windows-msvc' }[$Target]
$machine = @{ 'win-x64' = 'x64'; 'win-arm64' = 'arm64' }[$Target]

function Invoke-Checked([string] $command, [string[]] $arguments)
{
    $ErrorActionPreference = 'Continue'
    $output = & $command @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "$command failed:`n$($output -join "`n")" }
    $output
}

$work = Join-Path $repo "build\kit-work\$Target"
foreach ($folder in $work, $Output) { if (Test-Path $folder) { Remove-Item -Recurse -Force $folder } }
New-Item -ItemType Directory -Force $work, (Join-Path $Output 'lib') | Out-Null

# The runtime, compiled as the native build compiles it, without stack protection.
$flags = @("--target=$triple", '-O3', '-DNDEBUG', '-std=c11', '-D_MT', '-fno-stack-protector', '-ffunction-sections', '-fdata-sections', '-Wall', '-Wextra', '-Wpedantic', '-Werror',
    '-I', (Join-Path $repo 'runtime\include'), '-I', (Join-Path $repo 'runtime\third_party\sqlite'))
$objects = foreach ($source in Get-ChildItem (Join-Path $repo 'runtime\src') -Filter *.c | Sort-Object Name)
{
    $object = Join-Path $work ($source.BaseName + '.obj')
    Invoke-Checked $clang ($flags + @('-c', $source.FullName, '-o', $object)) | Out-Null
    $object
}
# SQLite, with the options runtime/CMakeLists.txt gives it and its own warnings off.
$sqlite = Join-Path $work 'sqlite3.obj'
$sqliteOptions = 'SQLITE_DQS=0', 'SQLITE_DEFAULT_MEMSTATUS=0', 'SQLITE_OMIT_DEPRECATED', 'SQLITE_OMIT_LOAD_EXTENSION', 'SQLITE_OMIT_SHARED_CACHE',
    'SQLITE_LIKE_DOESNT_MATCH_BLOBS', 'SQLITE_ENABLE_FTS5', 'SQLITE_ENABLE_MATH_FUNCTIONS', 'SQLITE_THREADSAFE=1' | ForEach-Object { "-D$_" }
Invoke-Checked $clang (@("--target=$triple", '-O3', '-DNDEBUG', '-std=c11', '-D_MT', '-fno-stack-protector', '-ffunction-sections', '-fdata-sections', '-w') + $sqliteOptions +
    @('-c', (Join-Path $repo 'runtime\third_party\sqlite\sqlite3.c'), '-o', $sqlite)) | Out-Null
$objects = @($objects) + $sqlite
Invoke-Checked (Join-Path $bin 'llvm-lib.exe') (@('/nologo', "/out:$(Join-Path $Output 'chimera_runtime.lib')") + $objects) | Out-Null
Invoke-Checked $clang ($flags + @('-c', (Join-Path $repo 'runtime\targets\windows\start.c'), '-o', (Join-Path $Output 'start.obj'))) | Out-Null
# Integer and floating-point helpers LLVM can call; the LLVM release for x64 Windows has the x64 ones.
$builtins = Join-Path (Split-Path -Parent $bin) "lib\clang\20\lib\windows\clang_rt.builtins-$(if ($machine -eq 'x64') { 'x86_64' } else { 'aarch64' }).lib"
if (Test-Path $builtins) { Copy-Item $builtins (Join-Path $Output 'clang_rt.builtins.lib') }

# Import libraries: the names each DLL exports, which the linker turns into imports. Case matters:
# ucrtbase.dll has both _exit and _Exit, and Sort-Object would take them for the same name.
$dlls = 'ucrtbase', 'kernel32', 'advapi32', 'shell32', 'ws2_32', 'secur32', 'winhttp', 'bcrypt', 'crypt32', 'ncrypt', 'ntdll', 'user32', 'gdi32',
    'ole32', 'oleaut32', 'shlwapi', 'userenv', 'version', 'iphlpapi', 'winmm', 'comdlg32', 'dbghelp', 'dwmapi', 'opengl32'
foreach ($dll in $dlls)
{
    $path = Join-Path $env:SystemRoot "System32\$dll.dll"
    if (!(Test-Path $path)) { continue }
    $names = Invoke-Checked (Join-Path $bin 'llvm-readobj.exe') @('--coff-exports', $path) |
        Where-Object { $_ -match '^\s*Name: (\S+)$' } | ForEach-Object { $Matches[1] } | Sort-Object -Unique -CaseSensitive
    $definition = Join-Path $work "$dll.def"
    Set-Content -Encoding ascii $definition (@("LIBRARY $dll.dll", 'EXPORTS') + ($names | ForEach-Object { "    $_" }))
    Invoke-Checked (Join-Path $bin 'llvm-lib.exe') @('/nologo', "/def:$definition", "/machine:$machine", "/out:$(Join-Path $Output "lib\$dll.lib")") | Out-Null
}
Remove-Item (Join-Path $Output 'lib\*.exp') -ErrorAction SilentlyContinue
$version = (Select-String -Path (Join-Path $repo 'selfhost\chi\src\toolchain.chi') -Pattern '^export var version := "(.*)"').Matches[0].Groups[1].Value
# chi links a kit only if its runtime has the interface chi generates code for (runtimeFingerprint in toolchain.chi).
$header = [IO.File]::ReadAllText((Join-Path $repo 'runtime\include\chi_runtime.h')).Replace("`r`n", "`n")
$hash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($header))
$fingerprint = (-join ($hash | ForEach-Object { $_.ToString('x2') })).Substring(0, 16)
Set-Content -Encoding ascii (Join-Path $Output 'kit.txt') @("chi $version", "runtime $fingerprint", "target $Target", "C library ucrtbase.dll (Windows 10 and later)")
Write-Host "built the $Target kit in $Output"
