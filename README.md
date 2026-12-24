# Trimbox

**Play, trim, and compress video on Windows 11.** Start with a clip, cut out what you don’t want, and save a copy without switching apps. Free and open source. No account needed.

[**Download Trimbox 0.5.1 Beta 1 for Windows (x64)**](https://github.com/PLEXFX/trimbox/releases/download/v0.5.1-beta1/Trimbox-Setup.exe) · [Release notes and downloads](https://github.com/PLEXFX/trimbox/releases/tag/v0.5.1-beta1)

## Open a clip

Open a video with Trimbox from File Explorer and it goes straight to the player. Open Trimbox on its own to browse from Home. Pressing E right after a video opens gets you into Trim sooner.

![Animated illustration: a double-click in File Explorer opens Coastal road.mp4 straight into the Trimbox player, and playback begins.](docs/media/trimbox-playback.gif)

## Cut out the middle

Press **E** to enter Trim. Move to the start and end of the section you want out and click **Cut here** at each point. Select that section, click **Remove**, then click **Save cut**.

![Animated illustration: two cut points bracket the middle section. Trimbox marks it Removed and saves the kept sections as a copy.](docs/media/trimbox-trim.gif)

**Save cut** keeps the original by default and joins the kept sections without re-encoding. Cuts snap to keyframes. To compress just the kept footage, choose **Save cut and compress** from the menu next to **Save cut**.

## Make a smaller copy for sharing

In **Compress**, choose **Quality** to adjust the HEVC output and see an estimate. For sharing, choose **Social**, then **Save copy**. Social targets a file under **20 MB at 30 FPS** when the clip can fit. It leaves the original alone.

![Animated illustration: the Compress video panel switches from Quality to Social, shows its 20 MB target, and confirms a saved copy.](docs/media/trimbox-social.gif)

*The three demos are animated illustrations of Trimbox made with synthetic footage. The file sizes are examples.*

## More in Trimbox

- Play video and music with subtitles, audio tracks, chapters, speed controls, and a mini player.
- Browse folders and search your library with **Ctrl+F**.
- Save video or audio from a URL with **Open > From a link**.

## Install and update

Run **Trimbox-Setup.exe**, then open Trimbox from Start. The beta installer is unsigned. Download it from the GitHub release above and check the SHA-256 if Windows warns you.

Already installed? Open **Settings > Updates > Check for updates**. When an update is ready, choose **Restart to update**. Trimbox won’t restart over an unfinished edit or an active save.

## Privacy and support

Local playback and editing work offline. Crash reporting is off unless you turn it on. See [Privacy](PRIVACY.md), [Security](SECURITY.md), or [report a problem](https://github.com/PLEXFX/trimbox/issues/new).

## Build from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Put matching `ffmpeg.exe` and `ffprobe.exe` files in the `tools` folder. See [Gyan’s Windows builds](https://www.gyan.dev/ffmpeg/builds/). For link downloads, add `yt-dlp.exe` from [yt-dlp releases](https://github.com/yt-dlp/yt-dlp/releases). The binaries aren’t checked into this repository.
3. Run `Build.bat` for a Windows x64 build or `BuildInstaller.ps1` to package it with [Velopack](https://velopack.io).
4. Run `dotnet run --project tests/EngineCheck -c Release -- logic` for trim-model checks.

Trimbox is [GPL-3.0](LICENSE) and is based on [Screenbox](https://github.com/huynhsontung/Screenbox) by huynhsontung. See [third-party notices](THIRD-PARTY-NOTICES.md) for dependencies and licenses.
