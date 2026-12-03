@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "camPython=python"
if exist ".venv\Scripts\python.exe" set "camPython=%~dp0.venv\Scripts\python.exe"
echo Teste de imagens por 30 segundos. Nao utiliza interface grafica.
echo As fotos e o resultado serao salvos na pasta relatorios.
"%camPython%" -X utf8 testar_cameras.py --seconds 30
pause
