@echo off
setlocal
chcp 65001 >nul 2>&1
if not exist "%~dp0uninstall.mjs" (
  echo Please extract the entire ZIP archive first, then run uninstall.cmd from the extracted folder.
  echo 请先完整解压 ZIP 压缩包，再从解压后的文件夹中运行 uninstall.cmd。
  pause
  exit /b 1
)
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
