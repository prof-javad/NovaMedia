# Roadmap

Where **Nova Media** is heading, release by release. Dates are targets, not promises, and priorities may evolve based on [issues](https://github.com/prof-javad/NovaMedia/issues) and community feedback. Finished work is tracked in the [CHANGELOG](CHANGELOG.md).

| Version | Theme | Highlights | Target |
|---|---|---|---|
| **0.1.1 – 0.4** | Lumina Foundation | Core library scanner, TMDB/OMDb metadata, OpenSubtitles, `libmpv` player, skip intro/recap/credits, Up Next, collections, box sets, smart playlists, multi-version picker, Trakt sync, metadata language | Released Nov – Dec 2026 |
| **1.0.0** | **Nova Media Launch** | Full rebrand to **Nova Media** (`NovaMedia.exe`, `win-x64` installer & portable zip); **Neon Aurora** theme; **100% Offline Voice Control (`Nova ...`)** with Vosk + NAudio (Push-to-Talk & Open modes, player hotkeys & global app commands with Toast feedback); **5-step Quick Setup** wizard; **Subsource** subtitle provider & language selection; smart external player auto-detection & fallback dialog; full **Keyboard / D-Pad** spatial navigation; true borderless fullscreen | Released 9 Dec 2026 |
| **1.1** | Speaks your language | Community-translatable interface (including full RTL/Persian & multilingual polish); dedicated **Anime** section with Japanese audio & anime subtitle preferences | Q1 2027 |
| **1.2** | Profiles & Sync | Multi-user profiles, backup & restore, history import from Plex, Jellyfin and Kodi | Q1 2027 |
| **1.3** | Media Servers | Jellyfin, Emby, Plex, and DLNA/UPnP library integration with two-way watch progress sync | Q2 2027 |
| **1.4** | Cloud & Debrid | OneDrive and Google Drive support; **TorBox, Real-Debrid, AllDebrid, and Premiumize** accounts | Q2 2027 |
| **1.5** | Picture Quality | FSR, Anime4K, and RTX/Intel video upscaling, frame interpolation, refresh-rate and HDR switching | Q3 2027 |
| **1.6** | Cast & Remote | Chromecast and DLNA casting, Watch Together, and mobile remote control | Q3 2027 |
| **1.7** | Music & Live TV | Music library (gapless playback, ReplayGain, lyrics, visualiser) and IPTV (M3U) with EPG & recording | Q4 2027 |
| **1.8** | **Nova Media for Linux** | Cross-platform UI via Avalonia (AppImage & Flatpak) bringing the same library, `libmpv` player, and offline voice control to Linux | Q4 2027 |
| **2.0** | **One Nova Media** | Unified cross-platform release for Windows and Linux, full TV/Couch mode, and peer-to-peer progress sync | 2028 |

## A few details

- **Offline Voice Control (`Nova ...`).** Built-in speech recognition uses a bundled offline Vosk model — zero cloud dependency and zero microphone access until enabled. Future updates aim to expand custom phrase macros and additional language models.
- **Other players.** Nova Media's built-in `libmpv` player is the default. You can also choose VLC, PotPlayer, MPC-HC/BE, mpv, mpv.net, or any custom `.exe` — Nova Media auto-detects installed players, adapts voice command hotkeys, and passes resume points and subtitles.
- **Debrid.** Nova Media will only play files already in your own debrid account, like any other cloud source. It will not include torrent search, indexers, or scrapers.
- **Linux.** The library, metadata, voice grammar, and player controller are shared; the cross-platform UI will use [Avalonia](https://avaloniaui.net/) on X11 and Wayland.

## Not planned for now

A third-party plugin API (features are built directly into Nova Media), torrent search, DVD/Blu-ray disc menus, video transcoding/conversion, and podcasts. If one of these matters to you, feel free to open an [issue](https://github.com/prof-javad/NovaMedia/issues).
