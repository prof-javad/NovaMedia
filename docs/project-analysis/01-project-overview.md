# 01 — Project Overview

## 1. Project Summary

**Lumina** (`v0.4.0`) is a Windows-only (`x64`) desktop media library manager and hardware-accelerated video player. It scans local folders and SMB/network shares, parses movie and TV show metadata from filenames, enriches entries via optional third-party APIs (TMDB, OMDb, OpenSubtitles, Trakt), persists library state in SQLite, and plays media through an embedded native `libmpv` engine with a custom Lua/ASS on-screen controller.

- **Upstream Repository**: `https://github.com/nomoron28/lumina/`
- **License**: GNU General Public License v3.0 or later ([LICENSE](../../LICENSE); see [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md))
- **Target OS**: Windows 10 version 1809 (`10.0.17763`) or newer, 64-bit (`x64`)

## 2. Verified Technology Stack

| Layer | Technology / Component | Verified Source |
|---|---|---|
| Language & Runtime | C# / .NET 10 (`net10.0-windows`, `x64`, `Nullable=enable`, `ImplicitUsings=enable`) | [Lumina.csproj](../../src/Lumina/Lumina.csproj) |
| Desktop UI Framework | Windows Presentation Foundation (`UseWPF=true`) + `WPF-UI` `4.2.0` | [Lumina.csproj](../../src/Lumina/Lumina.csproj), [App.xaml](../../src/Lumina/App.xaml) |
| Native Media Engine | `libmpv` (`libmpv-2.dll`, x64, D3D11/gpu-next, P/Invoke) | [Mpv.cs](../../src/Lumina/Player/Mpv.cs), [mpv.conf](../../src/Lumina/mpv.conf) |
| Player On-Screen UI | Lua scripting (`lumina-osc.lua`) rendering ASS vector graphics inside mpv OSD | [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua) |
| Embedded Database | SQLite via `Microsoft.Data.Sqlite` `10.*` | [Lumina.csproj](../../src/Lumina/Lumina.csproj), [Db.cs](../../src/Lumina/Library/Db.cs) |
| Windows OS Integration | Win32 P/Invoke (`user32.dll`, `dwmapi.dll`, `shell32.dll`, `advapi32.dll`, `kernel32.dll`), WPF `TaskbarItemInfo` / `JumpList`, Named Pipes | [Windows/](../../src/Lumina/Windows), [MpvHost.cs](../../src/Lumina/Player/MpvHost.cs) |
| Testing | `xUnit` `2.5.3`, `Microsoft.NET.Test.Sdk` `17.8.0`, `coverlet.collector` `6.0.0` (79 test files, 1,241 tests) | [Lumina.Tests.csproj](../../tests/Lumina.Tests/Lumina.Tests.csproj) |
| Design Tokens & Brand Scripts | Python 3.12 (`build_wpf.py`, `contrast.py`, `make_brand.py`) | [replica/design/](../../replica/design), [scripts/brand/](../../scripts/brand) |
| Packaging & Installer | Inno Setup 6 (`Lumina.iss`), Scoop, winget, Chocolatey | [installer/Lumina.iss](../../installer/Lumina.iss), [scripts/package.ps1](../../scripts/package.ps1) |

## 3. Main Capabilities (Verified in Source)

1. **Local & Network Media Library**: Recursive folder scanning (`Scanner.cs`), regex filename/folder parsing (`NameParser.cs`), multi-version film grouping (`Versions.cs`), local extras/trailers (`Extras.cs`), custom collections & TMDB box sets (`Collections.cs`), smart rule-based playlists (`SmartPlaylists.cs`), manual playlists, and per-folder PBKDF2 PIN parental locks (`ParentalLock.cs`).
2. **Metadata, Artwork & Ratings**: TMDB search/details/episode/person enrichment with automatic failover host (`Tmdb.cs`), metadata language selection with English fallback (`MetadataLanguage.cs`), manual metadata overrides & custom artwork (`Overrides.cs`), and OMDb IMDb/Rotten Tomatoes ratings (`TitleDetail.cs`).
3. **Embedded libmpv Playback**: Child-HWND video rendering (`MpvHost.cs`), D3D11VA hardware decoding, HDR tone-mapping controls, 10-band equalizer and audio effects (`AudioFx.cs`), 4 on-screen controller styles (`modern`, `vlc`, `classic`, `floating` in `lumina-osc.lua`), skip intro/recap/credits & Up Next countdown (`SkipMarks.cs`), background seek-bar thumbnails (`Thumbnails.cs`), stream recording (`Recorder.cs`), bookmarks, A-B loop, playback profiles (`Profiles.cs`), sleep timer, and external player handoff (`ExternalPlayer.cs`).
4. **Subtitles & Watch Sync**: Embedded/sidecar subtitle loading, per-file subtitle delay/scale/position persistence (`SubStyle.cs`), OpenSubtitles REST API v1 hash + query search and bulk download (`OpenSubtitles.cs`, `BulkSubtitles.cs`), and Trakt OAuth device-flow two-way sync and scrobbling (`Trakt.cs`, `TraktMerge.cs`).
5. **Windows Integration & Updates**: Single-instance forwarding, per-user file associations (`HKCU`), system tray icon, taskbar progress and Jump List, auto-hide taskbar reveal in fullscreen, Windows Credential Manager login storage, and SHA-256 verified GitHub update checks.

## 4. Complete Repository Structure

