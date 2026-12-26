<#
.SYNOPSIS
Builds chi, the compiler written in Chimera (selfhost), into a folder with everything it needs besides clang.

.DESCRIPTION
The folder holds chi, the runtime that it links into programs, the standard library (std) and LLVM's
shared library, which chi loads when it starts. scripts/install.ps1 installs such a folder, and
scripts/package-release.ps1 makes a release package of one.

The C# compiler builds chi first, and that one builds itself. Both must come out the same, object for
object, or the script stops.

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
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Output,
    [Parameter(Mandatory)] [string] $Runtime,
    [Parameter(Mandatory)] [string] $Llvm,
    [switch] $LinkLlvm,
    [string] $Clang = $(if ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG } else { (Get-Command clang -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source })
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

$settings = @{ CHIMERA_CLANG = $Clang; CHIMERA_LLVM_LIBRARY = $Llvm; CHIMERA_RUNTIME_LIBRARY = $Runtime; CHIMERA_STD = (Join-Path $repoPath 'std') }
$saved = @{}
foreach ($name in $settings.Keys) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name]) }
    if ($onWindows) { & (Join-Path $package 'link-llvm.ps1') -Llvm (Split-Path -Parent $Clang) -Architecture $architecture }
    else { Invoke-Checked bash @((Join-Path $package 'link-llvm.sh')) }

    $first = Join-Path $workPath 'first'
    $second = Join-Path $workPath 'second'
    New-Item -ItemType Directory -Force -Path $first, $second | Out-Null
    Write-Host 'Building chi with the C# compiler'
    Invoke-Checked dotnet @('build', (Join-Path $repoPath 'compiler/Chimera.Cli/Chimera.Cli.csproj'), '-c', 'Release', '-nologo', '-v', 'quiet')
    Invoke-Checked dotnet @((Join-Path $repoPath 'compiler/Chimera.Cli/bin/Release/net10.0/chi.dll'), 'build', $package, '--release', '-o', (Join-Path $first "chi$exe"))
    Add-Llvm $first
    Write-Host 'Building chi with itself'
    Invoke-Checked (Join-Path $first "chi$exe") @('build', $package, '--release', '-o', (Join-Path $second "chi$exe"))
    $difference = Compare-Object @(Get-Objects $first) @(Get-Objects $second)
    if ($difference) { throw "chi built by itself isn't the chi that the C# compiler built: $($difference.Count) objects differ" }
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}

New-Item -ItemType Directory -Force -Path (Join-Path $Output 'std') | Out-Null
Copy-Item -LiteralPath (Join-Path $second "chi$exe") -Destination $Output
Copy-Item -LiteralPath $Runtime -Destination $Output
Copy-Item -Path (Join-Path $repoPath 'std/*.chi') -Destination (Join-Path $Output 'std')
Add-Llvm $Output
Write-Host "Built chi in $Output"
