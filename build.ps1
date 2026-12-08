<#
.SYNOPSIS
  Runs the tests, then builds FamilyForge for each Revit version into dist\<version>\.
.EXAMPLE
  .\build.ps1                      # 2022-2026
  .\build.ps1 -Versions 2025,2026
#>
param(
    [int[]]$Versions = @(2018, 2019, 2020, 2021, 2022, 2023, 2024, 2025, 2026),
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET SDK was not found. Install the .NET 8 SDK (https://dotnet.microsoft.com/download)."
}

if (-not $SkipTests) {
    Write-Host "== Core tests" -ForegroundColor Cyan
    # The test host can be slow to start (antivirus scan, busy PC): wait up to 5 minutes and retry once.
    $env:VSTEST_CONNECTION_TIMEOUT = '300'
    dotnet test tests\FamilyForge.Core.Tests\FamilyForge.Core.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Tests did not finish - retrying once..." -ForegroundColor Yellow
        dotnet build-server shutdown | Out-Null
        dotnet test tests\FamilyForge.Core.Tests\FamilyForge.Core.Tests.csproj -c Release --nologo --no-build
        if ($LASTEXITCODE -ne 0) { throw "Tests failed. To build without tests: .\build.ps1 -SkipTests" }
    }
}

foreach ($v in $Versions) {
    Write-Host "== Revit $v" -ForegroundColor Cyan
    dotnet build src\FamilyForge.Revit\FamilyForge.Revit.csproj -c Release -p:RevitVersion=$v --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build for Revit $v failed." }
}
Write-Host "Done. Output in dist\<version>\. Run .\install.ps1 to install for your user." -ForegroundColor Green
