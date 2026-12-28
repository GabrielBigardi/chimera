<#
.SYNOPSIS
Installs chi on Windows from a GitHub release.

.DESCRIPTION
In PowerShell:

    irm https://github.com/GabrielBigardi/chimera/releases/latest/download/install.ps1 | iex

Downloads chi-win-x64.zip (or chi-win-arm64.zip) and SHA256SUMS from the release, checks the
archive's hash, puts chi in <Prefix>\bin (replacing what was there), adds that to your PATH, and
checks that chi can build a program. Linking needs Microsoft's C runtime and the Windows SDK,
from Visual Studio or its Build Tools with the C++ workload; the check says how to install them.
To pass options through `iex`, set CHIMERA_VERSION, CHIMERA_PREFIX, CHIMERA_ARCHIVE or
CHIMERA_NO_PATH=1 first.

.PARAMETER Version
A release such as 0.4.0. The default is the latest.

.PARAMETER Prefix
Where to install; chi goes in <Prefix>\bin. The default is ~\.chimera.

.PARAMETER Archive
A chi-win-<arch>.zip already on disk, to install instead of downloading one.

.PARAMETER NoPath
Don't change PATH.
#>
[CmdletBinding()]
param(
    [string] $Version = $env:CHIMERA_VERSION,
    [string] $Prefix = $(if ($env:CHIMERA_PREFIX) { $env:CHIMERA_PREFIX } else { Join-Path $HOME '.chimera' }),
    [string] $Archive = $env:CHIMERA_ARCHIVE,
    [switch] $NoPath = $($env:CHIMERA_NO_PATH -eq '1')
)

# `iex` runs this in the window it's typed in. What's set in this block ends with it, so the window stays as it was,
# except for its PATH.
try {
    & {
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $repository = 'GabrielBigardi/chimera'
        $architecture = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64') { 'arm64' } else { 'x64' }
        $name = "chi-win-$architecture.zip"
        $binPath = Join-Path ([IO.Path]::GetFullPath($Prefix)) 'bin'
        $temporary = Join-Path ([IO.Path]::GetTempPath()) ("chi-install-" + [Guid]::NewGuid().ToString('N'))
        $settings = @{}
        New-Item -ItemType Directory -Force -Path $temporary | Out-Null

        try {
            if ($Archive) {
                $zip = (Resolve-Path -LiteralPath $Archive).Path
                Write-Host "Installing chi from $zip"
            } else {
                $base = if ($Version) { "https://github.com/$repository/releases/download/v$($Version.TrimStart('v'))" } else { "https://github.com/$repository/releases/latest/download" }
                # Windows PowerShell 5.1 may not offer TLS 1.2 by default.
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
                $zip = Join-Path $temporary $name
                Write-Host "Downloading $base/$name"
                Invoke-WebRequest -Uri "$base/$name" -OutFile $zip -UseBasicParsing
                $sums = Invoke-WebRequest -Uri "$base/SHA256SUMS" -UseBasicParsing
                $text = if ($sums.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($sums.Content) } else { [string] $sums.Content }
                $expected = ($text -split "`n" | Where-Object { $_ -match "^([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($name))\s*$" } | ForEach-Object { $Matches[1] }) | Select-Object -First 1
                if (!$expected) { throw "SHA256SUMS has no entry for $name" }
                $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
                if ($actual -ne $expected.ToUpperInvariant()) { throw "$name doesn't match its SHA-256 in SHA256SUMS; the download may be damaged" }
            }

            $unpacked = Join-Path $temporary 'bin'
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
            if (!(Test-Path -LiteralPath (Join-Path $unpacked 'chi.exe'))) { throw "$name has no chi.exe" }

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
            Move-Item -LiteralPath $unpacked -Destination $binPath
            foreach ($old in Get-ChildItem -LiteralPath $parentPath -Directory -Filter 'bin.old-*') { Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction SilentlyContinue }
            if ($oldPath -and (Test-Path -LiteralPath $oldPath)) { Write-Host 'An editor still runs the chi that was there; restart it to use this one.' }
            $chi = Join-Path $binPath 'chi.exe'
            Write-Host "Installed $(& $chi --version) in $binPath"

            if (!$NoPath) {
                $current = [Environment]::GetEnvironmentVariable('Path', 'User')
                $entries = @(if ($current) { $current.Split(';') | Where-Object { $_ -and $_.TrimEnd('\') -ne $binPath.TrimEnd('\') } })
                [Environment]::SetEnvironmentVariable('Path', ((@($binPath) + $entries) -join ';'), 'User')
                $env:Path = "$binPath;$env:Path"
                Write-Host "Added $binPath to your PATH; open a new terminal, and restart editors, to use chi."
            }

            # Check that programs build, without settings meant for a development copy of chi.
            foreach ($variable in 'CHIMERA_CLANG', 'CHIMERA_LLVM_LIBRARY', 'CHIMERA_RUNTIME_LIBRARY', 'CHIMERA_AR', 'CHIMERA_STD', 'CHIMERA_TARGETS') {
                if (Test-Path "Env:$variable") {
                    $settings[$variable] = (Get-Item "Env:$variable").Value
                    Remove-Item "Env:$variable"
                }
            }
            Write-Host ''
            & $chi doctor
            $healthy = $LASTEXITCODE -eq 0
            if ($healthy) {
                $hello = Join-Path $temporary 'hello.chi'
                Set-Content -LiteralPath $hello -Value 'function main() { print("Hello from Chimera!") }' -Encoding ascii
                $output = & $chi run $hello -o (Join-Path $temporary 'hello.exe') 2>&1
                $healthy = $LASTEXITCODE -eq 0 -and ($output -join "`n") -match 'Hello from Chimera!'
                if (!$healthy) { Write-Host ($output -join "`n") }
            }
            Write-Host ''
            if ($healthy) { Write-Host 'chi works: it built and ran a program.' }
            else { Write-Warning 'chi is installed, but it can''t build programs yet; install what chi doctor reports missing above, then run chi doctor again.' }
        } finally {
            foreach ($variable in $settings.Keys) { Set-Item "Env:$variable" $settings[$variable] }
            Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
} finally {
    Remove-Variable -Name Version, Prefix, Archive, NoPath -ErrorAction SilentlyContinue
}
