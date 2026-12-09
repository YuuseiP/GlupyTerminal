@echo off
rem GlupyTerminal: install the in-game assistant plugin (game must be closed). Extra args are passed through, e.g. -InstallBepInEx
setlocal
where pwsh >nul 2>nul
if %errorlevel%==0 (
  pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\install-plugin.ps1" %*
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\install-plugin.ps1" %*
)
set code=%errorlevel%
echo.
pause
exit /b %code%
