<#
.SYNOPSIS
  Download Three.js r160 into src\FamilyForge.Revit\web\vendor\ so the preview works offline inside WebPak.
#>
$ErrorActionPreference = 'Stop'
$vendor = Join-Path $PSScriptRoot '..\src\FamilyForge.Revit\web\vendor'
New-Item -ItemType Directory -Force -Path (Join-Path $vendor 'addons\controls') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $vendor 'addons\renderers') | Out-Null
$base = 'https://cdn.jsdelivr.net/npm/three@0.160.0'
Invoke-WebRequest "$base/build/three.module.js" -OutFile (Join-Path $vendor 'three.module.js') -UseBasicParsing
Invoke-WebRequest "$base/examples/jsm/controls/OrbitControls.js" -OutFile (Join-Path $vendor 'addons\controls\OrbitControls.js') -UseBasicParsing
Invoke-WebRequest "$base/examples/jsm/renderers/CSS2DRenderer.js" -OutFile (Join-Path $vendor 'addons\renderers\CSS2DRenderer.js') -UseBasicParsing
Invoke-WebRequest "$base/LICENSE" -OutFile (Join-Path $vendor 'THREE-LICENSE.txt') -UseBasicParsing
Write-Host "Three.js r160 saved offline to $vendor."
