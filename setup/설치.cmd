@echo off
REM CapStudio installer. Double-click after unzipping the package.
REM Copies this folder to %LOCALAPPDATA%\Programs\CapStudio, makes Desktop and Start menu shortcuts,
REM installs the WebView2 runtime if it is missing, then starts CapStudio. No administrator rights needed.
REM An existing install is replaced; the data folder (%LOCALAPPDATA%\CapStudio) is kept. Keep this file ASCII only.
if not exist "%~dp0install.ps1" (echo Not found: %~dp0install.ps1 - unzip the package first. & pause & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "E=%ERRORLEVEL%"
if not "%E%"=="0" pause
exit /b %E%
