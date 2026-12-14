<#
.SYNOPSIS
Builds and times the benchmarks in Chimera, C, Go and C#, and checks that they print the same.

.DESCRIPTION
Each folder holds one program written four times: main.chi, main.c, main.go and Program.cs. The
script builds each with optimizations (chi build --release, clang -O2, go build, and a Release
build of C#), runs it -Runs times, and reports the best wall-clock time, so a slow first run
doesn't count. Every language's output must match Chimera's; a mismatch is reported instead of a
time. Languages whose tools aren't installed are skipped. C# times include .NET's start-up, of
about 50 ms.

.PARAMETER Filter
Only benchmarks whose names contain this.

.PARAMETER Runs
How many times to run each program. The default is 3.

.PARAMETER Chi
The chi to use: a command on PATH, a path to chi, or a path to chi.dll to run with dotnet.

.PARAMETER Timeout
Seconds a single run may take before it's stopped and reported as `timeout`. The default is 120.
#>
[CmdletBinding()]
param(
    [string] $Filter = '',
    [int] $Runs = 3,
    [string] $Chi = 'chi',
    [int] $Timeout = 120
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$exe = if ($onWindows) { '.exe' } else { '' }
$clang = if ($env:CHIMERA_CLANG) { $env:CHIMERA_CLANG } else { 'clang' }

function Test-Tool([string] $name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }

function Invoke-Build([string] $command, [string[]] $arguments)
{
    # Notes a compiler writes to standard error aren't failures, even in Windows PowerShell.
    $ErrorActionPreference = 'Continue'
    $output = & $command @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "$command failed:`n$($output -join "`n")" }
}

# Runs a program and gives its output and how long it took, or $null output when it takes longer
# than the timeout, in which case it's stopped.
function Invoke-Timed([string] $program)
{
    $start = New-Object Diagnostics.ProcessStartInfo $program
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $output = $process.StandardOutput.ReadToEndAsync()
    if (!$process.WaitForExit($Timeout * 1000))
    {
        $process.Kill()
        $process.WaitForExit()
        return @{ Output = $null; Seconds = $watch.Elapsed.TotalSeconds; ExitCode = -1 }
    }
    $watch.Stop()
    return @{ Output = $output.Result.Replace("`r`n", "`n"); Seconds = $watch.Elapsed.TotalSeconds; ExitCode = $process.ExitCode }
}

$languages = [ordered]@{}
$languages['Chimera'] = $Chi.EndsWith('.dll') -or (Test-Tool $Chi) -or (Test-Path -LiteralPath $Chi)
$languages['C'] = Test-Tool $clang
$languages['Go'] = Test-Tool 'go'
$languages['C#'] = Test-Tool 'dotnet'

$benchmarks = Get-ChildItem -LiteralPath $root -Directory | Where-Object { $_.Name -ne 'build' -and $_.Name -like "*$Filter*" } | Sort-Object Name
$results = @()
foreach ($benchmark in $benchmarks)
{
    $name = $benchmark.Name
    $build = Join-Path $root "build/$name"
    New-Item -ItemType Directory -Force -Path $build | Out-Null
    $programs = [ordered]@{}
    foreach ($language in $languages.Keys)
    {
        if (!$languages[$language]) { continue }
        try
        {
            switch ($language)
            {
                'Chimera'
                {
                    $output = Join-Path $build "chimera$exe"
                    $source = Join-Path $benchmark.FullName 'main.chi'
                    if ($Chi.EndsWith('.dll')) { Invoke-Build 'dotnet' @($Chi, 'build', $source, '--release', '-o', $output) }
                    else { Invoke-Build $Chi @('build', $source, '--release', '-o', $output) }
                    $programs[$language] = @($output)
                }
                'C'
                {
                    $source = Join-Path $benchmark.FullName 'main.c'
                    if (!(Test-Path -LiteralPath $source)) { continue }
                    $output = Join-Path $build "c$exe"
                    $arguments = @('-O2', '-o', $output, $source)
                    if (!$onWindows) { $arguments += '-lm' }
                    Invoke-Build $clang $arguments
                    $programs[$language] = @($output)
                }
                'Go'
                {
                    $output = Join-Path $build "go$exe"
                    Invoke-Build 'go' @('build', '-o', $output, (Join-Path $benchmark.FullName 'main.go'))
                    $programs[$language] = @($output)
                }
                'C#'
                {
                    $project = Join-Path $build 'csharp'
                    New-Item -ItemType Directory -Force -Path $project | Out-Null
                    Copy-Item -LiteralPath (Join-Path $benchmark.FullName 'Program.cs') -Destination $project -Force
                    Set-Content -LiteralPath (Join-Path $project 'benchmark.csproj') -Encoding utf8 -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>benchmark</AssemblyName>
  </PropertyGroup>
</Project>
'@
                    Invoke-Build 'dotnet' @('build', $project, '-c', 'Release', '-o', (Join-Path $project 'out'), '-nologo', '-v', 'quiet')
                    $programs[$language] = @((Join-Path $project "out/benchmark$exe"))
                }
            }
        }
        catch { Write-Warning "$name in $($language): $($_.Exception.Message)" }
    }

    $row = [ordered]@{ Benchmark = $name }
    $expected = $null
    foreach ($language in $languages.Keys)
    {
        if (!$programs.Contains($language)) { $row[$language] = '-'; continue }
        $best = [double]::MaxValue
        $text = $null
        $failure = $null
        for ($run = 0; $run -lt $Runs; $run++)
        {
            $result = Invoke-Timed $programs[$language][0]
            if ($null -eq $result.Output) { $failure = 'timeout'; break }
            if ($result.ExitCode -ne 0) { $failure = "exit $($result.ExitCode)"; break }
            $text = $result.Output
            $best = [math]::Min($best, $result.Seconds)
        }
        if ($failure) { $row[$language] = $failure; continue }
        if ($null -eq $expected) { $expected = $text }
        $row[$language] = if ($text -ne $expected) { 'differs' } else { $best.ToString('0.000', [Globalization.CultureInfo]::InvariantCulture) }
    }
    $results += [pscustomobject]$row
    Write-Host "$name done"
}
$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
