<#
.SYNOPSIS
  Builds FamilyForge for Revit 2022-2026 and wraps it into ONE installer exe to share:  release\FamilyForge-Setup.exe
  Your friend double-clicks it; it installs for every Revit version found on their PC.
.EXAMPLE
  .\make-installer.ps1                  # build everything, then make the exe
  .\make-installer.ps1 -SkipBuild       # reuse what is already in dist\
  .\make-installer.ps1 -Versions 2024,2025
#>
param(
    [int[]]$Versions = @(2018, 2019, 2020, 2021, 2022, 2023, 2024, 2025, 2026),
    [switch]$SkipBuild,
    [switch]$SkipObfuscate,
    [string]$AuthEndpoint = ""
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$emailCs = Join-Path $PSScriptRoot 'src\FamilyForge.Core\Settings\EmailAccess.cs'
$origEmailCs = $null
if (-not [string]::IsNullOrWhiteSpace($AuthEndpoint) -and (Test-Path $emailCs)) {
    $origEmailCs = Get-Content $emailCs -Raw -Encoding UTF8
    $patched = $origEmailCs -replace 'public const string DefaultEndpoint = "[^"]*";', ('public const string DefaultEndpoint = "' + $AuthEndpoint.Trim().Replace('"', '') + '";')
    Set-Content $emailCs $patched -Encoding UTF8
}

try {
if (-not $SkipBuild) {
    & .\build.ps1 -SkipTests -Versions $Versions
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

# ---- Code signing (optional). Put your certificate at signing\certificate.pfx (and its password in
# signing\password.txt, or the FAMILYFORGE_PFX_PASSWORD environment variable). Without it nothing is signed.
# Never share or commit the signing folder.
$pfx = if ($env:FAMILYFORGE_PFX) { $env:FAMILYFORGE_PFX } else { Join-Path $PSScriptRoot 'signing\certificate.pfx' }
$signtool = $null
if (Test-Path $pfx) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $signtool) { Write-Warning "A certificate was found but signtool.exe was not (install the Windows SDK). Building unsigned." }
}
$pfxPassword = if ($env:FAMILYFORGE_PFX_PASSWORD) { $env:FAMILYFORGE_PFX_PASSWORD } elseif (Test-Path (Join-Path $PSScriptRoot 'signing\password.txt')) { (Get-Content (Join-Path $PSScriptRoot 'signing\password.txt') -Raw).Trim() } else { '' }
function Sign-File([string]$file) {
    if (-not $signtool) { return }
    $signArgs = @('sign', '/f', $pfx, '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', '/d', 'FamilyForge')
    if ($pfxPassword) { $signArgs += @('/p', $pfxPassword) }
    & $signtool @signArgs $file
    if ($LASTEXITCODE -ne 0) { throw "Signing failed for $file" }
    Write-Host "Signed $(Split-Path $file -Leaf)" -ForegroundColor Green
}
if ($signtool) { Write-Host "== Signing with $(Split-Path $pfx -Leaf)" -ForegroundColor Cyan } else { Write-Host "No certificate: the installer will be unsigned (Windows shows 'More info > Run anyway')." -ForegroundColor DarkGray }

$obfuscar = Join-Path $PSScriptRoot 'tools\obfuscar\tools\Obfuscar.Console.exe'
$obfActive = (-not $SkipObfuscate) -and (Test-Path $obfuscar)
if ($obfActive) { Write-Host "== Obfuscating DLLs with Obfuscar (HideStrings + HidePrivateApi)" -ForegroundColor Cyan }

# Stage dist\<year>\ without debug files, then obfuscate and zip it as the payload.
$stage = Join-Path $PSScriptRoot 'release\stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
foreach ($v in $Versions) {
    $src = Join-Path $PSScriptRoot "dist\$v"
    if (-not (Test-Path (Join-Path $src 'FamilyForge.Revit.dll'))) { throw "dist\$v is missing. Run .\build.ps1 first (or drop -SkipBuild)." }
    $dst = Join-Path $stage "$v"
    Copy-Item $src $dst -Recurse -Force
    Get-ChildItem $dst -Recurse -Include *.pdb,*.xml -File | Where-Object { $_.Name -ne 'FamilyForge.addin' } | Remove-Item -Force
    if ($obfActive) {
        $obfOut = Join-Path $stage "$v-obf"
        New-Item -ItemType Directory -Force -Path $obfOut | Out-Null
        $apiRef = Get-ChildItem "$env:USERPROFILE\.nuget\packages\nice3point.revit.api.revitapi\$v.*\ref\*" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        $uiRef  = Get-ChildItem "$env:USERPROFILE\.nuget\packages\nice3point.revit.api.revitapiui\$v.*\ref\*" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        $netCoreRef = if ($v -ge 2025) { Get-ChildItem "C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Ref\8.*\ref\net8.0" -Directory -ErrorAction SilentlyContinue | Select-Object -Last 1 -ExpandProperty FullName } else { $null }
        $winDeskRef = if ($v -ge 2025) { Get-ChildItem "C:\Program Files\dotnet\packs\Microsoft.WindowsDesktop.App.Ref\8.*\ref\net8.0" -Directory -ErrorAction SilentlyContinue | Select-Object -Last 1 -ExpandProperty FullName } else { $null }
        $net47Ref = if ($v -le 2020) { Join-Path "$env:USERPROFILE\.nuget\packages" "microsoft.netframework.referenceassemblies.net47\1.0.3\build\.NETFramework\v4.7" } else { $null }
        $searchPaths = @($dst, $apiRef, $uiRef, $netCoreRef, $winDeskRef, $net47Ref) | Where-Object { $_ -and (Test-Path $_) } | ForEach-Object { "  <AssemblySearchPath path=`"$_`" />" }
        $cfg = @"
<?xml version='1.0'?>
<Obfuscator>
  <Var name="InPath" value="$dst" />
  <Var name="OutPath" value="$obfOut" />
  <Var name="KeepPublicApi" value="true" />
  <Var name="HidePrivateApi" value="true" />
  <Var name="HideStrings" value="true" />
  <Var name="RenameProperties" value="false" />
  <Var name="RenameEvents" value="false" />
  <Var name="OptimizeMethods" value="true" />
  <Var name="ReuseNames" value="false" />
$($searchPaths -join "`n")
  <Module file="`$(InPath)\FamilyForge.Core.dll" />
  <Module file="`$(InPath)\FamilyForge.Revit.dll" />
</Obfuscator>
"@
        $cfgPath = Join-Path $stage "obfuscar-$v.xml"
        Set-Content $cfgPath $cfg -Encoding UTF8
        & $obfuscar $cfgPath
        if ($LASTEXITCODE -ne 0) { throw "Obfuscar failed for Revit $v." }
        Copy-Item (Join-Path $obfOut 'FamilyForge.Core.dll') (Join-Path $dst 'FamilyForge.Core.dll') -Force
        Copy-Item (Join-Path $obfOut 'FamilyForge.Revit.dll') (Join-Path $dst 'FamilyForge.Revit.dll') -Force
        Remove-Item $obfOut -Recurse -Force
        Remove-Item $cfgPath -Force
    }
    Get-ChildItem $dst -Filter 'FamilyForge*.dll' -File | ForEach-Object { Sign-File $_.FullName }
}
$payload = Join-Path $PSScriptRoot 'release\payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "== Installer exe" -ForegroundColor Cyan
$out = Join-Path $PSScriptRoot 'release\bin'
dotnet build tools\Setup\FamilyForge.Setup.csproj -c Release --nologo -p:PayloadZip="$payload" -o "$out"
if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }

$exe = Join-Path $PSScriptRoot 'release\FamilyForge-Setup.exe'
Copy-Item (Join-Path $out 'FamilyForge-Setup.exe') $exe -Force
Sign-File $exe
Remove-Item $stage -Recurse -Force

@"
FamilyForge for Revit - how to install          Created by TYRO
====================================================================
1. Close Revit.
2. Double-click FamilyForge-Setup.exe. (If Windows says "Windows protected your PC", click "More info",
   then "Run anyway". The installer is not signed yet.)
   If setup finds an older FamilyForge version, click Update to replace those add-ins and keep your settings.
   On a first install, continue with the steps below.
3. Step 1: tick the Revit versions to install for (the ones found on your PC are ticked).
4. Step 2: choose ONE AI provider. Next unlocks when the check passes.
   - Claude Code / Codex / Antigravity: choose Install & sign in or Sign in if needed. Complete the provider prompts.
   - API key: paste your own key and click Check. It is stored encrypted for your Windows user only.
5. Step 3: press Install, then start Revit and open the FamilyForge tab.

No keys or sign-ins are included in this installer.
To remove it: close Revit, run FamilyForge-Setup.exe, and click "Uninstall FamilyForge" at the bottom left of the first screen.
"@ | Set-Content (Join-Path $PSScriptRoot 'release\README.txt') -Encoding UTF8

Write-Host "Done: $exe" -ForegroundColor Green
Write-Host "Share FamilyForge-Setup.exe and README.txt (zip them together if your chat app blocks .exe files)."
} finally {
    if ($origEmailCs -ne $null) { Set-Content $emailCs $origEmailCs -Encoding UTF8 }
}
