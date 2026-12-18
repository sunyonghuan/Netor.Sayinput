@echo off
rem Netor.Sayinput 调试启动入口，真实实现在 scripts\debug.ps1
rem 用法：debug.cmd [-Configuration Debug|Release] [-Detached] [-Kill] [-SkipProviders] [-NoBuild]
rem 默认每次重新发布供应商子进程；仅确认供应商源码未改时用 -SkipProviders 加快启动。
setlocal
set "SCRIPT=%~dp0scripts\debug.ps1"

where pwsh >nul 2>nul
if not %ERRORLEVEL%==0 (
    echo [x] 未找到 pwsh，请先安装 PowerShell 7 后再运行。
    pause
    exit /b 1
)

pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
set "CODE=%ERRORLEVEL%"
if not "%CODE%"=="0" pause
exit /b %CODE%
