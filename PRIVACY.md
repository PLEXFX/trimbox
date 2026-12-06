# Privacy

Trimbox has no account and works offline. Your videos, music and settings never leave your PC.

## Crash reports (off unless you turn them on)

The first time you open Trimbox, Home asks whether to send them. You can change your answer any time in **Settings → Privacy**. Until you say yes, nothing is sent.

When on, Trimbox sends to [Sentry](https://sentry.io):

- **Crash reports:** what went wrong and where in Trimbox's code, the Trimbox version and the Windows version.
- **Sessions:** that the app was opened and whether that run ended normally or crashed, with an anonymous id for this install. This shows how many people use each version and how often it crashes. Nothing about what you watched or did is included.

Trimbox never sends file names, folder paths, video or song titles, links you paste, your PC's name or your Windows user name. Text is scrubbed before it leaves: any file path, link, or your user name is replaced by a placeholder.

Builds you make yourself from this source never send anything.

## Network use

- **Updates:** Trimbox checks [GitHub Releases](https://github.com/PLEXFX/trimbox/releases) for a new version. Turn this off in **Settings → Updates**.
- **From a link:** when you save a link, yt-dlp downloads it from that site.

## Local files

Settings, logs and preview pictures are stored in `%LOCALAPPDATA%\Trimbox`. Logs contain file names to help with troubleshooting, and they stay on your PC.
