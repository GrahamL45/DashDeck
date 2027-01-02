# DashDeck

DashDeck is a Windows control center for Geometry Dash and Geode. It brings game setup, mods, texture packs, screenshots, recording, and a customizable in-game overlay into one desktop app.

## Features

- Detect and configure Geometry Dash, Geode, mods, texture-pack, screenshot, and recording folders.
- Launch the official Geode installer or uninstaller and manage `.geode` mod packages.
- Create, import, export, and switch between mod profiles.
- Browse the Geode mod catalog and check installed mods for updates.
- Search the Soluble Texture Packs catalog or install a pack from a direct HTTPS ZIP link. Organize enabled and disabled packs and create pack backups.
- Back up and restore DashDeck settings, mod profiles, and active/disabled texture packs.
- Use the SayoDevice web configurator inside DashDeck.
- Listen with YouTube Music’s official web player inside DashDeck, with persistent sign-in, back/forward navigation, and a browser fallback.
- Capture and browse screenshots.
- Review recordings in a dedicated library: search and sort MP4s, play or reveal them, export multiple files, and send selected captures to the Recycle Bin.
- Monitor Geometry Dash process CPU, GPU, memory, session duration, and recent utilization history. Display refresh and frame time are Windows compositor metrics, not the game's internal FPS.
- Keep a local game-session journal with playtime summaries, duration sorting, search, CSV export, and history clearing.
- Track Geometry Dash practice levels with IDs, difficulty, notes, best progress, attempts, completion state, search, filters, sorting, and CSV export.
- Review local playtime trends with 7-day, 30-day, and all-time summaries, previous-period comparison, a 14-day chart, practice progress, and CSV export.
- Use a customizable focus/break timer with presets, pause/resume, automatic cycles, break skipping, and locally saved duration and completed-round settings.
- Show an overlay with game controls, a stopwatch, session and memory details, CPU/GPU usage, display refresh rate, and volume controls. Choose its corner, size, opacity, and visible metrics.
- Record the Geometry Dash window or primary display, optionally including system audio and a microphone. Pause and resume without including the paused interval. Recording hotkeys are `Ctrl+Shift+R` (start/stop) and `Ctrl+Shift+P` (pause/resume).
- Navigate with `Ctrl+1`–`Ctrl+8`, `Ctrl+9` for Performance, `Ctrl+0` for Recordings, `Ctrl+Shift+J` for Game Sessions, `Ctrl+Shift+L` for Practice Tracker, `Ctrl+Shift+M` for YouTube Music, and `Ctrl+,` for Settings.

The overlay's FPS value is the Windows display/compositor rate, not a direct measurement of Geometry Dash's internal frame rate. Texture packs require Geode's Texture Loader mod. DashDeck manages local files and does not modify game files directly for texture packs.

## Requirements

- Windows 10 or later, x64
- The WebView2 Runtime for the embedded SayoDevice configurator and YouTube Music player
- FFmpeg on `PATH` for screen recording (optional)

The Windows release is a self-contained, single-file executable; it does not need an adjacent support folder. Native WPF components are extracted to a temporary per-user folder at launch. WebView2 is only needed when opening the SayoDevice or YouTube Music page.

Download the latest Windows executable from [GitHub Releases](https://github.com/GrahamL45/DashDeck/releases).

## Build

Requires the .NET 8 SDK and Windows Desktop targeting pack.

```powershell
dotnet publish .\DashDeck.csproj -c Release
```

The single executable is in `bin\Release\net8.0-windows\win-x64\publish\DashDeck.exe`.
