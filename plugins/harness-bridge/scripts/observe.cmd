@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "bridge_location=%USERPROFILE%\.gemini\config\sidecars\harness-bridge-dispatch\adapter-path.txt"
if not exist "%bridge_location%" goto no_adapter
set "bridge_adapter="
<"%bridge_location%" set /p "bridge_adapter="
if not exist "%bridge_adapter%" goto no_adapter
"%bridge_adapter%" --observe-antigravity
exit /b %errorlevel%
:no_adapter
echo {}
exit /b 0
