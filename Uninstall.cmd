@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall -Elevate
if errorlevel 1 (
  echo Uninstall did not finish. Wait until the queue is empty and close all queue windows.
  pause
  exit /b 1
)
echo Service removed. Configuration and personal logs are preserved.
pause
