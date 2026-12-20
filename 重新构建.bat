@echo off
setlocal
echo [1/2] Building frontend...
pushd "%~dp0src\frontend"
call npm run build
if errorlevel 1 (
    popd
    echo Frontend build failed.
    pause
    exit /b 1
)
popd
echo [2/2] Building .NET 9 Release...
dotnet build "%~dp0GalTool.slnx" -c Release
if errorlevel 1 (
    echo Backend build failed.
    pause
    exit /b 1
)
echo Build succeeded.
