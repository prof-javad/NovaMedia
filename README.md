<p align="center">
  <img src="assets/brand/logo/nova-mark.png" width="92" alt="Nova Media logo" />
</p>

<h1 align="center">Nova Media</h1>

<p align="center">
  <strong>A fast, Netflix-style media center for Windows — powered by <code>libmpv</code>, with zero server setup and 100% offline voice control.</strong>
</p>

<p align="center">
  <strong>English</strong> · <a href="README.fa.md">فارسی</a>
</p>

<p align="center">
  <a href="https://github.com/prof-javad/NovaMedia/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/prof-javad/NovaMedia?display_name=tag&sort=semver&color=22D3EE"></a>
  <a href="LICENSE"><img alt="Licence: GPL-3.0-or-later" src="https://img.shields.io/badge/licence-GPL--3.0--or--later-blue"></a>
  <img alt="Windows 10/11 x64" src="https://img.shields.io/badge/Windows-10%201809%2B%20x64-0078D4">
  <img alt=".NET 10 Self-Contained" src="https://img.shields.io/badge/.NET-10%20Self--Contained-512BD4">
  <img alt="100% Offline Voice Control" src="https://img.shields.io/badge/Voice-100%25%20Offline%20(Vosk)-A855F7">
</p>

<p align="center">
  <img src="docs/images/home-hero.jpg" alt="Nova Media Home screen featuring hero banner and movie library" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/prof-javad/NovaMedia/releases/latest"><strong>⬇ Download Latest Release</strong></a>
  &nbsp;·&nbsp;
  <a href="#nova-media-vs-alternatives">Compare</a>
  &nbsp;·&nbsp;
  <a href="#features">Features</a>
  &nbsp;·&nbsp;
  <a href="#build-from-source">Build from Source</a>
  &nbsp;·&nbsp;
  <a href="CHANGELOG.md">Changelog</a>
</p>

---

## Why Nova Media?

Most media apps force a choice: a bare video player with no library, or a heavy background server you have to configure and maintain. **Nova Media** is a native Windows desktop app that gives you a rich streaming-style poster wall for your local files and network shares — with a high-performance `libmpv` player built right in.

- **No server, no accounts, no telemetry.** Install, point it at your folders, and start watching.
- **Your files stay untouched.** Nova Media never moves, renames, or uploads your media.
- **Built for both desk and couch.** Seamless mouse, keyboard, D-Pad, and air-mouse navigation with automatic cursor hiding.
- **Private by default.** Metadata and subtitle keys (TMDB, OMDb, OpenSubtitles, Subsource, Trakt) are optional and stay locally in your `config.json`.

---

## Nova Media vs Alternatives

Every app below is great at what it was designed for. Here is an honest look at how **Nova Media** compares for **local Windows desktop & couch playback**:

| Feature | **Nova Media** | Jellyfin | Plex | Kodi |
|---|:---:|:---:|:---:|:---:|
| **No background server required** | ✅ | ❌ | ❌ | ✅ |
| **100% offline voice control (built-in)** | ✅ | ❌ | ❌ | ❌ |
| **Fullscreen online trailers (1-click / voice)** | ✅ | ➖ | ➖ | ➖ |
| **Startup intro videos (built-in + custom + preview)** | ✅ | ➖ | ➖ | ➖ |
| **Built-in `libmpv` engine (D3D11, HDR tone mapping)** | ✅ | ➖ | ➖ | ➖ |
| **Zero-account, private by default** | ✅ | ✅ | ❌ | ✅ |
| **D-Pad / couch / air-mouse friendly UI** | ✅ | ➖ | ➖ | ✅ |
| **Built-in subtitle downloader (OpenSubtitles & Subsource)** | ✅ | ➖ | ➖ | ➖ |
| **Fast native Windows installer & portable zip** | ✅ | ➖ | ➖ | ✅ |
| **Remote streaming to phones / smart TVs** | ❌ | ✅ | ✅ | ➖ |

*Legend: `✅` Built-in out of the box · `➖` Requires plugins, add-ons, paid tier, or extra setup · `❌` Not designed for / not supported*

---

## Features

