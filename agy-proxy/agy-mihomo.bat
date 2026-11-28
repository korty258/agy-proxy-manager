@echo off
chcp 65001 >nul
setlocal
title agy-mihomo
if "%~1"=="" (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0agy-mihomo.ps1" -Action menu
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0agy-mihomo.ps1" %*
)
set "RC=%ERRORLEVEL%"
if "%~1"=="" if not "%RC%"=="0" pause
exit /b %RC%
