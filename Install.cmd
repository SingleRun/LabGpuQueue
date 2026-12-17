@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Elevate
if errorlevel 1 (
  echo Installation did not finish. See the administrator window for details.
  pause
  exit /b 1
)
echo Installation completed. Open the desktop shortcut or the Start menu.
pause
