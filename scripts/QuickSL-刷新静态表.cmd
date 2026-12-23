@echo off
setlocal
chcp 65001 >nul
title QuickSL - refresh static layout

rem Double-click this when the game updates and QuickSL stops building
rem checkpoints. It previews a branch-aware static layout refresh.
rem Use -Apply to update the repository archive and manifests.
rem It does not install, commit or publish anything.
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

echo.
echo Rebuilding the QuickSL static layout for the installed game build.
echo   repo:   %REPO%
echo   report: %REPO%\out\refresh-^<timestamp^>\report.md
echo.
echo Extra options go straight through, for example:  -Apply  or  -Track Stable
echo.

call "%REPO%\scripts\Refresh-GameVersion.cmd" %*
set "CODE=%ERRORLEVEL%"

echo.
if "%CODE%"=="0" (
    echo Finished. Check the report. No installed files were changed.
) else (
    echo Stopped with exit code %CODE%. Read the messages above.
)
echo.
pause
exit /b %CODE%
