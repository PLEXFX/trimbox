# Changelog

## 0.5.3-beta1 (2027-01-01)

- Opening a sound file from File Explorer now opens a small window. Playing a video or going Home brings back your usual window size.
- Sound-only MP4, MOV, MKV and WebM files now show the audio view, without Trim or Compress.
- Sound files in Recent show a music note instead of a video preview.
- Fixed the play bar flickering when a video opens and when you go back to the bottom player.

## 0.5.2-beta1 (2026-12-27)

- Switching between the full player and the bottom player is calmer. The picture drifts and fades, then the bar arrives, instead of visibly shrinking.
- A paused video stays sharp and the right size through that switch.
- Closing from the bottom player is quicker, with a short fade.
- Fixed the title reading "Trimbox Beta" instead of the video's name after reopening it from the bottom player.
- The Beta tag is centered beside the Trimbox name.
- The taskbar icon is a little larger.

## 0.5.1-beta1 (2026-12-24)

- Opening and closing a video is smoother. The picture grows out of the bottom player or a card and shrinks back into it while the page fades, without the black flashes and jumps.
- New Trimbox icon.
- Smaller download, with libraries Trimbox never used left out.
- Less work during playback: hover previews are made only when you point at the timeline, and the Trim scan starts a little later.
- A still pointer on the timeline now shows its preview picture as soon as it is ready.

## 0.5.0-beta1 (2026-12-16)

- Public beta smoke test for updating from Trimbox 0.4.9 beta 1.
- The version bump lets you verify quiet download, install on exit, and the versioned What's new notice on the next launch.
- Fixed a misleading message that told users to restart when Automatic updates were already set to install on quit.

## 0.4.9-beta1 (2026-12-16)

- Trimbox checks for updates in the background on a fresh launch, respecting GitHub rate limits.
- Automatic updates download quietly and install when you quit, without restarting the app.
- Choose Automatic, Download only, Manual, or Off. Existing update preferences are preserved.
- The next launch shows the installed version and a What's new action for that release.

## 0.4.8-beta1 (2026-12-16)

- Move Trim handles and split clips while cut points are being checked. Saving waits for verified boundaries.
- Scrubbing follows the latest pointer position and restores editing controls after a drag.
- Frame-based arrow skips keep playing videos playing and paused videos paused.
- Social copies adjust resolution and frame rate up to 60 FPS to stay under 20 MB.

## 0.4.7-beta1 (2026-12-14)

- Trim hides the instruction tooltip and floating timestamps around the playhead and handles. Frame previews are still available.
- Compress opens and closes like the three-dot menu, with a tighter layout and a divider above the size estimate.

## 0.4.6-beta1 (2026-12-14)

- File Explorer playback shows the first picture sooner by deferring Home setup and shortening the opening fade.
- Refined the transitions for Trim, Compress, and the navigation pane.
- The Compress size bar follows the quality slider more closely.

## 0.4.5-beta1 (2026-12-13)

- Trim opens sooner when you press E right after loading a video. Cut points still snap to the same keyframes.
- If automatic updates are on, Trimbox checks each time you open it and periodically while it stays open. If GitHub pauses update checks, Trimbox shows when you can try again.
- The updater gives clearer messages for connection and download problems. If a cached download fails verification, Trimbox discards it so you can try a fresh download.

## 0.4.4-beta1 (2026-12-11)

- Updated the bundled FFmpeg and FFprobe to 9.1 for safer video handling, including a fix for a crash caused by malformed MP4 files (CVE-2026-107678).

## 0.4.3-beta1 (2026-12-09)

- A smoother, more noticeable video fade when opening from File Explorer. Playback still begins as soon as the picture is ready.

## 0.4.2-beta1 (2026-12-09)

- Videos opened from File Explorer reveal the first picture sooner. In-app transitions are unchanged.

## 0.4.1-beta1 (2026-12-09)

- Double-clicking a video in File Explorer opens the player directly without flashing the Home menu.

## 0.4.0-beta1 (2026-12-09)

- Videos open with a smoother transition, and Home shows recent videos sooner.
- Trim adds timeline zoom, an overview, a frame strip, and I/O shortcuts for setting cut points.
- Added a file Properties dialog and clearer release notes in the app.
- New files open in the existing Trimbox window. Closing during a save asks first.
- MP4 exports handle more audio and subtitle formats, and compression falls back to CPU encoding if NVIDIA encoding fails.

