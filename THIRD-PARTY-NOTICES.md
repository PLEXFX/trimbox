# Third-party software

Trimbox includes or uses the following. Each keeps its own license.

| Component | Used for | License | Source |
|---|---|---|---|
| LibVLC (VideoLAN.LibVLC.Windows) | Playback | LGPL-2.1-or-later | https://code.videolan.org/videolan/vlc |
| LibVLCSharp | Playback in .NET | LGPL-2.1-or-later | https://github.com/videolan/libvlcsharp |
| FFmpeg (ffmpeg.exe, ffprobe.exe, gyan.dev build) | Cutting, compressing, reading video details | GPL-3.0 (this build) | https://ffmpeg.org, builds: https://www.gyan.dev/ffmpeg/builds/ |
| yt-dlp | Saving videos and audio from links | Unlicense | https://github.com/yt-dlp/yt-dlp |
| Velopack | Installer and updates | MIT | https://github.com/velopack/velopack |
| Windows App SDK / WinUI 3 | The app's window and controls | MIT | https://github.com/microsoft/WindowsAppSDK |
| Sentry .NET SDK | Crash reports (only when turned on) | MIT | https://github.com/getsentry/sentry-dotnet |
| Screenbox | Design reference for layout and behavior | GPL-3.0 | https://github.com/huynhsontung/Screenbox |

The FFmpeg and LibVLC source code is available at the links above. Releases ship the gyan.dev "essentials" FFmpeg build (9.0.2 at the time of writing, configured with `--enable-gpl --enable-version3`).
