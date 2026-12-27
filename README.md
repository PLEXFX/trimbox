<div align="center">

<img src="docs/media/trimbox-icon.png" alt="Trimbox icon" width="112" height="112">

<h1>Trimbox</h1>

<h3>Play a video, cut out what you don't want, save a copy.<br>All in one window.</h3>

[![Newest release](https://img.shields.io/github/v/release/PLEXFX/trimbox?include_prereleases&label=release&color=ff9d42)](https://github.com/PLEXFX/trimbox/releases) [![Windows 11 x64](https://img.shields.io/badge/Windows-11%20x64-59636e)](#download) [![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-59636e)](LICENSE)

[Download](#download) · [What it does](#what-it-does) · [Shortcuts](#shortcuts) · [Privacy](#privacy) · [Help](#help)

</div>

![Illustrated demo: two cut points bracket the middle of a video. Trimbox marks it Removed and saves the kept parts as a copy.](docs/media/trimbox-trim.gif)

**Trimbox is a free video player for Windows with trimming and compression built in.** There's no account, and your videos stay on your PC.

## Download

<!-- release:start -->

| System | Version | File | Size |
| --- | --- | --- | --- |
| Windows 11, 64-bit | 0.5.2 beta 1 | [Trimbox-Setup.exe](https://github.com/PLEXFX/trimbox/releases/download/v0.5.2-beta1/Trimbox-Setup.exe) | 250 MB |

Released December 27, 2026. [See what's new in Trimbox 0.5.2 beta 1](https://github.com/PLEXFX/trimbox/releases/tag/v0.5.2-beta1) or browse [all releases](https://github.com/PLEXFX/trimbox/releases).

<!-- release:end -->

Run the installer, then open **Trimbox** from Start.

> [!NOTE]
> This is a beta and the installer isn't signed yet, so Windows may warn about an unknown publisher. Only download it from this repository.

## What it does

| Feature | What you get |
| --- | --- |
| **Play** | Video and music with subtitles, audio tracks, chapters, speed control and a mini player |
| **Trim** | Remove the start, the end or any part in the middle, without re-encoding |
| **Compress** | Make a smaller copy, or choose **Social** to aim for under 20 MB |
| **Browse** | Look through folders and search your library |
| **Save from a link** | Download video or audio with **Open > From a link** |

### Cut a video

1. Press <kbd>E</kbd> to open Trim.
2. Move to each end of the part you don't want and press <kbd>C</kbd> to cut.
3. Select that part, choose **Remove**, then **Save cut**.

You get a new copy by default, and the original is left alone. Cuts snap to the video's keyframes, which is what lets Trimbox save without losing quality.

## Shortcuts

| Key | What it does |
| --- | --- |
| <kbd>Space</kbd> | Play or pause |
| <kbd>J</kbd> / <kbd>L</kbd> | Back or forward 10 seconds |
| <kbd>E</kbd> | Open or close Trim |
| <kbd>C</kbd> | Cut at the playhead |
| <kbd>Ctrl</kbd> + <kbd>Z</kbd> | Undo an edit |
| <kbd>Ctrl</kbd> + <kbd>S</kbd> | Save the cut |
| <kbd>F</kbd> | Full screen |
| <kbd>M</kbd> | Mute |
| <kbd>Ctrl</kbd> + <kbd>F</kbd> | Search your library |

## Privacy

| Stays on your PC | Uses the internet |
| --- | --- |
| Your videos and music | Checking GitHub for updates |
| Your edits and saved copies | Saving a video from a link |
| Your settings | Crash reports, only if you turn them on |

[Read the full privacy statement](PRIVACY.md).

## Help

<details>
<summary>Will trimming change my original video?</summary>

Not by default. Trimbox saves a new copy with the parts you kept.

</details>

<details>
<summary>Why did my cut move a little?</summary>

Cuts snap to the nearest keyframe so the video can be saved without re-encoding.

</details>

<details>
<summary>How do updates work?</summary>

Open **Settings > Updates** to check, or to choose Automatic, Download only, Manual or Off. Automatic updates install when you quit.

</details>

<details>
<summary>Something isn't working</summary>

[Report a problem](https://github.com/PLEXFX/trimbox/issues/new/choose) with your Trimbox and Windows versions.

</details>

## For developers

<details>
<summary>Build from source</summary>

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Put matching `ffmpeg.exe` and `ffprobe.exe` files in the `tools` folder. See [Gyan's Windows builds](https://www.gyan.dev/ffmpeg/builds/). For link downloads, add `yt-dlp.exe` from [yt-dlp releases](https://github.com/yt-dlp/yt-dlp/releases). The binaries aren't checked into this repository.
3. Run `Build.bat` for a Windows x64 build or `BuildInstaller.ps1` to package it with [Velopack](https://velopack.io).
4. Run `dotnet run --project tests/EngineCheck -c Release -- logic` for trim-model checks.

</details>

[Report a security issue](SECURITY.md) · [Changelog](CHANGELOG.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Trimbox is [GPL-3.0](LICENSE) and is based on [Screenbox](https://github.com/huynhsontung/Screenbox) by huynhsontung.
