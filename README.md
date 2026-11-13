# Screenbox Trim

A video player for Windows 11 that looks like [Screenbox](https://github.com/huynhsontung/Screenbox) and can cut and compress the video you are watching.

- **Player:** plays almost any video through LibVLC. Full-bleed video, controls that fade when idle, audio and subtitle menus, playback speed, aspect ratio, full screen, drag and drop, keyboard shortcuts.
- **Cut:** press `E` (or Edit), split the timeline with `S`, mark pieces to keep or remove, and save. Cutting does not re-encode, so there is no quality loss. Cuts land on keyframes.
- **Compress:** HEVC (H.265) with a quality slider that shows the estimated file size. Uses an NVIDIA graphics card when there is one, otherwise the processor.
- **Saving replaces the original.** The new file is written next to it and checked first, the old file goes to the Recycle Bin, and a message offers Undo.

## Build

Needs the .NET 10 SDK. Visual Studio is not needed.

1. Put `ffmpeg.exe` and `ffprobe.exe` in the `tools` folder (a Windows build from gyan.dev works). They are not stored in the repository.
2. Run `Build.bat`. The program is built to `src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ScreenboxTrim.exe`.
3. `Install.bat` copies it to `%LOCALAPPDATA%\Programs\Screenbox Trim` and adds a Start menu shortcut.

## Layout

- `src\ScreenboxTrim.Engine` cutting, compressing, checking and replacing files (no screens).
- `src\ScreenboxTrim.App` the window.
- `tests\EngineCheck` console checks for the engine. Run it on a copy of a video, never on one you want to keep.

## Credits

Layout and behavior follow Screenbox by huynhsontung (GPL-3.0). Playback by LibVLC through LibVLCSharp. Cutting and compressing by ffmpeg.
