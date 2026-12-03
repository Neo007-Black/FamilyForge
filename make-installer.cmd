@echo off
rem FamilyForge: build for Revit 2022-2026 and make release\FamilyForge-Setup.exe to share.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File ".\make-installer.ps1" > make-installer-log.txt 2>&1
if errorlevel 1 ( echo FAILED - see make-installer-log.txt & pause & exit /b 1 )
echo Done. Your installer: %~dp0release\FamilyForge-Setup.exe
start "" "%~dp0release"
pause
