@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "camPython=python"
if exist "..\.venv\Scripts\python.exe" set "camPython=%~dp0..\.venv\Scripts\python.exe"
"%camPython%" -X utf8 gravar.py
echo.
set /p camPort=Porta do conversor USB-TTL (exemplo COM18; Enter para sair):
if "%camPort%"=="" exit /b 0
"%camPython%" -X utf8 monitor_serial.py --port "%camPort%" --seconds 120
pause
