@echo off
REM CapStudio installer. Double-click after unzipping the package.
REM Shows the install folder (default %LOCALAPPDATA%\Programs\CapStudio, can be changed), copies this folder there, makes Desktop and Start menu shortcuts,
REM installs the WebView2 runtime if it is missing, then starts CapStudio. No administrator rights needed.
REM Exit code 6 = cancelled. An existing install is replaced; the data folder (%LOCALAPPDATA%\CapStudio) is kept. Keep this file ASCII only.
REM No parentheses block here: a folder name like "app (1)" would break it.
if exist "%~dp0install.ps1" goto run
echo Not found: "%~dp0install.ps1" - unzip the package first.
pause
exit /b 1
:run
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "E=%ERRORLEVEL%"
if not "%E%"=="0" if not "%E%"=="6" pause
exit /b %E%
