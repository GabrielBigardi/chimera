<#
.SYNOPSIS
Builds chi, the compiler written in Chimera (selfhost), into a folder with everything it needs besides clang.

.DESCRIPTION
The folder holds chi, the runtime that it links into programs, the standard library (std) and LLVM's
shared library, which chi loads when it starts. scripts/install.ps1 installs such a folder, and
scripts/package-release.ps1 makes a release package of one.

A released chi (scripts/fetch-chi.ps1) builds the first one, which builds the second, which builds the
third. The first is the new compiler made by the old one, so it can differ. The second and the third are
both made by the new one, and must be the same, object for object, or the script stops.

.PARAMETER Output
The folder to make. It mustn't exist yet.

.PARAMETER Runtime
The Chimera runtime library (chimera_runtime.lib or libchimera_runtime.a), built with CMake.

.PARAMETER Llvm
LLVM 20's shared library. The folder gets a copy of it, by the name that chi loads.

.PARAMETER LinkLlvm
Link to LLVM's library instead of copying it (Linux and macOS), for one that belongs to the system.

.PARAMETER Clang
LLVM 20's clang. The default is CHIMERA_CLANG, or clang on PATH.

.PARAMETER Seed
Another chi to build the first one with, such as the installed one, instead of the released one.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Output,
    [Parameter(Mandatory)] [string] $Runtime,
    [Parameter(Mandatory)] [string] $Llvm,
    [switch] $LinkLlvm,
    [string] $Clang = $(if ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG } else { (Get-Command clang -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }),
    [string] $Seed
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$exe = if ($onWindows) { '.exe' } else { '' }
$llvmName = if ($onWindows) { 'LLVM-C.dll' } elseif ($IsMacOS) { 'libLLVM-C.dylib' } else { 'libLLVM-C.so' }
$package = Join-Path $repoPath 'selfhost/chi'
$workPath = Join-Path $repoPath 'build/chi'
if (Test-Path -LiteralPath $Output) { throw "$Output already exists" }
$Runtime = (Resolve-Path -LiteralPath $Runtime).Path
$Llvm = (Resolve-Path -LiteralPath $Llvm).Path
$Seed = if ($Seed) { (Resolve-Path -LiteralPath $Seed).Path } else { & (Join-Path $PSScriptRoot 'fetch-chi.ps1') }

function Invoke-Checked {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
}

function Add-Llvm {
    param([string] $Folder)
    $place = Join-Path $Folder $llvmName
    if (Test-Path -LiteralPath $place) { Remove-Item -LiteralPath $place -Force }
    if ($LinkLlvm -and !$onWindows) { New-Item -ItemType SymbolicLink -Path $place -Target $Llvm | Out-Null }
    else { Copy-Item -LiteralPath $Llvm -Destination $place }
}

# The hash of each object that a build of chi in `Folder` linked, by name.
function Get-Objects {
    param([string] $Folder)
    Get-ChildItem -LiteralPath (Join-Path $Folder ".chi-cache/chi$exe.release") | Where-Object { $_.Extension -in '.o', '.obj' } | Sort-Object Name |
        ForEach-Object { "$($_.Name) $((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }
}

$saved = @{}
foreach ($name in 'CHIMERA_CLANG', 'CHIMERA_RUNTIME_LIBRARY', 'CHIMERA_STD') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:CHIMERA_CLANG = $Clang
    if ($onWindows) { & (Join-Path $package 'link-llvm.ps1') -Llvm (Split-Path -Parent $Clang) -Architecture $architecture }
    else { Invoke-Checked bash @((Join-Path $package 'link-llvm.sh')) }

    $first, $second, $third = 'first', 'second', 'third' | ForEach-Object { Join-Path $workPath $_ }
    # The new chi's builds start from nothing: objects that are left from another run would hide a difference.
    foreach ($folder in $second, $third) { if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force } }
    New-Item -ItemType Directory -Force -Path $first, $second, $third | Out-Null
    # The old chi goes with its own runtime and standard library, and the new one with those of this repository.
    $env:CHIMERA_RUNTIME_LIBRARY = $null
    $env:CHIMERA_STD = $null
    $old = & $Seed --version
    Write-Host "Building chi with $old"
    & $Seed build $package --release -o (Join-Path $first "chi$exe")
    if ($LASTEXITCODE -ne 0) { throw "$old couldn't build the compiler. The compiler's source can only use what that chi has: see scripts/fetch-chi.ps1." }
    Add-Llvm $first
    $env:CHIMERA_RUNTIME_LIBRARY = $Runtime
    $env:CHIMERA_STD = Join-Path $repoPath 'std'
    Write-Host 'Building chi with itself'
    Invoke-Checked (Join-Path $first "chi$exe") @('build', $package, '--release', '-o', (Join-Path $second "chi$exe"))
    Add-Llvm $second
    Write-Host 'Building chi with itself again'
    Invoke-Checked (Join-Path $second "chi$exe") @('build', $package, '--release', '-o', (Join-Path $third "chi$exe"))
    $difference = Compare-Object @(Get-Objects $second) @(Get-Objects $third)
    if ($difference) { throw "chi doesn't build itself the same twice: $(@($difference).Count) objects differ, in $second and $third" }
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}

New-Item -ItemType Directory -Force -Path (Join-Path $Output 'std') | Out-Null
Copy-Item -LiteralPath (Join-Path $third "chi$exe") -Destination $Output
Copy-Item -LiteralPath $Runtime -Destination $Output
Copy-Item -Path (Join-Path $repoPath 'std/*.chi') -Destination (Join-Path $Output 'std')
Add-Llvm $Output
Write-Host "Built chi in $Output"
