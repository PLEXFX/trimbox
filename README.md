# Screenbox Trim

A video player for Windows 11 that looks like [Screenbox](https://github.com/huynhsontung/Screenbox) and can cut and compress the video you are watching.

- **Player:** plays almost any video through LibVLC. Full-bleed video, controls that fade when idle, audio and subtitle menus, playback speed, aspect ratio, full screen, drag and drop, keyboard shortcuts.
- **Cut:** press `E` (or Trim). Select a section on the play bar, drag its start/end handles, split at the playhead with `S`, remove unwanted sections, and Save cut. Use More for Join, Redo, Reset, and compression in smaller windows. Cutting does not re-encode, so there is no quality loss. Cuts land on keyframes.
- **Compress:** HEVC (H.265) with a quality slider that shows the estimated file size. Uses an NVIDIA graphics card when there is one, otherwise the processor.
- **Saving** makes a checked copy by default. To replace the original, enable **Settings → Saving → Replace the original**. When Windows can recycle the original, the app moves it to the Recycle Bin and offers Undo.

In **0.1.0-beta**, browse videos and music by folder, search both libraries with Ctrl+F, and drag Trim handles to the very start or end of a clip. See [CHANGELOG.md](CHANGELOG.md) for the full list.

## Diagnostics

Logging is always enabled. Use **More → Open logs folder** to find this session's log, or **Open logs folder** on the empty screen.

- Session logs: %LOCALAPPDATA%\Screenbox Trim\Logs\session-*.jsonl. They include startup/opening times, decoder warnings, and editing actions. Records are flushed immediately; larger logs continue in a new part without removing old records.
- Crash reports: crash-*.txt in the same folder, plus the existing %LOCALAPPDATA%\Screenbox Trim\crash.log. Reports include the exception and stack, build information, current media/editor context, and the last 40 records.
- These files stay on this PC. A native process termination may bypass managed exception handlers; the already-written session records remain available.
- SCREENBOXTRIM_HOME redirects these files to a disposable folder for tests. No logging switch is needed.

## Build

Needs the .NET 10 SDK. Visual Studio is not needed.

1. Put `ffmpeg.exe` and `ffprobe.exe` in the `tools` folder (a Windows build from gyan.dev works). They are not stored in the repository.
2. Run `Build.bat`. The program is built to `src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ScreenboxTrim.exe`.
3. `Install.bat` copies it to `%LOCALAPPDATA%\Programs\Screenbox Trim` and adds a Start menu shortcut.

## Layout

- `src\ScreenboxTrim.Engine` cutting, compressing, checking and replacing files (no screens).
- `src\ScreenboxTrim.App` the window.
- `tests\EngineCheck` console checks for the engine. Run `dotnet run --project tests\EngineCheck -c Release -- logic` for trim-model checks only. Full checks require a disposable folder containing a generated 60-second H.264 `src.mp4`; they operate on copies inside that folder.

## Credits

Layout and behavior follow Screenbox by huynhsontung (GPL-3.0). Playback by LibVLC through LibVLCSharp. Cutting and compressing by ffmpeg.
