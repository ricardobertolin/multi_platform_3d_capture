@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "camPython=python"
if exist "..\.venv\Scripts\python.exe" set "camPython=%~dp0..\.venv\Scripts\python.exe"
echo Firmware para ESP32-CAM AI Thinker / ESP32 classico / OV2640.
echo Nao use em ESP32-S3 ou placas com outra pinagem.
echo.
"%camPython%" -X utf8 gravar.py
echo.
set /p camPort=Porta do conversor USB-TTL (exemplo COM5; Enter para sair):
if "%camPort%"=="" exit /b 0
echo Na camera: IO0 em GND. Pressione RESET antes de iniciar.
pause
"%camPython%" -X utf8 gravar.py --port "%camPort%" --board ai-thinker --flash
echo Log salvo na pasta logs.
pause
