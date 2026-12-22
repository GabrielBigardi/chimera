[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-arm64')]
    [string] $RuntimeIdentifier,
    [switch] $Publish
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path -Parent $PSScriptRoot
$buildPath = Join-Path $repoPath "build/$Configuration"
$resultsPath = Join-Path $repoPath "artifacts/test-results/$Configuration"
$clangPath = if ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG } else { (Get-Command clang -ErrorAction Stop).Source }
$runtimeName = if ([Environment]::OSVersion.Platform -eq 'Win32NT') { 'chimera_runtime.lib' } else { 'libchimera_runtime.a' }

function Invoke-Checked {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
}

Push-Location $repoPath
try {
    Invoke-Checked cmake @('-S', $repoPath, '-B', $buildPath, '-G', 'Ninja',
        "-DCMAKE_BUILD_TYPE=$Configuration", "-DCMAKE_C_COMPILER=$clangPath", '-DBUILD_TESTING=ON')
    Invoke-Checked cmake @('--build', $buildPath, '--parallel')
    Invoke-Checked ctest @('--test-dir', $buildPath, '--output-on-failure', '--no-tests=error')
    $env:CHIMERA_RUNTIME_LIBRARY = Join-Path $buildPath "lib/$runtimeName"
    if (!(Test-Path -LiteralPath $env:CHIMERA_RUNTIME_LIBRARY)) { throw 'CMake did not produce the runtime library' }
    # This machine's target kit, which chi build --target and its tests link with (macOS has none yet).
    $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    if ($runtimeName.EndsWith('.lib')) {
        & (Join-Path $PSScriptRoot 'build-target-kit.ps1') -Target "win-$architecture" -Clang $clangPath
    }
    elseif (!$IsMacOS) {
        Invoke-Checked env @("CHIMERA_CLANG=$clangPath", 'bash', (Join-Path $PSScriptRoot 'build-target-kit.sh'), "linux-$architecture")
    }
    $env:CHIMERA_TARGETS = Join-Path $repoPath 'build/targets'
    if ($RuntimeIdentifier) { $env:CHIMERA_EXPECTED_RID = $RuntimeIdentifier }
    $env:CHIMERA_TEST_CONFIGURATION = $Configuration

    # LLVM's release for Windows on ARM64 can't generate WebAssembly. The libLLVM package that chi is
    # published with can, so chi and its tests use the library from there.
    if ($runtimeName.EndsWith('.lib') -and $architecture -eq 'arm64' -and !$env:CHIMERA_LLVM_LIBRARY) {
        Invoke-Checked dotnet @('restore', 'compiler/Chimera.Cli/Chimera.Cli.csproj', '-r', "win-$architecture",
            "-p:NuGetLockFilePath=packages.win-$architecture.lock.json", '-p:RestoreLockedMode=false')
        $packages = (& dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
        $library = Get-ChildItem -Path (Join-Path $packages.Trim() "libllvm.runtime.win-$architecture") -Filter 'libLLVM.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if (!$library) { throw "libLLVM.dll wasn't found in the libLLVM.runtime.win-$architecture package under $packages" }
        $env:CHIMERA_LLVM_LIBRARY = $library.FullName
        Write-Host "Using LLVM from $($library.FullName)"
    }
    Invoke-Checked dotnet @('restore', 'Chimera.slnx', '--locked-mode')
    Invoke-Checked dotnet @('build', 'Chimera.slnx', '-c', $Configuration, '--no-restore')
    Invoke-Checked dotnet @('test', 'tests/Chimera.Tests/Chimera.Tests.csproj', '-c', $Configuration,
        '--no-build', '--no-restore', '--logger', 'trx;LogFileName=tests.trx', '--results-directory', $resultsPath)

    if ($Publish) {
        if (!$RuntimeIdentifier) { throw '-Publish requires -RuntimeIdentifier' }
        $publishPath = Join-Path $repoPath "artifacts/publish/$RuntimeIdentifier"
        Invoke-Checked dotnet @('publish', 'compiler/Chimera.Cli/Chimera.Cli.csproj', '-c', $Configuration,
            '-r', $RuntimeIdentifier, '--self-contained', 'true', '-o', $publishPath,
            "-p:NuGetLockFilePath=packages.$RuntimeIdentifier.lock.json", '-p:RestoreLockedMode=false')
        Copy-Item -LiteralPath $env:CHIMERA_RUNTIME_LIBRARY -Destination (Join-Path $publishPath $runtimeName)
        Copy-Item -LiteralPath (Join-Path $repoPath 'LICENSE') -Destination (Join-Path $publishPath 'LICENSE.txt')
        Copy-Item -LiteralPath (Join-Path $repoPath 'README.md') -Destination $publishPath
        Copy-Item -LiteralPath (Join-Path $repoPath 'chimera-spec.md') -Destination $publishPath
        Copy-Item -LiteralPath (Join-Path $repoPath 'runtime/UNICODE-LICENSE.txt') -Destination $publishPath
        $executableName = if ($runtimeName.EndsWith('.lib')) { 'chi.exe' } else { 'chi' }
        $publishedCompiler = Join-Path $publishPath $executableName
        Invoke-Checked $publishedCompiler @('--version')
        # Exercise the bundled runtime path, without the development override.
        $developmentRuntime = $env:CHIMERA_RUNTIME_LIBRARY
        $env:CHIMERA_RUNTIME_LIBRARY = $null
        try {
            $programPath = Join-Path $buildPath $(if ($runtimeName.EndsWith('.lib')) { 'published-hello.exe' } else { 'published-hello' })
            $output = & $publishedCompiler run tests/run/hello.chi -o $programPath
            if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -ne 'Hello, world!') {
                throw 'Published compiler failed the native Hello, world! smoke test'
            }
            $packageProgram = Join-Path $buildPath $(if ($runtimeName.EndsWith('.lib')) { 'published-package.exe' } else { 'published-package' })
            $output = & $publishedCompiler run examples/local-packages/application --release -o $packageProgram
            if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -ne "Hello, Chimera!`nHello, world!") {
                throw 'Published compiler failed the native local package smoke test'
            }
            $output = & $publishedCompiler test examples/local-packages/application --release
            if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -notmatch '2 passed, 0 failed$') {
                throw 'Published compiler failed the Chimera test runner smoke test'
            }
        } finally {
            $env:CHIMERA_RUNTIME_LIBRARY = $developmentRuntime
        }
        # Tar preserves the Unix apphost's executable permission in Actions artifacts.
        Invoke-Checked tar @('-czf', (Join-Path $repoPath "artifacts/chi-$RuntimeIdentifier.tar.gz"), '-C', $publishPath, '.')
    }
} finally {
    Pop-Location
}
