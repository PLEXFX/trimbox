# Trimbox

A free, open-source video player for Windows 11 with simple trim tools. Watch a video, cut out the parts you don't want, shrink the file, and keep going.

## What it does

- **Plays almost anything.** Videos and music through LibVLC: subtitles, audio tracks, playback speed, full screen, a bottom player that keeps going while you browse, and Windows media keys.
- **Trims without losing quality.** Press `E` or click Trim, mark the parts to remove on the play bar, and save. Cuts are copied, not re-encoded, so they are fast and lossless.
- **Compresses.** Shrinks a video to HEVC (H.265) with a size estimate before you start. Uses an NVIDIA graphics card when there is one.
- **Cut and compress in one step.** Save → "Save cut and compress".
- **Saves a link.** Paste a video link on Home (or Open → From a link) to save it to Downloads as MP4, or just the audio as MP3.
- **Safe by default.** Saving makes a checked copy. Replacing the original is an option, and the original then goes to the Recycle Bin with Undo.
- **Your library.** Browse videos and music by folder and search both with Ctrl+F.

## Install

Download `PLEXFX.Trimbox-win-Setup.exe` from the latest [release](https://github.com/PLEXFX/trimbox/releases) and run it. No administrator rights needed.

Windows may say it "protected your PC" because the installer is not code-signed yet. Click **More info → Run anyway**. You can check the file against the SHA-256 checksum listed on the release.

Trimbox updates itself. By default a new version downloads in the background and installs when you close the app. Change this in **Settings → Updates**.

## Privacy

Trimbox works offline and has no account. Crash reports are **off unless you turn them on**. See [PRIVACY.md](PRIVACY.md) for exactly what is and isn't sent.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download). Visual Studio is not needed.

1. Put `ffmpeg.exe` and `ffprobe.exe` in the `tools` folder (the Windows builds from [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) work). For link downloads, add `yt-dlp.exe` from [yt-dlp releases](https://github.com/yt-dlp/yt-dlp/releases). None of these are stored in the repository.
2. Run `Build.bat`. The app is built to `src\ScreenboxTrim.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ScreenboxTrim.exe`.
3. `BuildInstaller.ps1` makes the installer and update packages with [Velopack](https://velopack.io).

Source builds never send crash reports: the Sentry key is only added to official releases (from a local `sentry.dsn` file that is never committed).

### Layout

- `src\ScreenboxTrim.Engine`: cutting, compressing, checking and replacing files (no UI).
- `src\ScreenboxTrim.App`: the WinUI 3 app.
- `tests\EngineCheck`: console checks for the engine. `dotnet run --project tests\EngineCheck -c Release -- logic` runs the trim-model checks.

## Logs

The app keeps local logs to help find problems. **Settings → About → Open logs folder** shows them (`%LOCALAPPDATA%\Trimbox\Logs`). They stay on your PC unless you choose to attach one to a bug report. Logs contain file names, so look before sharing.

## Report a problem

Open an [issue](https://github.com/PLEXFX/trimbox/issues). For security problems, see [SECURITY.md](SECURITY.md).

## License and credits

Trimbox is released under the [GNU GPL v3](LICENSE).

The look and layout follow [Screenbox](https://github.com/huynhsontung/Screenbox) by huynhsontung (GPL-3.0). Playback by LibVLC through LibVLCSharp, cutting and compressing by FFmpeg, link downloads by yt-dlp, updates by Velopack. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
