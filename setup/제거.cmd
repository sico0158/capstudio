@echo off
REM CapStudio uninstaller. Removes the program folder, shortcuts and the app-only FFmpeg.
REM Asks before deleting settings and projects. Saved captures and videos are never touched. Keep this file ASCII only.
REM No parentheses block here: a folder name like "app (1)" would break it.
if exist "%~dp0uninstall.ps1" goto run
echo Not found: "%~dp0uninstall.ps1"
pause
exit /b 1
:run
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set "E=%ERRORLEVEL%"
if not "%E%"=="0" pause
exit /b %E%
