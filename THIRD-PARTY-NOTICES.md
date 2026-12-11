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

The FFmpeg and LibVLC source code is available at the links above. Trimbox 0.4.4-beta1 packages both tools from the [Gyan FFmpeg 9.1 essentials Windows release](https://github.com/GyanD/codexffmpeg/releases/tag/9.1), configured with `--enable-gpl` and `--enable-version3`. This version is outside the affected range for [CVE-2026-107678](https://nvd.nist.gov/vuln/detail/CVE-2026-107678).

Verify both tools from the same release before packaging. SHA-256:
- Archive: B9BBBB3ACECE000CBEEC994F856649354E52C773807841E78908374B24D658FD
- ffmpeg.exe: ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07
- ffprobe.exe: DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08
