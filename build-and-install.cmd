@echo off
rem FamilyForge: build for Revit 2025, then install. Close Revit first.
cd /d "%~dp0"
echo Building FamilyForge for Revit 2025...
powershell -NoProfile -ExecutionPolicy Bypass -File ".\build.ps1" -Versions 2025 > build-log.txt 2>&1
if errorlevel 1 (
  echo Build FAILED - see build-log.txt
  pause
  exit /b 1
)
echo Installing...
powershell -NoProfile -ExecutionPolicy Bypass -File ".\install.ps1"
echo Done. You can close this window.
pause
