@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"
python -c "import sys, tkinter; assert sys.version_info >= (3, 10)" >nul 2>nul
if errorlevel 1 (
  echo Instale Python 3.10 ou mais recente com Tcl/Tk e Add Python to PATH.
  echo Depois abra novamente este instalador.
  pause
  exit /b 1
)
if not exist ".venv\Scripts\python.exe" (
  python -m venv .venv
  if errorlevel 1 goto falha
)
".venv\Scripts\python.exe" -m pip install -r requirements.txt -r requirements-gravacao.txt
if errorlevel 1 goto falha
echo.
echo Instalacao concluida. Use iniciar.bat ou firmware\gravar.bat.
pause
exit /b 0
:falha
echo Falha na instalacao. Confira as mensagens acima e a conexao com a internet.
pause
exit /b 1
