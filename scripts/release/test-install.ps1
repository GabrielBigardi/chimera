<#
.SYNOPSIS
Checks that install.ps1 leaves the PowerShell window it runs in as it was.

.DESCRIPTION
People run the installer with `irm ... | iex`, so it runs in their own window rather than as a
script. This runs it in the same way, once with a package that isn't there and once with
`Archive`, and fails when a variable or an environment variable is different afterwards.

.PARAMETER Archive
The chi-win-<arch>.zip to install.

.PARAMETER Prefix
Where to install it; what's in <Prefix>\bin is replaced.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Archive,
    [Parameter(Mandatory)] [string] $Prefix
)

# What a new window has. The shell that runs this may have other values.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'Continue'
$env:CHIMERA_PREFIX = $Prefix
$env:CHIMERA_NO_PATH = '1'
# The installer's own check of chi has to do without this one, and then put it back.
$env:CHIMERA_CLANG = 'C:\not\there\clang.exe'
$package = (Resolve-Path -LiteralPath $Archive).Path
$installer = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'install.ps1'))
# The installer's parameters are variables of the window for as long as it runs.
Remove-Variable -Name Archive, Prefix

# Run with `.`, so that it sees the variables that `iex` would leave here.
$look = {
    $seen = @{}
    foreach ($item in Get-Variable -Scope 0) { $seen["`$$($item.Name)"] = "$($item.Value)" }
    foreach ($item in Get-ChildItem Env:) { $seen["`$env:$($item.Name)"] = $item.Value }
    $seen
}
# This script's own, and those that PowerShell keeps for itself: the last ones are the window's, where this may run.
$ignored = '$before', '$after', '$seen', '$item', '$failure', '$file', '$name', '$changes', '$_', '$PSItem', '$Matches', '$foreach', '$input', '$args',
    '$Error', '$StackTrace', '$LASTEXITCODE', '$?', '$^', '$$'
$changes = @()
foreach ($file in 'C:\not\there\chi.zip', $package) {
    $env:CHIMERA_ARCHIVE = $file
    $failure = $null
    $before = . $look
    try { $installer | Invoke-Expression } catch { $failure = "$_" }
    $after = . $look
    if ($file -ne $package) {
        if (!$failure) { throw "installing $file, which isn't there, didn't fail" }
        Write-Host "Without a package it says: $failure"
    } elseif ($failure) { throw $failure }
    foreach ($name in @($before.Keys) + @($after.Keys) | Sort-Object -Unique) {
        if ($name -notin $ignored -and $before[$name] -cne $after[$name]) { $changes += "$name was '$($before[$name])' and is '$($after[$name])' after installing $file" }
    }
}
if ($changes) { throw "install.ps1 changes the window it runs in:`n$($changes -join "`n")" }
Write-Host "install.ps1 leaves the window as it was, in PowerShell $($PSVersionTable.PSVersion)"
