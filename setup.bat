@echo off
setlocal
rem Double-click or run from cmd. Extracts Vexrin-stage1*.zip if it sits next to this file,
rem installs .NET 10 SDK if missing, then restores, builds and tests.
rem Extra arguments pass through, e.g.  setup.bat -SkipTests

if exist "%~dp0scripts\setup.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup.ps1" -RepoRoot "%~dp0." %*
) else if exist "%~dp0setup.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" %*
) else (
    echo Cannot find setup.ps1 next to setup.bat.
    set "RC=1"
    goto :end
)
set "RC=%ERRORLEVEL%"

:end
echo.
if "%RC%"=="0" (echo Finished successfully.) else (echo Failed with exit code %RC%. Scroll up for the error.)
pause
exit /b %RC%
