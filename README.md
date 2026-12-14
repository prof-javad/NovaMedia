<p align="center">
  <img src="assets/brand/logo/nova-mark.png" width="96" alt="Nova Media logo" />
</p>

<h1 align="center">Nova Media</h1>

<p align="center"><strong>Your media, brilliantly organized — with Neon Aurora, offline voice control, and a libmpv engine.</strong><br/>
A modern desktop media library and video player for Windows. Point it at your folders, browse a rich poster wall with metadata, subtitles, and ratings, and control everything by mouse, D-Pad/keyboard, or offline voice commands.</p>

<p align="center">
  <a href="https://github.com/prof-javad/NovaMedia/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/prof-javad/NovaMedia?display_name=tag&sort=semver&color=22D3EE"></a>
  <a href="LICENSE"><img alt="Licence: GPL-3.0-or-later" src="https://img.shields.io/badge/licence-GPL--3.0--or--later-blue"></a>
  <img alt="Windows 10 1809 or newer, x64" src="https://img.shields.io/badge/Windows-10%201809%2B%20x64-0078D4">
  <img alt=".NET 10 Self-Contained" src="https://img.shields.io/badge/.NET-10%20Self--Contained-512BD4">
  <img alt="100% Offline Voice Control" src="https://img.shields.io/badge/Voice-100%25%20Offline%20(Vosk)-A855F7">
</p>

<p align="center"><img src="docs/images/home-hero.png" alt="Nova Media Home screen in Neon Aurora theme" /></p>

## Why Nova Media

Most media apps are either a bare video window or a heavy background server. **Nova Media** is a fast, native Windows desktop app that gives you both: a streaming-style poster library for your local files and a high-performance `libmpv` player that plays virtually anything.

- **Reads your folders, touches nothing.** Scans local folders and network shares (NAS), identifies films and series, and fetches posters, backdrops, logos, summaries, cast, ratings, and episode stills. Your media files are never moved, renamed, or uploaded.
- **Built on `libmpv`.** Hardware decoding (zero-copy D3D11), HDR-to-SDR tone mapping, bit-perfect WASAPI audio, and smooth playback on modest hardware.
- **Neon Aurora & 3 more themes.** Switch between **Neon Aurora**, **Dark**, **Light**, or **Match Windows**, plus nine accent colours and translucent acrylic chrome.
- **100% Offline Voice Control (`Nova ...`).** Control playback or trigger app-wide actions from anywhere in Windows using bundled offline speech recognition — zero cloud, zero audio ever leaves your PC.
- **Full Keyboard & D-Pad Navigation.** Built for 10-foot / couch use: navigate from the top navigation bar across shelves, details, settings, and dialogs using only Arrow keys, Enter, and Esc, with automatic cursor hiding.
- **Private by default.** No accounts, no telemetry, no tracking. Metadata and subtitle services (TMDB, OMDb, OpenSubtitles, Subsource, Trakt) are completely optional and use your own keys.

---

## What's New & Signature Features

### 1. Offline Voice Control (`Nova ...`)

<p align="center"><img src="docs/images/voice-control.jpg" alt="Nova Media 100% offline voice control commands" /></p>

Powered by **Vosk + NAudio**, Nova Media's voice engine stays completely off (zero RAM, zero microphone access) until you enable it in **Quick Setup** or **Settings → Voice**.

