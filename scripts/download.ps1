<#
.SYNOPSIS
Downloads a file whose hash is known, trying up to three times. A file with another hash isn't kept.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Url,
    [Parameter(Mandatory)] [string] $File,
    [Parameter(Mandatory)] [string] $Hash,
    [ValidateSet('SHA256', 'SHA512')] [string] $Algorithm = 'SHA256'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Write-Host "Downloading $Url"
# Windows PowerShell 5.1 may not offer TLS 1.2 by default.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
for ($attempt = 1; ; $attempt++) {
    try { Invoke-WebRequest -Uri $Url -OutFile $File -UseBasicParsing; break }
    catch { if ($attempt -eq 3) { throw } else { Start-Sleep -Seconds (5 * $attempt) } }
}
if ((Get-FileHash -LiteralPath $File -Algorithm $Algorithm).Hash -ne $Hash) {
    Remove-Item -LiteralPath $File
    throw "$Url doesn't match its $Algorithm; the download may be damaged"
}
