@echo off
chcp 65001 >nul
cd /d "%~dp0"

if exist "%~dp0CodexHarbor.exe" (
  "%~dp0CodexHarbor.exe" uninstall %*
) else (
  if not exist "%~dp0dist\CodexHarbor.exe" (
    echo [ERROR] CodexHarbor.exe 不存在，请先运行 build.ps1 或下载 Release 包。
    pause
    exit /b 1
  )
  "%~dp0dist\CodexHarbor.exe" uninstall %*
)

set "CODE=%ERRORLEVEL%"
echo.
pause
exit /b %CODE%
