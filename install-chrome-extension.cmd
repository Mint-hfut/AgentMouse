@echo off
setlocal
chcp 65001 >nul 2>&1
node "%~dp0agentmouse.mjs" browser-install %*
set EXITCODE=%ERRORLEVEL%
echo.
pause
exit /b %EXITCODE%