## 0.3.9-beta1 (2026-12-06)

- Trimbox briefly shows “New update available” the first time it finds that version in a session.
- The Updates card shows download and verification progress and explains when an unfinished trim or save blocks a restart.
- Restart installs the already verified update without showing a separate installer window.
- Opt-in crash reports no longer include raw error text that could contain a local file name.

## 0.2.3-beta2 - 2026-12-06

- Videos with embedded chapters now show small marks on the playback seek bar. Hover over a mark to see its chapter name.

## 0.2.3-beta1 - 2026-12-06

- Social compression saves a separate 30 FPS copy under 20 MB, from the whole video or just the parts you kept.
- The Compress panel keeps the current file size in view and resizes smoothly when switching between Quality and Social.
- Compression progress and other Trimbox pop-ups now use the same pointer-following edge light.

## 0.2.2-beta2 - 2026-12-05

- The last two cards in Settings (Automatic updates and Send crash reports) now slide in with the rest of the page.
- Settings opens more smoothly, and the cards fade in one after another.
- Settings cards now brighten softly under the mouse like the ones in Windows Settings, instead of lifting.

## 0.2.1-beta2 - 2026-12-06

- Fixed updates that downloaded but then said updates were unavailable. If a small update can't be used, the whole package is downloaded instead.
- The update area in Settings shows download progress, says clearly what went wrong, and tries again on its own after a failed check. Automatic update choices have plainer names.
- Trimbox now shows up in Windows' Open with list and in Default apps. It repairs its file-type entries itself when it starts.
- Removed the About card and the Open logs folder button. Trimbox no longer keeps log files on your PC, and deletes the old ones.

## 0.2.1-beta1 - 2026-12-06

- Choose how far the Left and Right arrows skip: 5 seconds as before, or 1, 3, 5 or any number of frames (1 to 60). Set it with a slider or a number box in Settings > Playback, or from the player's More menu under Arrow key step. Both stay in sync.
- The one-frame-back key now uses the video's real frame rate.

## 0.2.0-beta1 - 2026-12-05

- The app is now called Trimbox. Settings and logs move to the new folder automatically.
- Save cut and compress in one step from the Save button.
- Save a video or its audio from a link: paste it on Home, or Open → From a link. Saves MP4 or MP3 to Downloads.
- Smoother left menu, Compress panel and save progress. The card edge light no longer glitches.
- Video cards show the length on the picture.
- Notices sit just above whatever is at the bottom of the window and move smoothly when it changes.
- Sharper taskbar icon.
- Optional crash reports, off unless you turn them on. See PRIVACY.md.
- Updates download in the background and install when you close the app. Later updates download only what changed.

## 0.1.0-beta.4 - 2026-11-27

- Open Videos to browse folders, add more library locations, or switch to All videos.
- Smoothed sidebar expansion and removed hover effects on navigation buttons. The buttons move briefly when pressed.
- Added guidance for choosing the Windows default video and music player.
- Added verified background updates with a choice of restarting now or installing when the app closes.
- Packaged the VLC cache for faster first playback and moved preview work behind playback.

## 0.1.0-beta - 2026-11-25

- Added Home, folder cards for video and music libraries, and search across both libraries.
- Added a mini-player, Windows media controls, volume by mouse wheel, and optional video previews on hover.
- Matched the edge and entrance effects across Settings, navigation, and library pages. Playback icons brighten on hover, and Compress uses the same popup styling as More.
- Fixed Trim handles stopping at the first or last keyframe when dragged to a file endpoint. Cuts inside the clip still snap to keyframes.
- Saving now makes a copy by default and checks Recycle Bin availability before replacing an original.

## 0.0.1 - 2026-11-13

First version.

- Player window in the style of Screenbox: video, title and control overlays that fade, seek bar with hover time, volume, audio and subtitle menu, speed and aspect menus, full screen, drag and drop, shortcuts.
- Cut editor: split at keyframes, keep or remove pieces, join, undo and redo, drag a cut point, preview that skips removed pieces, lossless save.
- Compress panel: HEVC with a quality slider and a size estimate, NVIDIA hardware encoder with a processor fallback.
- Saving checks the new file, sends the original to the Recycle Bin and offers Undo.
- Not included yet: app icon, installer, file-type registration, timeline zoom, playlist and library.
