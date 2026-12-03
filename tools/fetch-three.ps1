<#
.SYNOPSIS
  Optional: download Three.js r160 into src\FamilyForge.Revit\web\vendor\ so the preview works offline.
  Afterwards change the import map in web\index.html (and web\viewer.html) to:
    "three": "./vendor/three.module.js",
    "three/addons/": "./vendor/addons/"
#>
$ErrorActionPreference = 'Stop'
$vendor = Join-Path $PSScriptRoot '..\src\FamilyForge.Revit\web\vendor'
New-Item -ItemType Directory -Force -Path (Join-Path $vendor 'addons\controls') | Out-Null
$base = 'https://cdn.jsdelivr.net/npm/three@0.160.0'
Invoke-WebRequest "$base/build/three.module.js" -OutFile (Join-Path $vendor 'three.module.js')
Invoke-WebRequest "$base/examples/jsm/controls/OrbitControls.js" -OutFile (Join-Path $vendor 'addons\controls\OrbitControls.js')
Invoke-WebRequest "$base/LICENSE" -OutFile (Join-Path $vendor 'THREE-LICENSE.txt')
Write-Host "Three.js saved to $vendor. Update the import maps as described at the top of this script."
