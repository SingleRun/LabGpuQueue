@echo off
setlocal
for /f "tokens=2 delims=:" %%C in ('chcp') do set "savedCP=%%C"
chcp 65001 >nul
start "" "%~dp0dist\实验室GPU排队.exe" ui --usage
if defined savedCP chcp %savedCP% >nul
