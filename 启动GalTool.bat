@echo off
setlocal
set "EXE=%~dp0src\GalTool.Desktop\bin\Release\net9.0-windows\GalTool.Desktop.exe"
if not exist "%EXE%" (
    echo [GalTool] Binary not found, building Release...
    call "%~dp0build.bat"
    if errorlevel 1 exit /b 1
)
start "" "%EXE%"
