<#
.SYNOPSIS
Packages this VS Code extension as artifacts/chimera-<version>.vsix, with no npm tools.

.DESCRIPTION
Install the result with `code --install-extension artifacts/chimera-<version>.vsix`, or in VS Code
with Extensions > ... > Install from VSIX.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = $PSScriptRoot
$package = Get-Content -Raw -LiteralPath (Join-Path $root 'package.json') | ConvertFrom-Json
$artifacts = Join-Path (Split-Path -Parent (Split-Path -Parent $root)) 'artifacts'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
$output = Join-Path $artifacts "$($package.name)-$($package.version).vsix"
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output }

$description = [Security.SecurityElement]::Escape($package.description)
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011" xmlns:d="http://schemas.microsoft.com/developer/vsx-schema-design/2011">
  <Metadata>
    <Identity Language="en-US" Id="$($package.name)" Version="$($package.version)" Publisher="$($package.publisher)" />
    <DisplayName>$($package.displayName)</DisplayName>
    <Description xml:space="preserve">$description</Description>
    <Categories>$($package.categories -join ',')</Categories>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="$($package.engines.vscode)" />
      <Property Id="Microsoft.VisualStudio.Code.ExtensionDependencies" Value="" />
      <Property Id="Microsoft.VisualStudio.Code.ExtensionPack" Value="" />
      <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="workspace" />
    </Properties>
  </Metadata>
  <Installation>
    <InstallationTarget Id="Microsoft.VisualStudio.Code" />
  </Installation>
  <Dependencies />
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" />
  </Assets>
</PackageManifest>
"@
$types = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension=".json" ContentType="application/json" />
  <Default Extension=".js" ContentType="application/javascript" />
  <Default Extension=".py" ContentType="text/x-python" />
  <Default Extension=".natvis" ContentType="text/xml" />
  <Default Extension=".txt" ContentType="text/plain" />
  <Default Extension=".vsixmanifest" ContentType="text/xml" />
</Types>
'@

$archive = [IO.Compression.ZipFile]::Open($output, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in @(@('[Content_Types].xml', $types), @('extension.vsixmanifest', $manifest))) {
        $writer = New-Object IO.StreamWriter(($archive.CreateEntry($entry[0])).Open(), (New-Object Text.UTF8Encoding($false)))
        try { $writer.Write($entry[1]) } finally { $writer.Dispose() }
    }
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Name -ne 'package.ps1' }) {
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/').Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "extension/$relative") | Out-Null
    }
    $license = Join-Path (Split-Path -Parent (Split-Path -Parent $root)) 'LICENSE'
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $license, 'extension/LICENSE.txt') | Out-Null
}
finally { $archive.Dispose() }
Write-Host "Packaged $output"
