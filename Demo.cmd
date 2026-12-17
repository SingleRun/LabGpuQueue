@echo off
setlocal
for /f "tokens=2 delims=:" %%C in ('chcp') do set "savedCP=%%C"
chcp 65001 >nul
start "" "%~dp0dist\实验室GPU排队.exe" --demo
if defined savedCP chcp %savedCP% >nul
"%~dp0dist\gpuq.exe" --demo serve
if errorlevel 1 pause
