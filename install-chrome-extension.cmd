@echo off
setlocal
chcp 65001 >nul 2>&1
if not exist "%~dp0agentmouse.mjs" (
  echo Please extract the entire ZIP archive first, then run install-chrome-extension.cmd from the extracted folder.
  echo 请先完整解压 ZIP 压缩包，再从解压后的文件夹中运行 install-chrome-extension.cmd。
  pause
  exit /b 1
)
node "%~dp0agentmouse.mjs" browser-install %*
set "agentmouse_exit=%errorlevel%"
echo.
if "%~1"=="" pause
exit /b %agentmouse_exit%
