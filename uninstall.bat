@echo off
chcp 65001 >nul
setlocal
title Antigravity-Proxy Uninstall
if "%~1"=="" (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0agy-proxy\uninstall-proxy.ps1" -NoPause
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0agy-proxy\uninstall-proxy.ps1" %*
)
set "RC=%ERRORLEVEL%"
if "%~1"=="" pause
exit /b %RC%
