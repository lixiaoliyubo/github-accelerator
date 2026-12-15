@echo off
setlocal
cd /d "%~dp0"
title GitHub Accelerator

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator privileges...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0GitHubAccelerator.ps1"

if %errorlevel% neq 0 (
    echo.
    echo [!] Script exited with error code %errorlevel%.
    pause
)
endlocal
