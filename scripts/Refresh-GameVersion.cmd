@echo off
setlocal
chcp 65001 >nul
rem Canonical entry point. The launcher in the game folder calls this file, so
rem the logic only lives here.
where pwsh >nul 2>nul
if errorlevel 1 (
    echo PowerShell 7 ^(pwsh^) is required but was not found on PATH.
    echo The game version is read through System.Reflection.Metadata, which
    echo Windows PowerShell 5.1 does not ship.
    exit /b 1
)
pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0Refresh-GameVersion.ps1" %*
exit /b %ERRORLEVEL%
