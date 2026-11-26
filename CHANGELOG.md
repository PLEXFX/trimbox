# Changelog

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
