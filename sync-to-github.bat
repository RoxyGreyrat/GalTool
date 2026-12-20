@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
git --version >nul 2>&1 || (echo Git is required. & exit /b 1)
if not exist ".git" (echo Missing .git in this folder. & exit /b 1)
git rev-parse --is-inside-work-tree >nul 2>&1 || exit /b 1
git remote get-url origin >nul 2>&1 || (echo Configure origin first. & exit /b 1)
set "branch="
for /f "delims=" %%B in ('git branch --show-current') do set "branch=%%B"
if not "%branch%"=="main" (echo Switch to main before syncing. & exit /b 1)
git add -A || exit /b 1
git status --short || exit /b 1
git diff --cached --quiet
if errorlevel 2 exit /b 1
if not errorlevel 1 goto push
set "message=%~1"
if not defined message set "message=chore: sync GalTool changes"
git commit -m "%message%" || exit /b 1
:push
git -c http.sslBackend=openssl push -u origin main
exit /b %errorlevel%
