@echo off
REM CapStudio uninstaller. Removes the program folder, shortcuts and the app-only FFmpeg.
REM Asks before deleting settings and projects. Saved captures and videos are never touched. Keep this file ASCII only.
if not exist "%~dp0uninstall.ps1" (echo Not found: %~dp0uninstall.ps1 & pause & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set "E=%ERRORLEVEL%"
if not "%E%"=="0" pause
exit /b %E%