### 1. Cinematic Home & Poster Library

Browse movies, TV shows, collections, box sets, unwatched titles, and smart playlists in a clean, fast top-bar layout with customizable Home rows, poster sizing, ratings (TMDB, IMDb, Rotten Tomatoes), and instant search.

<p align="center">
  <img src="docs/images/movies.jpg" alt="Nova Media Movies library poster wall" width="100%" />
</p>

### 2. Rich Details Pages & Fullscreen Trailers

Every movie and series gets a full backdrop, logo, summary, ratings, cast & crew pages, episode thumbnails, multi-version picker (e.g. 1080p vs 4K), and direct actions:

- **Watch Trailer** — right-click any poster, open the 3-dot menu on a Details page, or say **`Show Trailer`** to stream trailers fullscreen online with keyboard controls and instant return to your exact position.
- **Find subtitles** directly from the context menu or 3-dot menu (**OpenSubtitles** & **Subsource**).
- **Delete from disk** (with a confirmation dialog that defaults to **No** to prevent accidental deletion).
- **Edit details** to override title, year, summary, genres, poster, or backdrop.

<p align="center">
  <img src="docs/images/details.jpg" alt="Nova Media Movie Details page showing Rogue One" width="100%" />
</p>

### 3. 100% Offline Voice Control (`Nova ...`)

Powered by **Vosk + NAudio**, speech recognition runs **100% offline** on your PC — zero cloud, zero audio ever leaves your computer. It stays completely off until you enable it in **Quick Setup** or **Settings → Voice**.

- **Two listening modes:** **Push to talk** (hold a global hotkey) or **Always listening** (continuous listening with pre-roll buffering).
- **Manual microphone tuning:** adjust **Microphone sensitivity** directly and use the live **Listen** toggle to hear your mic while calibrating.
- **Works with built-in and external players:** presets adapt automatically for **Nova Media**, **VLC**, **MPC-HC**, **MPC-BE**, **PotPlayer**, **mpv**, and **mpv.net**.
- **Global App Control** (with top-left unified Toast feedback): `Nova Play` / `Pause` / `Stop` / `Mute` / `Fullscreen`, `Show Trailer`, `Find Subtitles`, `Rescan`, `Continue Watching`, `Light` / `Dark` / `Neon`, `Go Home`, `Open Movies`, `Open Shows`, `Open Settings`, and more.

<p align="center">
  <img src="docs/images/voice-settings.jpg" alt="Nova Media Offline voice commands settings page" width="100%" />
</p>

### 4. Startup Intro Videos & Customization

Open Nova Media with a short console-style startup intro while your library finishes loading smoothly in the background (powered by `libmpv` with zero Windows Media Player dependency):

- **Multiple built-in intros:** **Wednesday** *(default)*, **Star Wars**, and **The Witcher**.
- **Add your own intro:** upload any `.mp4`, `.webm`, `.mkv`, `.mov`, `.m4v`, or `.avi` and **Preview** it right inside **Settings → Interface** without restarting.
- **Instant skip:** click or press any key to fade straight into Home — with full protection against accidental click-through or key repeats.
- **Themes & accents:** **Neon Aurora**, **Dark**, **Light**, and **Match Windows**, plus 10 selectable accent colors (including **Neon** on every theme).
- **Fast Windows startup:** uses Task Scheduler for immediate launch on sign-in and clean relaunch after in-app updates.

<p align="center">
  <img src="docs/images/intro-settings.jpg" alt="Nova Media Interface settings showing Intro video selector and controller styles" width="100%" />
</p>

### 5. High-Performance `libmpv` Video Player

- Zero-copy **D3D11 hardware decoding**, **HDR-to-SDR tone mapping**, and smooth `audio`-synced playback tuned for low-overhead GPUs.
- **4 controller styles:** **Modern**, **VLC**, **Classic bar**, and **Floating pill**.
- **Seek-bar thumbnail previews**, **Skip intro / recap / credits**, **Up Next** auto-play, bookmarks, audio equalizer/night mode, and automatic fuzzy subtitle loading.
- **Smart external player detection** (auto-detects VLC, PotPlayer, MPC-HC/BE, mpv, mpv.net, or browse for any `.exe`).

