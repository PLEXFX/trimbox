@echo off
rem Starts the installed copy if there is one, otherwise the freshly built one.
set "INSTALLED=%LOCALAPPDATA%\Programs\Screenbox Trim\ScreenboxTrim.exe"
set "BUILT=%~dp0src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ScreenboxTrim.exe"
if exist "%INSTALLED%" (start "" "%INSTALLED%" %*) else (start "" "%BUILT%" %*)
