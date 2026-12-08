<#
.SYNOPSIS
  Installs (or removes) FamilyForge for the current user for every Revit version found in dist\.
  Copies dist\<v>\ to %APPDATA%\Autodesk\Revit\Addins\<v>\FamilyForge\ and writes FamilyForge.addin next to it.
.EXAMPLE
  .\install.ps1
  .\install.ps1 -Uninstall
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot 'dist'

if (Get-Process Revit -ErrorAction SilentlyContinue) {
    Write-Warning "Revit is running. Close it first so the add-in files can be replaced."
}

$versions = if ($Uninstall) { 2018..2027 } else { Get-ChildItem $dist -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d{4}$' } | ForEach-Object { [int]$_.Name } }
if (-not $versions) { throw "Nothing to install. Run .\build.ps1 first." }

foreach ($v in $versions) {
    $addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$v"
    $target = Join-Path $addins 'FamilyForge'
    $manifest = Join-Path $addins 'FamilyForge.addin'

    if ($Uninstall) {
        if (Test-Path $manifest) { Remove-Item $manifest -Force }
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        Write-Host "Removed FamilyForge for Revit $v"
        continue
    }

    New-Item -ItemType Directory -Force -Path $target | Out-Null
    if (Test-Path (Join-Path $target 'web')) { Remove-Item (Join-Path $target 'web') -Recurse -Force -ErrorAction SilentlyContinue }
    Copy-Item (Join-Path $dist "$v\*") $target -Recurse -Force
    Remove-Item (Join-Path $target 'FamilyForge.addin') -ErrorAction SilentlyContinue

    $dll = Join-Path $target 'FamilyForge.Revit.dll'
    [xml]$xml = Get-Content (Join-Path $dist "$v\FamilyForge.addin")
    $xml.SelectSingleNode('/RevitAddIns/AddIn/Assembly').InnerText = [string]$dll
    $xml.Save($manifest)
    Write-Host "Installed FamilyForge for Revit $v -> $target" -ForegroundColor Green
}
Write-Host "Start Revit and look for the FamilyForge tab."
