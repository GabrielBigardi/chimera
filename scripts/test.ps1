<#
.SYNOPSIS
Runs Chimera's tests (tests/suite) with chi: one that's built from the sources first, or another.

.DESCRIPTION
The tests are a program in Chimera, which tries chi from the outside, as people use it: it builds and runs programs,
asks for their mistakes, links with target kits and C libraries, and talks to the editor server.

scripts/build.ps1 builds the runtime, and the kit, that this needs.

.PARAMETER Chi
The chi to test, in a folder with everything it needs. By default, build-chi.ps1 builds one in build/tested-chi.

.PARAMETER Configuration
How the tests build their programs. The runtime for a new chi comes from build/<Configuration>.

.PARAMETER Filter
Only run the tests whose names contain this, such as `server/`.
#>
[CmdletBinding()]
param(
    [string] $Chi,
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    [string] $Filter = ''
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$exe = if ($onWindows) { '.exe' } else { '' }

$names = 'CHIMERA_RUNTIME_LIBRARY', 'CHIMERA_STD', 'CHIMERA_TARGETS'
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
Push-Location $repoPath
try {
    if ($Chi) { $Chi = (Resolve-Path -LiteralPath $Chi).Path }
    else {
        $clang = if ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG } else { (Get-Command clang -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source }
        $runtime = Join-Path $repoPath "build/$Configuration/lib/$(if ($onWindows) { 'chimera_runtime.lib' } else { 'libchimera_runtime.a' })"
        if (!(Test-Path -LiteralPath $runtime)) { throw "$runtime doesn't exist; scripts/build.ps1 -Configuration $Configuration builds it" }
        $llvm = if ($env:CHIMERA_LLVM_LIBRARY) { $env:CHIMERA_LLVM_LIBRARY }
            elseif ($onWindows) { Join-Path (Split-Path -Parent $clang) 'LLVM-C.dll' }
            else { throw 'Set CHIMERA_LLVM_LIBRARY to LLVM 20''s shared library' }
        $folder = Join-Path $repoPath 'build/tested-chi'
        if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
        & (Join-Path $PSScriptRoot 'build-chi.ps1') -Output $folder -Runtime $runtime -Llvm $llvm -LinkLlvm:(!$onWindows) -Clang $clang
        $Chi = Join-Path $folder "chi$exe"
    }

    # What's tested is what's in chi's folder, and the kits of this repository.
    $env:CHIMERA_RUNTIME_LIBRARY = $null
    $env:CHIMERA_STD = $null
    if (!$env:CHIMERA_TARGETS) { $env:CHIMERA_TARGETS = Join-Path $repoPath 'build/targets' }
    $tests = Join-Path $repoPath "build/tests/tests$exe"
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $tests) | Out-Null
    & $Chi build tests/suite --release -o $tests
    if ($LASTEXITCODE -ne 0) { throw "chi couldn't build the tests" }
    $options = @('--chi', $Chi)
    if ($Configuration -eq 'Release') { $options += '--release' }
    if ($Filter) { $options += @('--filter', $Filter) }
    & $tests @options
    if ($LASTEXITCODE -ne 0) { throw 'Some of the tests in tests/suite failed' }
}
finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    Pop-Location
}
