<div align="center">

<img src="src/Capslight/Assets/Capslight.png" width="128" alt="Capslight">

# Capslight

**A Dynamic Island–style "island" at the top of your Windows screen.**<br>
Music, notifications, timers and a file shelf. Everything moves on springs.

[Русский](README.md) · [English](README.en.md)

[![Release](https://img.shields.io/github/v/release/wasssly/Capslight?display_name=tag&sort=semver&label=release&color=6C63FF)](https://github.com/wasssly/Capslight/releases)
[![CI](https://github.com/wasssly/Capslight/actions/workflows/build.yml/badge.svg)](https://github.com/wasssly/Capslight/actions/workflows/build.yml)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows11&logoColor=white)](https://github.com/wasssly/Capslight)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-2EA44F)](LICENSE)

[**Download**](https://github.com/wasssly/Capslight/releases) · [Features](#highlights) · [Controls](#controls) · [Build](#build-from-source)

</div>

<br>

> Capslight is not affiliated with Apple. Dynamic Island is a trademark of Apple Inc.

## Highlights

<table>
  <tr>
    <td valign="top" width="33%"><b>Music</b><br>Any player with media keys: cover, live spectrum from the real audio output, synced lyrics, seeking. Local players (foobar2000, AIMP, VLC and others) too.</td>
    <td valign="top" width="33%"><b>Notifications</b><br>Telegram, Discord, mail and other apps: messages, calls, mentions. Charging, network, VPN, finished downloads, alarms and calendar reminders.</td>
    <td valign="top" width="33%"><b>Time</b><br>Several named timers with presets, stopwatch, pomodoro and alarms, with soft finish melodies. The timer pops out into a "bubble" next to the island while music plays.</td>
  </tr>
  <tr>
    <td valign="top" width="33%"><b>Home panel</b><br>Clock, quick actions, system state (CPU, memory, disk, network), a window list, alarms and notification history.</td>
    <td valign="top" width="33%"><b>Clipboard and shelf</b><br>Clipboard history (text, files, images) and a shelf: drop a file on the island and it stays there for a day.</td>
    <td valign="top" width="33%"><b>Privacy</b><br>
      Lyrics lookup sends the track title and artist to lrclib.net, then to Deezer, Kugou and LRCMUX if needed.
      You can disable the extra sources and automatic GitHub update checks in settings.
      Release note translation is off by default. If enabled under Language and data, opening notes in English sends only uncached public entries to Google Translate (translate.googleapis.com), which also sees your IP address. Translations are stored locally.
      Screen recording downloads ffmpeg from gyan.dev only with your consent.
      The clipboard lives until exit by default, nothing is written to disk.
    </td>
  </tr>
</table>

The detailed documentation is in Russian: [docs/](docs/FEATURES.md).

## Install

Windows 10 (19041+) or 11. Download `Capslight-v<version>-win-x64.zip` from [Releases](https://github.com/wasssly/Capslight/releases), unpack it to a permanent folder and run `Capslight.exe` (no installer and no .NET needed, everything is inside). Autostart is in settings.

To let the island read the Windows notification center there is a one-time setup, see [docs/NOTIFICATIONS.md](docs/NOTIFICATIONS.md). Telegram and Discord do not need it.

## Controls

| Action | What happens |
|---|---|
| Click the island | expand or collapse |
| Click the "bubble" next to the island | open its module (for example the timer while music plays) |
| Swipe left / right over the island | previous / next track |
| Swipe up over the expanded island | collapse |
| Mouse wheel over the island | volume; timer minutes while picking them |
| Shift + wheel over the island | screen brightness (laptop and external monitors) |
| Ctrl + wheel over the island | switch the music source |
| Click the timer digits | type the time on the keyboard, Enter starts |
| Right click | island menu: timer, autostart, settings, restart, exit |
| Tray icon | click expands the island; right click: hide island, settings, autostart, exit |
| Drag a file onto the island | add it to the shelf |
| Hover the island | it "inflates", and "squeezes" on press |

## Settings

Right-click the island, "Settings" (there is a search box at the top). Everything applies instantly without a restart: modules, language, island background (black, white, wallpaper or album art colour), icon style (Duotone, Outline, Bold, Fill, Thin), reduce motion, monitor, size and position, what the idle island shows, which notifications you want. Values live in `%APPDATA%\Capslight\settings.json` (Settings, System can save and load a copy), the log in `%LOCALAPPDATA%\Capslight\Logs` (a button in settings opens the folder).

## Build from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet run --project src/Capslight             # run
dotnet run --project src/Capslight -- --demo   # demo: the island walks through every state by itself
dotnet publish src/Capslight -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

A tag like `v1.0.0` (or `v1.0.0-beta.1` for a beta) triggers GitHub Actions: build, identity package, and a release with `Capslight-v<version>-win-x64.zip` and a standalone `Capslight.exe`; release notes come from [changelog.json](changelog.json).

## Credits and licenses

Capslight is MIT-licensed, see [LICENSE](LICENSE). Third-party components (Phosphor icons, the Inter font, NAudio and others) are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

UI and feature ideas were inspired by the open projects [mihailkotovski/DynamicIsland](https://github.com/mihailkotovski/DynamicIsland), [jackson-storm/dynamicnotch](https://github.com/jackson-storm/dynamicnotch), [Lakr233/NotchDrop](https://github.com/Lakr233/NotchDrop), [TheBoredTeam/boring.notch](https://github.com/TheBoredTeam/boring.notch), [lo-cafe/nootch-oc](https://github.com/lo-cafe/nootch-oc) and [jordibruin/Dynamic-Islands](https://github.com/jordibruin/Dynamic-Islands). No code was copied from them. The equalizer and the icon set come from [Lumisense](https://github.com/wasssly/Lumisense).
