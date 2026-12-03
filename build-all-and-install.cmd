@echo off
rem FamilyForge: build for Revit 2022, 2023, 2024, 2025 and 2026, then install for each. Close Revit first.
cd /d "%~dp0"
echo Building FamilyForge for Revit 2022-2026...
powershell -NoProfile -ExecutionPolicy Bypass -File ".\build.ps1" > build-log.txt 2>&1
if errorlevel 1 (
  echo Build FAILED - see build-log.txt
  pause
  exit /b 1
)
echo Installing...
powershell -NoProfile -ExecutionPolicy Bypass -File ".\install.ps1"
echo Done. You can close this window.
pause
