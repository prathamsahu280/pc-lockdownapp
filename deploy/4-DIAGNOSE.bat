@echo off
title DesignerLockdown - DIAGNOSE
cd /d "%~dp0"

:: Re-launch as administrator if we aren't already.
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Asking for administrator permission...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0diagnose.ps1"
echo.
echo (This only READS settings - it changed nothing.)
echo.
pause
