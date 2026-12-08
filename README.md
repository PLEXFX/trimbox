# Trimbox

**Play, trim, and compress video on Windows 11.** Open a clip, cut out the parts you don't want, and save a smaller copy without switching apps. Free, open source, and no account required.

**[Download Trimbox for Windows (x64)](https://github.com/PLEXFX/trimbox/releases/download/v0.3.9-beta1/Trimbox-Setup.exe)** · [Release notes and checksum](https://github.com/PLEXFX/trimbox/releases/tag/v0.3.9-beta1)

![Illustration of the Trimbox player showing a coastal-road clip, seek bar, and playback controls](docs/media/trimbox-playback.png)

*Illustrated previews use synthetic footage. They are not screenshots.*

## Cut out a section

Open a video and press **E** to enter Trim. Move the playhead to each end of the section and choose **Cut here**. Select the middle section, choose **Remove**, then choose **Save cut**. You can remove more than one section and save the kept parts without re-encoding. Lossless cuts snap to keyframes.

![Illustrated Trim timeline with the middle of three sections marked Removed and a Save cut button](docs/media/trimbox-trim.png)

<details>
<summary>Watch the illustrated trim demo</summary>

![Animated illustration showing two cuts, marking the middle section for removal, and the Save cut control](docs/media/trimbox-trim.gif)

</details>

## Make a smaller copy

Open **Compress** and choose **Quality** to adjust the HEVC output and see an estimate. For sharing, choose **Social**, then **Save copy**. The preset targets a file under 20 MB at 30 FPS when the clip can fit. It leaves the original alone.

Use **Save cut and compress** from the menu next to **Save cut** to compress only the sections you kept.

![Illustrated Compress panel with Social selected, an under-20 MB target, and Save copy](docs/media/trimbox-social.png)

<details>
<summary>Watch the illustrated Social compression demo</summary>

![Animated illustration switching from Quality to Social, choosing Save copy, and seeing a copy confirmation](docs/media/trimbox-social.gif)

</details>

## Also in Trimbox

- A video and music player with subtitles, audio tracks, playback speed, chapter markers, and a mini player.
- Folder browsing and library search with **Ctrl+F**.
- Save video or audio from a link with **Open > From a link**.

## Install and update

Download **Trimbox-Setup.exe** and open **Trimbox** from Start once it finishes. The app installs for your Windows account. The beta installer is unsigned, so check the download against the SHA-256 in the release notes if Windows warns you.

Go to **Settings > Updates** to check for new versions. When an update is verified and ready, choose **Restart to update**. Trimbox won't restart over an unfinished edit or an active save.

## Privacy and support

Local playback and editing work offline. Crash reporting is off unless you turn it on. See [Privacy](PRIVACY.md), [Security](SECURITY.md), or [report a problem](https://github.com/PLEXFX/trimbox/issues/new).

## Build from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Put `ffmpeg.exe` and `ffprobe.exe` in `tools` (for example, from [Gyan's Windows builds](https://www.gyan.dev/ffmpeg/builds/)). For link downloads, add `yt-dlp.exe` from the [yt-dlp releases](https://github.com/yt-dlp/yt-dlp/releases). These tools aren't checked in.
3. Run `Build.bat` for a Windows x64 build, or `BuildInstaller.ps1` to package it with [Velopack](https://velopack.io).
4. Run `dotnet run --project tests/EngineCheck -c Release -- logic` for the trim-model checks.

## License and credits

Trimbox is [GPL-3.0](LICENSE) and based on [Screenbox](https://github.com/huynhsontung/Screenbox) by huynhsontung. See [Third-party notices](THIRD-PARTY-NOTICES.md) for dependencies and licenses.
