# Prepares selfhost/chi/llvm, so that the compiler in Chimera can link LLVM's C library: an import library for
# LLVM-C.dll, which names the functions that src/backend.chi calls. The program then needs LLVM-C.dll next to it or in a
# folder on PATH.
[CmdletBinding()]
param(
    # A folder with LLVM 20's lld-link.exe; by default, the one scripts/setup-llvm-windows.ps1 makes.
    [string] $Llvm,
    [ValidateSet('x64', 'arm64')]
    [string] $Architecture = 'x64',
    [string] $Output
)

$ErrorActionPreference = 'Stop'
if (!$Llvm) { $Llvm = Join-Path $PSScriptRoot '../../.tools/llvm-20.1.8-x64/bin' }
if (!$Output) { $Output = Join-Path $PSScriptRoot 'llvm' }
New-Item -ItemType Directory -Force $Output | Out-Null
$functions = [regex]::Matches((Get-Content -Raw (Join-Path $PSScriptRoot 'src/backend.chi')), '@extern\("C", "(\w+)"\)') | ForEach-Object { '    ' + $_.Groups[1].Value }
$definition = Join-Path $Output 'LLVM-C.def'
[System.IO.File]::WriteAllLines($definition, @('LIBRARY LLVM-C', 'EXPORTS') + $functions)
& (Join-Path $Llvm 'lld-link.exe') /lib "/def:$definition" "/machine:$Architecture" "/out:$(Join-Path $Output 'LLVM-C.lib')"
if ($LASTEXITCODE -ne 0) { throw "lld-link failed with exit code $LASTEXITCODE" }