```text
lumina/
├── Lumina.sln                          # Visual Studio solution (src/Lumina + tests/Lumina.Tests)
├── README.md, ROADMAP.md, CHANGELOG.md # Upstream docs, roadmap, release notes
├── LICENSE, THIRD-PARTY-NOTICES.md     # GPL-3.0-or-later license & component notices
├── secrets.example.json                # Template for optional build-time baked keys (secrets.local.json)
├── .github/
│   ├── workflows/ci.yml                # PR/push CI: build, test, token check, contrast check
│   └── workflows/release.yml           # Manual release workflow: libmpv fetch, package, GitHub Release
├── assets/
│   ├── brand/                          # Generated logos, icons (.ico/.png/.svg), splash, tray icons, brand board
│   └── social/                         # Social preview banner
├── bucket/
│   └── lumina.json                     # Scoop package manifest (portable zip)
├── docs/
│   ├── architecture.md, development.md # Existing upstream contributor docs
│   ├── getting-started.md, user-guide.md, settings.md, shortcuts.md, troubleshooting.md
│   ├── brand/                          # Brand system, asset manifest, WCAG contrast report
│   ├── images/                         # README screenshots
│   └── project-analysis/               # THIS architectural documentation suite
├── installer/
│   └── Lumina.iss                      # Inno Setup 6 per-user/all-users installer script
├── packaging/
│   ├── chocolatey/                     # Chocolatey nuspec & install script
│   └── winget/                         # Winget manifests (0.1.1 through 0.4.0)
├── replica/design/
│   ├── tokens.json                     # Design token source of truth (colors, fonts, spacing, radii)
│   ├── build_wpf.py                    # Generates Theme/Tokens.xaml & Theme/Palette.g.cs
│   ├── contrast.py                     # WCAG 2.2 contrast gate (dark + light)
│   └── components.md                   # Design system notes
├── scripts/
│   ├── gate.ps1, e2e.ps1, smoke.ps1    # Full regression gate, UI automation tour, performance smoke test
│   ├── package.ps1, packages.ps1, release.ps1 # Publish, zip, Inno installer, manifest/tag automation
│   ├── test-installer.ps1, make-fixtures.ps1, fake-server.py, fake-tmdb.py
│   └── brand/                          # Python generators for brand marks, rating logos, social preview
├── src/Lumina/                         # Main WPF application project
│   ├── App.xaml, App.xaml.cs           # Application entry point, startup pipeline, single-instance listener
│   ├── MainWindow.xaml, MainWindow.xaml.cs # Root window, all 6 browse pages, playback orchestrator (3,330 lines)
│   ├── Lumina.csproj, AssemblyInfo.cs, mpv.conf, input.conf, DragZone.cs
│   ├── Assets/                         # Fonts (git-ignored Garet TTFs + NOTICE.txt) & RT rating PNGs
│   ├── Diagnostics/                    # File logging (Log.cs) & redacted GitHub bug reports (Report.cs)
│   ├── Library/                        # SQLite Db.cs (1,311 lines), Scanner, NameParser, Collections, SmartPlaylists, etc.
│   ├── Metadata/                       # Config.cs, Tmdb.cs, TitleDetail.cs (OMDb), MetadataLanguage.cs, KeyCheck.cs
│   ├── Network/                        # CredentialStore.cs (Win32 CredMan), StreamProbe.cs
│   ├── Player/                         # Mpv.cs (P/Invoke), MpvHost.cs, Shortcuts.cs, Fullscreen.cs, Thumbnails.cs, etc.
│   ├── scripts/lumina-osc.lua          # Lua/ASS on-screen playback controller (2,516 lines)
│   ├── Settings/                       # Catalog.cs (145 settings), AppSettings.cs, SettingsView.cs, Profiles.cs, Accent.cs
│   ├── Subtitles/                      # OpenSubtitles.cs, BulkSubtitles.cs, SubStyle.cs
│   ├── Sync/                           # Trakt.cs, TraktMerge.cs, TraktConnectWindow.xaml(.cs)
│   ├── Theme/                          # Tokens.xaml, Palette.g.cs, Controls.xaml, Templates.xaml, ThemeManager.cs, BrandMark/RatingLogos
│   ├── Ui/                             # Modals, forms, reusable Shelf/JustifiedWrapPanel, PlayerMirror, SeekPreview, SmoothScroll
│   ├── Updates/                        # UpdateCheck.cs (HTTPS + SHA-256 verified updater)
│   └── Windows/                        # AppPaths, SingleInstance, FileAssociations, TrayIcon, TaskbarReveal, LaunchArgs, etc.
├── tests/Lumina.Tests/                 # xUnit test project (79 files, 1,241 tests)
└── third_party/libmpv/                 # Untracked local placement for libmpv-2.dll (x64)
```

## 5. Key Architectural Terminology

- **Airspace Problem**: WPF's inability to composite WPF controls over a native Win32 child `HWND` (`MpvHost`). Lumina solves this by delegating all playback UI to `lumina-osc.lua` rendered via mpv's ASS OSD layer, while using a separate transparent owned `Window` (`SeekPreview`) for thumbnail popups.
- **OSC (On-Screen Controller)**: The Lua-driven playback UI (`lumina-osc.lua`) supporting four layouts (`modern`, `vlc`, `classic`, `floating`).
- **Catalog (`Settings/Catalog.cs`)**: Single authoritative registry of all 145 settings, driving `SettingsView` UI generation, `config.json` defaults, and startup `mpv` options.
- **Library Entry (`LibraryEntry.cs`)**: The UI-facing aggregation of one or more `MediaItem` rows (grouping multi-version movies or multi-episode TV shows into a single card).
- **Portable Mode (`AppPaths.cs`)**: Activated when `portable.txt` exists beside `Lumina.exe`, redirecting all data and cache from `%APPDATA%\Lumina` and `%LOCALAPPDATA%\Lumina` into `<ProgramDir>\data`.
- **Gate (`scripts/gate.ps1`)**: Automated quality verification pipeline enforcing zero build warnings, token/contrast validity, unit/headless tests, real-input E2E tours, and startup/memory budgets.
