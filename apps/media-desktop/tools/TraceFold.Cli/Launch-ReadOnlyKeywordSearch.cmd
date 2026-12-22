@echo off
setlocal
chcp 65001 >nul 2>&1
set "PWSH_PATH=%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe"
if not exist "%PWSH_PATH%" (
    echo PowerShell 7 was not found at the verified per-user path.
    if "%~1"=="" pause
    exit /b 2
)
"%PWSH_PATH%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-ReadOnlySearch.ps1" %*
set "SCRIPT_EXIT=%ERRORLEVEL%"
if not "%SCRIPT_EXIT%"=="0" (
    if "%~1"=="" pause
)
exit /b %SCRIPT_EXIT%
