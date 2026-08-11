@echo off
title DesignerLockdown - INSTALL
cd /d "%~dp0"

:: Re-launch as administrator if we aren't already.
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Asking for administrator permission...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo ==========================================================
echo   DesignerLockdown - FIRST-TIME INSTALL
echo ==========================================================
echo.
echo This installs the protection app on THIS PC.
echo.
echo You will be asked for 3 things:
echo   1. The designer's login email   (they type this to unlock)
echo   2. The designer's password      (they type this to unlock)
echo   3. YOUR master password         (your emergency way in - keep it secret!)
echo.
echo ----------------------------------------------------------
set /p DEMAIL="Designer login email  : "
set /p DPASS="Designer password     : "
set /p MPASS="YOUR master password  : "
echo ----------------------------------------------------------
echo.

if "%MPASS%"=="" (
    echo ERROR: The master password cannot be empty - it is your emergency way in.
    echo.
    pause
    exit /b
)

echo Unblocking downloaded files...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -Path '%~dp0' -Recurse | Unblock-File"

echo.
echo STEP 1 of 2: Test run (changes NOTHING, just checks everything works)...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -DesignerEmail "%DEMAIL%" -DesignerPassword "%DPASS%" -MasterPassword "%MPASS%" -DryRunPolicy
if %errorlevel% neq 0 (
    echo.
    echo TEST RUN FAILED - nothing was changed. Read the error above.
    echo.
    pause
    exit /b
)

echo.
echo ==========================================================
echo   Test run finished OK. Nothing has been changed yet.
echo ==========================================================
echo.
set /p GOLIVE="Type YES and press Enter to turn protection ON for real: "
if /i not "%GOLIVE%"=="YES" (
    echo.
    echo Cancelled. Nothing was changed. Run this file again when ready.
    echo.
    pause
    exit /b
)

echo.
echo STEP 2 of 2: Installing for real...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -DesignerEmail "%DEMAIL%" -DesignerPassword "%DPASS%" -MasterPassword "%MPASS%"

echo.
echo ==========================================================
echo   DONE.
echo ==========================================================
echo.
echo NEXT: open "Owner Console" on the desktop to finish setup
echo       (protections, websites, file safety), then press
echo       "Turn protection ON".
echo.
echo REMEMBER your emergency ways in:
echo   1. Log in with an ADMIN account (never gets locked)
echo   2. At the lock screen hold  T + H + O  then type your master password
echo   3. Safe Mode (the app does not run there)
echo.
pause
