# Trimbox

**Play, trim, and compress videos on Windows 11.** Trimbox is a free, open-source desktop app. Watch a clip, remove the parts you don't want, and save a smaller copy without switching apps.

[Download Trimbox for Windows (x64)](https://github.com/PLEXFX/trimbox/releases/download/v0.3.9-beta1/Trimbox-Setup.exe) · [Release notes and checksums](https://github.com/PLEXFX/trimbox/releases/tag/v0.3.9-beta1)

![Trimbox Home showing two synthetic sample clips](docs/screenshots/trimbox-home.png)

## What it does

- **Play:** Open common video and audio formats, change speed or tracks, or keep playing in the mini player while you browse.
- **Trim:** Cut out multiple sections without re-encoding. Press **E** to open the editor.
- **Compress:** Estimate the output size, save as HEVC, or use the Social preset for a shareable copy under 20 MB when the clip can fit.
- **Save safely:** Trimbox saves a copy by default. You can also trim and compress in one pass.
- **Browse:** Find videos or music in your folders. Press **Ctrl+F** to search.

## Install and update

Download **Trimbox-Setup.exe**, run it, then open **Trimbox** from Start. It installs for your Windows account and doesn't require an account in the app. The beta installer is unsigned; check its SHA-256 against the release notes before running it.

**Settings → Updates** shows what Trimbox is doing. When it finds a new version, a brief toast lets you know. When the download is verified, choose **Restart to update**. Trimbox won't restart over an unfinished edit or active save.

![Trimbox downloading a new release and showing the New update available toast](docs/screenshots/trimbox-update-available.png)

![Trimbox showing the verified update, Restart to update, and What's new](docs/screenshots/trimbox-update-ready.png)

## Privacy and support

Trimbox plays local files offline and has no account. Optional crash reporting is off unless you turn it on. See [Privacy](PRIVACY.md), [Security](SECURITY.md), or [report a bug](https://github.com/PLEXFX/trimbox/issues/new).

## Build from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Put `ffmpeg.exe` and `ffprobe.exe` in `tools`. For link downloads, also add `yt-dlp.exe`. These tools aren't checked in.
3. Run `Build.bat` for a Windows x64 build, or `BuildInstaller.ps1` to package it with Velopack.
4. Run `dotnet run --project tests/EngineCheck -c Release -- logic` for the trim-model checks.

Read [third-party notices](THIRD-PARTY-NOTICES.md) for upstream dependencies and licenses. Trimbox is [GPL-3.0](LICENSE) and based on [Screenbox](https://github.com/huynhsontung/Screenbox) by huynhsontung.

