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
- Capture and browse screenshots.
- Show an overlay with game controls, a stopwatch, session and memory details, CPU/GPU usage, display refresh rate, and volume controls. Choose its corner, size, opacity, and visible metrics.
- Record the Geometry Dash window or primary display, optionally including system audio and a microphone. Pause and resume without including the paused interval. Recording hotkeys are `Ctrl+Shift+R` (start/stop) and `Ctrl+Shift+P` (pause/resume).

The overlay's FPS value is the Windows display/compositor rate, not a direct measurement of Geometry Dash's internal frame rate. Texture packs require Geode's Texture Loader mod. DashDeck manages local files and does not modify game files directly for texture packs.

## Requirements

- Windows 10 or later, x64
- The WebView2 Runtime for the embedded SayoDevice configurator
- FFmpeg on `PATH` for screen recording (optional)

The Windows release is a self-contained, single-file executable; it does not need an adjacent support folder. Native WPF components are extracted to a temporary per-user folder at launch. WebView2 is only needed when opening the SayoDevice page.

Download the latest Windows executable from [GitHub Releases](https://github.com/GrahamL45/DashDeck/releases).

## Build

Requires the .NET 8 SDK and Windows Desktop targeting pack.

```powershell
dotnet publish .\DashDeck.csproj -c Release
```

The single executable is in `bin\Release\net8.0-windows\win-x64\publish\DashDeck.exe`.