- **Two listening modes:** **Push-to-Talk** (hold a global hotkey, default `V`) or **Open** (continuous listening with an RMS energy gate so room silence doesn't wake the recognizer).
- **Player Control (Built-in & External):** Say `Nova Play`, `Nova Pause`, `Nova Stop`, `Nova Mute`, `Nova Fullscreen`, `Nova Back`, `Nova Skip Forward/Back`, `Nova Volume Up/Down`, `Nova Next/Previous`, `Nova Subtitle`, or `Nova Audio`. Presets automatically adapt hotkeys for **Nova Media**, **VLC**, **MPC-HC**, **MPC-BE**, **PotPlayer**, **mpv**, and **mpv.net**.
- **Global App Control (works from any app with Toast feedback):**
  - `Nova Find Subtitles` · `Nova Rescan`
  - `Nova App Fullscreen` · `Nova Exit Fullscreen`
  - `Nova Continue Watching` *(launches your latest in-progress title immediately)*
  - `Nova Light` · `Nova Dark` · `Nova Neon`
  - `Nova Go Home` · `Nova Open Movies` · `Nova Open Shows` · `Nova Open Settings`
  - `Nova Show App` · `Nova Minimize` · `Nova Play Random` · `Nova Stop Playback`

### 2. 5-Step Quick Setup Wizard

<p align="center"><img src="docs/images/quick-setup.jpg" alt="Nova Media 5-step Quick Setup wizard" /></p>

Accessible anytime from **Quick Setup** in the top bar's menu (runs non-modally so you can still minimize or use the main window):

1. **Library:** Point Nova Media at your local or NAS media folders.
2. **Player:** Choose the built-in player or an external player — Nova Media **auto-detects** installed players (via App Paths, Program Files, `PATH`, and Uninstall registry) and lets you **Browse** for an `.exe` right inside the wizard.
3. **Voice:** Toggle offline voice control, select your microphone, pick Push-to-Talk or Open mode, and preview your active commands.
4. **Keys & Subtitles:** Add optional free keys for TMDB, OMDb, **OpenSubtitles**, and **Subsource**, choose your preferred subtitle source and download languages, and test each key inline.
5. **Theme:** Pick **Dark**, **Light**, **Neon Aurora**, or **Match Windows** with live preview.

---

## Screenshots

| | |
|---|---|
| ![Home](docs/images/home.png) | ![Movies](docs/images/movies.png) |
| **Home.** Continue watching, recently added, genres, and custom shelves. | **Library.** Posters, unwatched markers, sorting, and filtering. |
| ![Show details](docs/images/details.png) | ![Player](docs/images/player.png) |
| **Details.** Title logos, resume progress, episodes, cast, and ratings. | **Player.** `libmpv` with Modern, VLC, Classic, and Floating bars. |

---

## Features

**Library & Discovery**
- Scans local folders and network shares; separates movies and TV shows automatically.
- Rich artwork, summaries, genres, cast/crew, and episode stills from [TMDB](https://www.themoviedb.org/); IMDb & Rotten Tomatoes scores via [OMDb](https://www.omdbapi.com/).
- Continue watching, recently added, unwatched, top rated, genres, favourites, custom **Collections**, **Box sets**, and rule-based **Smart playlists**.
- Version picker for multiple copies (e.g. 1080p & 4K), Extras/Trailers grouping, per-folder PIN lock, **Metadata language** selector, and optional two-way [Trakt](https://trakt.tv/) sync.

**Player & Subtitles**
- `libmpv` playback with D3D11 hardware decoding, HDR tone mapping, WASAPI exclusive audio, equaliser, compressor, spatial sound, and optional `mpv.conf` support.
- **Skip intro, recap & credits** (from chapter markers or per-season user marks) and **Up Next** countdown.
- **Multi-provider Subtitles:** Embedded tracks, local sidecar files, [OpenSubtitles](https://www.opensubtitles.com/), and **Subsource**, with selectable languages and per-video size/position/delay memory.
- **Smart External Player Fallback:** Play in **VLC**, **PotPlayer**, **MPC-HC/BE**, **mpv**, **mpv.net**, or any custom `.exe` (with resume & subtitle handoff). If a chosen external player isn't found at playback time, Nova Media offers to locate its `.exe` or immediately play with the built-in engine.
- Seek-bar preview thumbnails, mouse-wheel scrubbing, A-B loop, frame step, snapshots, recording, sleep timer, and miniplayer.

**Windows Integration**
- Standard Windows installer (`NovaMedia-<version>-win-x64-setup.exe`) with selectable install directory (defaults to `%LOCALAPPDATA%\Programs\Nova Media` or `Program Files\Nova Media`), Start Menu & optional Desktop shortcuts, and Windows "Open with" file associations.
- Portable build (`NovaMedia-<version>-win-x64-portable.zip`) extracted cleanly inside a `Nova Media\` folder, storing all data in `data\` beside `NovaMedia.exe`.
- Single-instance forwarding, taskbar progress & jump list, system media keys, tray icon, start with Windows, auto-hide taskbar reveal in fullscreen, and in-app GitHub release update checker.

---

## Install

1. Download **`NovaMedia-<version>-win-x64-setup.exe`** (installer) or **`NovaMedia-<version>-win-x64-portable.zip`** (portable) from the [latest release](https://github.com/prof-javad/NovaMedia/releases/latest).
2. Run the installer (or unzip the portable archive anywhere — it extracts cleanly into a `Nova Media` folder).
3. Launch **Nova Media** and follow **Quick Setup**.

**Requirements:** Windows 10 (version 1809 or newer, 64-bit). **No separate .NET installation is required** — the `.NET 10` runtime, `libmpv`, and offline Vosk voice model are all bundled.

> **Note on SmartScreen:** Releases are currently unsigned, so Windows SmartScreen may show a warning on first launch (*More info* → *Run anyway*). You can verify your download against `SHA256SUMS.txt` on the release page.

### Optional API Keys (Artwork, Ratings & Subtitles)

Nova Media plays local files out of the box with zero keys. To fetch artwork, ratings, or online subtitles, add free keys in **Quick Setup** or **Settings → Accounts**:

| Service | Used for | Where to get a key |
|---|---|---|
| TMDB | Posters, backdrops, summaries, cast | <https://www.themoviedb.org/settings/api> |
| OMDb | IMDb & Rotten Tomatoes scores (optional) | <https://www.omdbapi.com/apikey.aspx> |
| OpenSubtitles | Online subtitle search (optional) | <https://www.opensubtitles.com/consumers> |
| Subsource | Online subtitle search (optional) | <https://subsource.net/> |
| Trakt | Two-way watched sync (optional) | <https://trakt.tv/oauth/applications> |

Keys stay in `config.json` on your PC and are only sent to their respective service.

---

## Build from Source

To build and run from source, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows, `libmpv-2.dll` (x64), and optionally a Vosk English model (for offline voice commands):

```powershell
git clone https://github.com/prof-javad/NovaMedia.git
cd NovaMedia

# Place libmpv-2.dll in third_party\libmpv\
# (Optional for voice control) Place extracted vosk-model-small-en-us-0.15 in third_party\vosk-model\
dotnet build Lumina.sln -c Release
dotnet run --project src/Lumina -c Release
```

Run tests:

```powershell
dotnet test tests\Lumina.Tests -c Release
```

Build the Windows installer & portable zip (requires [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -NoKeys
```

---

## Documentation

| | |
|---|---|
| [Getting started](docs/getting-started.md) | Install, first run, adding folders, keys |
| [User guide](docs/user-guide.md) | The library, details pages, the player, subtitles, touch |
| [Keyboard and mouse shortcuts](docs/shortcuts.md) | Default shortcuts and rebinding |
| [Settings reference](docs/settings.md) | Settings pages and options |
| [Troubleshooting](docs/troubleshooting.md) | Stutter, blocked services, missing posters, SmartScreen |
| [Architecture](docs/architecture.md) | Project layout and architecture |
| [Development](docs/development.md) | Building, testing, and packaging |
| [Changelog](CHANGELOG.md) · [Roadmap](ROADMAP.md) | Release history and upcoming work |
| [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md) | Community guidelines |

---

## Privacy

Nova Media contains **no accounts, no telemetry, and no crash reporting**. Network requests are made only when you configure or trigger them (TMDB, OMDb, OpenSubtitles, Subsource, Trakt, or the optional daily GitHub release check in **Settings → Advanced**).

## Credits & Licences

Nova Media is free and open-source software licensed under the **GNU General Public License v3.0 or later** ([LICENSE](LICENSE)), built on the Lumina codebase and powered by:
- [mpv / libmpv](https://mpv.io/) & [FFmpeg](https://ffmpeg.org/)
- [Vosk](https://alphacephei.com/vosk/) & [NAudio](https://github.com/naudio/NAudio)
- [WPF-UI](https://github.com/lepoco/wpfui)
- [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/)
- [Inno Setup](https://jrsoftware.org/isinfo.php)

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for full licence details.

*This product uses the TMDB API but is not endorsed or certified by TMDB. Movie/TV metadata and images are provided by [TMDB](https://www.themoviedb.org/); ratings by [OMDb](https://www.omdbapi.com/). All third-party product names and marks belong to their respective owners.*
