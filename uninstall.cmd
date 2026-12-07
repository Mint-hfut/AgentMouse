@echo off
setlocal
where node >nul 2>nul
if errorlevel 1 (
  echo AgentMouse uninstall requires Node.js 18+.
  pause
  exit /b 1
)
node "%~dp0uninstall.mjs" %*
set "agentmouse_exit=%errorlevel%"
if "%~1"=="" pause
exit /b %agentmouse_exit%
