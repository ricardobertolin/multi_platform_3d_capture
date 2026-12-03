@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "camPython=python"
if exist ".venv\Scripts\python.exe" set "camPython=%~dp0.venv\Scripts\python.exe"
"%camPython%" -c "import tkinter; import PIL" >nul 2>nul
if errorlevel 1 (
  echo Execute instalar.bat para preparar Python e as dependencias.
  pause
  exit /b 1
)
"%camPython%" -X utf8 monitor.py
if errorlevel 1 pause