<p align="center">
  <img src="docs/images/player.png" alt="Nova Media built-in libmpv video player" width="100%" />
</p>

---

## Installation

Download the latest release from [GitHub Releases](https://github.com/prof-javad/NovaMedia/releases/latest):

1. **Windows Installer (recommended):** `NovaMedia-*-win-x64-setup.exe`
   - Installs per-user (no admin rights required) with in-app update checking and automatic relaunch.
2. **Portable ZIP:** `NovaMedia-*-win-x64-portable.zip`
   - Extract anywhere and run `NovaMedia.exe`. Add an empty `portable.txt` beside it to store settings, database, and logs in a local `data\` folder.

Each release publishes `SHA256SUMS.txt` so you can verify your download.

---

## Optional API Keys

Nova Media works out of the box with local files. To fetch rich artwork, ratings, and subtitles, add your own free keys in **Quick Setup** or **Settings → Accounts**:

| Service | Purpose |
|---|---|
| [TMDB](https://www.themoviedb.org/settings/api) | Posters, backdrops, logos, summaries, cast, ratings, box sets & trailers |
| [OMDb](https://www.omdbapi.com/apikey.aspx) | IMDb and Rotten Tomatoes scores |
| [OpenSubtitles](https://www.opensubtitles.com/en/consumers) | Automatic & manual subtitle search/download |
| [Subsource](https://subsource.net/) | Alternative subtitle provider |
| [Trakt](https://trakt.tv/oauth/applications) | Optional watch-history & progress sync |

---

## Build from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows, `libmpv-2.dll` (x64), and optionally the Vosk English model for offline voice control:

```powershell
git clone https://github.com/prof-javad/NovaMedia.git
cd NovaMedia

# Place libmpv-2.dll in third_party\libmpv\
# (Optional) Extract vosk-model-small-en-us-0.15 into third_party\vosk-model\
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

| Guide | Description |
|---|---|
| [Getting started](docs/getting-started.md) | Install, first run, adding folders, keys |
| [User guide](docs/user-guide.md) | Library, details, player, subtitles, touch |
| [Keyboard & mouse shortcuts](docs/shortcuts.md) | Default shortcuts and custom rebinding |
| [Settings reference](docs/settings.md) | All settings categories and options |
| [Troubleshooting](docs/troubleshooting.md) | Stutter, blocked services, SmartScreen, artwork |
| [Architecture](docs/architecture.md) · [Development](docs/development.md) | Project layout, building, testing & packaging |
| [Changelog](CHANGELOG.md) · [Roadmap](ROADMAP.md) | Version history and current status |
| [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md) | Community guidelines |

---

## Special Thanks

A heartfelt thank you to the creators and open-source projects that made Nova Media possible:

- **[Lumina](https://github.com/shiftedx/lumina)** by `shiftedx` — the original project that Nova Media was forked from and built upon.
- **[subsourceCLI](https://github.com/saeedrss/subsourceCLI)** by `saeedrss` — for inspiring and powering the automatic Persian subtitle download workflow.

## Privacy & Licences

- **Privacy:** Nova Media has **no accounts, no telemetry, and no tracking**. Network traffic occurs only when you configure or trigger metadata, subtitles, trailers, Trakt sync, or update checks.
- **Licence:** Free and open-source software under the **GNU General Public License v3.0 or later** ([LICENSE](LICENSE)), built on the Lumina codebase.
- **Powered by:** [mpv / libmpv](https://mpv.io/) · [FFmpeg](https://ffmpeg.org/) · [Vosk](https://alphacephei.com/vosk/) · [NAudio](https://github.com/naudio/NAudio) · [WPF-UI](https://github.com/lepoco/wpfui) · [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) · [Inno Setup](https://jrsoftware.org/isinfo.php)

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for full licence details.

*This product uses the TMDB API but is not endorsed or certified by TMDB. Movie/TV metadata and images are provided by [TMDB](https://www.themoviedb.org/); ratings by [OMDb](https://www.omdbapi.com/). All third-party names, logos, and media belong to their respective owners.*
