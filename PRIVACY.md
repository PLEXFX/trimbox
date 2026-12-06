# Privacy

Trimbox has no account and works offline. Your videos, music and settings never leave your PC.

## Crash reports (off unless you turn them on)

The first time you open Trimbox, Home asks whether to send them. You can change your answer any time in **Settings → Privacy**. Until you say yes, nothing is sent.

When on, Trimbox sends to [Sentry](https://sentry.io):

- **Crash reports:** what went wrong and where in Trimbox's code, the Trimbox version and the Windows version.
- **Sessions:** that the app was opened and whether that run ended normally or crashed, with an anonymous id for this install. This shows how many people use each version and how often it crashes. Nothing about what you watched or did is included.

Crash reports omit the text of exceptions and local file names and paths. They keep the exception type and the code stack, with local directory paths removed.

Builds you make yourself from this source never send anything.

## Network use

- **Updates:** Trimbox checks [GitHub Releases](https://github.com/PLEXFX/trimbox/releases) for a new version. Turn this off in **Settings → Updates**.
- **From a link:** when you save a link, yt-dlp downloads it from that site.

## Local files

Settings and preview pictures are stored in `%LOCALAPPDATA%\Trimbox`. Troubleshooting logs are written only when diagnostics are explicitly enabled for a test build. They may contain file names and are not sent by the app.
