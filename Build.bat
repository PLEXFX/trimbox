@echo off
rem Builds Screenbox Trim (needs the .NET 10 SDK, no Visual Studio). Output: src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ScreenboxTrim.exe
cd /d "%~dp0"
dotnet build src\ScreenboxTrim.App\ScreenboxTrim.App.csproj -c Release -p:Platform=x64 -nologo -v minimal
if errorlevel 1 (
  echo.
  echo Build failed. Scroll up for the first error.
  pause
)
