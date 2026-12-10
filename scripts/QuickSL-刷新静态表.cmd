@echo off
setlocal
chcp 65001 >nul
title QuickSL - refresh static layout

rem Double-click this when the game updates and QuickSL stops building
rem checkpoints. It regenerates the static layout for the installed build,
rem bumps the version, runs the tests, packages and deploys. It never pushes
rem or publishes; that stays a manual step.
rem
rem The logic lives in the repository; this file only launches it.

set "REPO=D:\Program\GameProject\ProbablyStolen\ProbablyStolenMod"

if not exist "%REPO%\scripts\Refresh-GameVersion.ps1" (
    echo.
    echo The QuickSL repository was not found at:
    echo   %REPO%
    echo Edit REPO in this file if it moved.
    echo.
    pause
    exit /b 1
)

tasklist /fi "imagename eq Probably Stolen.exe" 2>nul | find /i "Probably Stolen.exe" >nul
if not errorlevel 1 (
    echo.
    echo Close Probably Stolen first. Deploying replaces the DLLs in Mods,
    echo and the game holds them open while it runs.
    echo.
    pause
    exit /b 1
)

echo.
echo Rebuilding the QuickSL static layout for the installed game build.
echo   repo:   %REPO%
echo   report: %REPO%\out\refresh-^<timestamp^>\report.md
echo.
echo Extra options go straight through, for example:  -DryRun  or  -NoPackage
echo.

call "%REPO%\scripts\Refresh-GameVersion.cmd" %*
set "CODE=%ERRORLEVEL%"

echo.
if "%CODE%"=="0" (
    echo Finished. The installed mod matches the current game build.
) else (
    echo Stopped with exit code %CODE%. Read the messages above.
)
echo.
pause
exit /b %CODE%
