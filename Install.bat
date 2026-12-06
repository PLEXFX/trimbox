@echo off
rem Developer install: builds Trimbox, copies it to %LOCALAPPDATA%\Programs\Trimbox (dev) and adds a Start menu
rem shortcut "Trimbox (dev)". Friends use the installer from GitHub Releases instead (it gets updates; this copy does not).
rem Run it from this folder as .\Install.bat (plain "Install.bat" may not be found). Close Trimbox first.
cd /d "%~dp0"
call Build.bat
if errorlevel 1 exit /b 1

set "SRC=%~dp0src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64"
set "DEST=%LOCALAPPDATA%\Programs\Trimbox (dev)"

taskkill /im ScreenboxTrim.exe /f >nul 2>&1
robocopy "%SRC%" "%DEST%" /MIR /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (
  echo Copy failed.
  pause
  exit /b 1
)

powershell -NoProfile -Command "$s=(New-Object -ComObject WScript.Shell).CreateShortcut([IO.Path]::Combine($env:APPDATA,'Microsoft\Windows\Start Menu\Programs\Trimbox (dev).lnk')); $s.TargetPath=[IO.Path]::Combine($env:LOCALAPPDATA,'Programs\Trimbox (dev)\ScreenboxTrim.exe'); $s.WorkingDirectory=[IO.Path]::Combine($env:LOCALAPPDATA,'Programs\Trimbox (dev)'); $s.Save()"
echo Installed to "%DEST%". Find "Trimbox (dev)" in the Start menu.
