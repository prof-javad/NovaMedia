# 04 — Complete Feature Inventory

Every feature below was verified directly in `src/Lumina`. Features listed in [ROADMAP.md](../../ROADMAP.md) (such as multi-user accounts, Jellyfin/Emby/Plex servers, cloud/debrid, music library, or Linux/Avalonia) are **NOT FOUND** in the current codebase unless explicitly noted.

Status Legend:
- `IMPLEMENTED`: Fully implemented and wired to UI/execution paths.
- `PARTIALLY IMPLEMENTED`: Core exists, with a verified gap or edge limitation.
- `PLACEHOLDER` / `DISABLED` / `NOT FOUND` / `UNKNOWN`: Marked where applicable.

---

## 1. Media Library, Scanning & Organization

| Feature | Description | Status | Main Files | Data / External Deps | Known Limitations |
|---|---|---|---|---|---|
| Folder & Share Scanning | Recursive folder scan across 12 video extensions (`.mkv`–`.iso`), keeping offline/unplugged roots intact | `IMPLEMENTED` | [Scanner.cs](../../src/Lumina/Library/Scanner.cs), [Db.cs](../../src/Lumina/Library/Db.cs) | `roots`, `media`, `kv('parse_v')` | Runs on demand / startup (`general.scanOnStart`); no live `FileSystemWatcher` |
| Filename & Folder Parsing | Regex extraction of movie/show kind, title, year, `SxxEyy`, loose episodes, season folders, numbered anime folders, and Specials/OVAs | `IMPLEMENTED` | [NameParser.cs](../../src/Lumina/Library/NameParser.cs), [Scanner.cs](../../src/Lumina/Library/Scanner.cs) | `media`, `kind_override`, `show_override` | Heuristic parsing; edge cases rely on manual override |
| Movies & Multi-Version Grouping | Groups multiple files matching the same `tmdb_id` into one card with a `DVersion` picker | `IMPLEMENTED` | [LibraryEntry.cs](../../src/Lumina/Library/LibraryEntry.cs), [Versions.cs](../../src/Lumina/Library/Versions.cs) | `media.tmdb_id`, `watch` | Only groups when `tmdb_id > 0` |
| TV Shows, Seasons & Episodes | Groups episodes under show cards; Details page renders season tabs and horizontal episode cards | `IMPLEMENTED` | [LibraryEntry.cs](../../src/Lumina/Library/LibraryEntry.cs), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | `media`, `ep`, `meta` | Special episodes (`S00`) depend on naming or `Move into show` |
| Local Extras & Trailers | Detects `-trailer`, `Extras/`, `Featurettes/`, `Deleted Scenes/` etc. and attaches to title instead of separate movies | `IMPLEMENTED` | [Extras.cs](../../src/Lumina/Library/Extras.cs), [Scanner.cs](../../src/Lumina/Library/Scanner.cs) | Filesystem scan on background task | Skipped files hidden from main index unless forced via `kind_override` |
| Move into Show / Force Kind | Context menu to override movie/show kind per file/folder or move specials/files into a target show/season | `IMPLEMENTED` | [Scanner.cs](../../src/Lumina/Library/Scanner.cs), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | `kind_override`, `show_override` | Requires rescan (`ScanAll`) to re-evaluate |
| Home Shelves & Customise Home | 10 curated rows (`Continue`, `Favourites`, `Collections`, `Recent`, `FilmGenres`, `ShowGenres`, `Unwatched`, `TopRated`, `Movies`, `Shows`), reorderable/hideable | `IMPLEMENTED` | [HomeShelves.cs](../../src/Lumina/Library/HomeShelves.cs), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | `interface.homeRows` | Collapsed legacy `Tiles` `UniformGrid` remains in XAML |
| Custom Collections & TMDB Box Sets | User-created collections (`collections`) and automatic TMDB trilogies/box sets (`tmdb_collections`), hideable from Home | `IMPLEMENTED` | [Collections.cs](../../src/Lumina/Library/Collections.cs), [Db.cs](../../src/Lumina/Library/Db.cs) | `collections`, `collection_items`, `tmdb_collections` | — |
| Manual & Smart Playlists | Ordered manual playlists + rule-based smart playlists (`genre`, `year`, `rating`, `watched`, `kind`, `added`, `duration`) | `IMPLEMENTED` | [SmartPlaylists.cs](../../src/Lumina/Library/SmartPlaylists.cs), [SmartPlaylistForm.cs](../../src/Lumina/Ui/SmartPlaylistForm.cs) | `playlists`, `playlist_items`, `smart_playlists` | — |
| Favourites & Hide Title | Star titles (`favourite`) and hide titles from library (`hidden`) with unhide-all button in Settings | `IMPLEMENTED` | [Db.cs](../../src/Lumina/Library/Db.cs), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | `favourite`, `hidden` | — |
| Search, Filter & Sort | Live top-bar search across titles/cast/genres, All/Unwatched/In-Progress filters, 6 sort modes, Grid/List view, S/M/L poster zoom | `IMPLEMENTED` | [TitleQuery.cs](../../src/Lumina/Library/TitleQuery.cs), [LibrarySort.cs](../../src/Lumina/Library/LibrarySort.cs) | In-memory `_entries` | Non-virtualized `JustifiedWrapPanel` / `StackPanel` |
| Cast & Crew Person Pages | Clickable cast cards open person filmography + bio from TMDB | `IMPLEMENTED` | [People.cs](../../src/Lumina/Library/People.cs), [Tmdb.cs](../../src/Lumina/Metadata/Tmdb.cs) | `credits`, `person` | — |
| Parental Folder Lock | 4–8 digit PBKDF2-SHA256 PIN protecting locked folders with 5-attempt / 30s lockout | `IMPLEMENTED` | [ParentalLock.cs](../../src/Lumina/Library/ParentalLock.cs), [ConfirmDialog.xaml.cs](../../src/Lumina/Ui/ConfirmDialog.xaml.cs) | `kv('parental_pin')`, `kv('parental_folders')` | Lock state held in memory (`LockStore`); intended for casual privacy, not encrypted media |
| Library Statistics & Media Probe | Film/episode count, total byte size, and headless `libmpv` codec/HDR/audio stream specs on Details | `IMPLEMENTED` | [LibraryStats.cs](../../src/Lumina/Library/LibraryStats.cs), [FileProbe.cs](../../src/Lumina/Library/FileProbe.cs) | `kv('spec:...')` | Needs `libmpv-2.dll` for `FileProbe` |

---

## 2. Metadata, Artwork & Ratings

| Feature | Description | Status | Main Files | External Integrations | Known Limitations |
|---|---|---|---|---|---|
| TMDB Enrichment & Failover | Fetches posters, backdrops, logos, overviews, cast, certificates, box sets, and episode stills with failover to `api.tmdb.org` | `IMPLEMENTED` | [Tmdb.cs](../../src/Lumina/Metadata/Tmdb.cs), [Db.cs](../../src/Lumina/Library/Db.cs) | TMDB API v3/v4 (`api.themoviedb.org` / `api.tmdb.org`) | Picks `results[0]` on initial match; 404 seasons retried each scan |
| Metadata Language & Fallback | Configurable TMDB language with `en-US` fallback for missing translations | `IMPLEMENTED` | [MetadataLanguage.cs](../../src/Lumina/Metadata/MetadataLanguage.cs), [Tmdb.cs](../../src/Lumina/Metadata/Tmdb.cs) | TMDB API | Changing language clears `detail_at` to re-fetch |
| Fix Match (`MetadataPicker`) | Interactive debounced TMDB search modal to reassign or clear match | `IMPLEMENTED` | [MetadataPicker.xaml.cs](../../src/Lumina/Ui/MetadataPicker.xaml.cs) | TMDB Search API | — |
| Manual Edit Details & Custom Art | Edit title, year, overview, genres, and pick custom poster/backdrop files preserved across TMDB refreshes | `IMPLEMENTED` | [Overrides.cs](../../src/Lumina/Library/Overrides.cs), [EditDetailsForm.cs](../../src/Lumina/Ui/EditDetailsForm.cs) | Local `user-art` directory | — |
| OMDb Ratings | Fetches IMDb and Rotten Tomatoes scores (`rt-fresh`, `rt-rotten`, `rt-hot`, `rt-stale` badges) | `IMPLEMENTED` | [TitleDetail.cs](../../src/Lumina/Metadata/TitleDetail.cs), [RatingLogos.xaml](../../src/Lumina/Theme/RatingLogos.xaml) | OMDb API | Requires IMDb ID from TMDB; no 429 retry |
| Onboarding Key Wizard | First-run `WelcomeWindow` with folder picker, TMDB/OpenSubtitles/OMDb key validation (`Test`), and theme/accent picker | `IMPLEMENTED` | [WelcomeWindow.xaml.cs](../../src/Lumina/Ui/WelcomeWindow.xaml.cs), [KeyCheck.cs](../../src/Lumina/Metadata/KeyCheck.cs) | TMDB, OpenSubtitles, OMDb | — |

---

## 3. Video Playback, Audio & Subtitles

| Feature | Description | Status | Main Files | External / Native Deps | Known Limitations |
|---|---|---|---|---|---|
| Embedded `libmpv` Playback | Child-HWND video rendering with `gpu-next`/D3D11, `d3d11va` zero-copy HWDEC, and audio-sync defaults | `IMPLEMENTED` | [Mpv.cs](../../src/Lumina/Player/Mpv.cs), [MpvHost.cs](../../src/Lumina/Player/MpvHost.cs), [mpv.conf](../../src/Lumina/mpv.conf) | `libmpv-2.dll` (x64) | Recreates `Mpv` + `MpvHost` per file played |
| Multi-Style Lua OSC | 4 vector-drawn ASS controller themes (`modern`, `vlc`, `classic`, `floating`), customizable buttons, panels, and toasts | `IMPLEMENTED` | [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua), [ControllerLayout.cs](../../src/Lumina/Player/ControllerLayout.cs) | mpv Lua/ASS | `lumina-theme` message registered as no-op |
| HDR Tone Mapping & Panel | Auto peak computation, tone-mapping algorithm (`bt.2390`, `hable`, etc.), target-peak, and live signal info in OSC | `IMPLEMENTED` | [mpv.conf](../../src/Lumina/mpv.conf), [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua) | `libmpv` `gpu-next` | — |
| Skip Intro / Recap / Credits & Up Next | Chapter-regex + user/season marks (`skip_marks`), optional auto-skip, 10s Up Next episode countdown | `IMPLEMENTED` | [SkipMarks.cs](../../src/Lumina/Library/SkipMarks.cs), [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua) | `skip_marks` table | No audio-fingerprint detection (planned for later per Roadmap) |
| Seek-Bar Thumbnail Previews | Headless `libmpv` background generator (12–120 JPEGs, 300 MB cache) + floating `SeekPreview` overlay window | `IMPLEMENTED` | [Thumbnails.cs](../../src/Lumina/Player/Thumbnails.cs), [SeekPreview.cs](../../src/Lumina/Ui/SeekPreview.cs) | `libmpv-2.dll` | Local/accessible files; cache capped at 300 MB |
| Audio Effects & Bit-Perfect WASAPI | 10-band EQ (9 presets), compressor, spatial sound, stereo width, loudness normalization, night mode, WASAPI exclusive / SPDIF passthrough | `IMPLEMENTED` | [AudioFx.cs](../../src/Lumina/Player/AudioFx.cs), [Catalog.cs](../../src/Lumina/Settings/Catalog.cs) | mpv `lavfi` / WASAPI | — |
| Subtitle Search, Auto-Load & Per-File Style | Embedded/sidecar loading, OpenSubtitles hash+query search, bulk folder/playlist download, per-file delay/scale/pos persistence | `IMPLEMENTED` | [OpenSubtitles.cs](../../src/Lumina/Subtitles/OpenSubtitles.cs), [BulkSubtitles.cs](../../src/Lumina/Subtitles/BulkSubtitles.cs), [SubStyle.cs](../../src/Lumina/Subtitles/SubStyle.cs) | OpenSubtitles REST API v1 | `MainWindow.FindSubs` appears to be dead code superseded by `PickSubs` |
| Dialogue Search (Ctrl+F) | Search the selected external subtitle's lines (SRT/WebVTT/ASS, Windows-1256 aware, Persian/Arabic variant folding) and seek to a match | `IMPLEMENTED` | [DialogueSearch.cs](../../src/Lumina/Subtitles/DialogueSearch.cs), [DialogueSearchDialog.cs](../../src/Lumina/Ui/DialogueSearchDialog.cs) | — | External subtitle files only; embedded tracks cannot be read whole via mpv |
| Stream Playback & Auth | Open HTTP/HTTPS/FTP/SMB URLs with recent history, `StreamProbe` reachability check, optional TLS bypass, and Credential Manager auth | `IMPLEMENTED` | [StreamProbe.cs](../../src/Lumina/Network/StreamProbe.cs), [CredentialStore.cs](../../src/Lumina/Network/CredentialStore.cs) | Win32 CredMan | — |
| Stream Recording | Live remuxing of network streams (`://`) to `.mkv` via `stream-record` with 500 MiB disk-space guard | `IMPLEMENTED` | [Recorder.cs](../../src/Lumina/Player/Recorder.cs) | `libmpv` | Restricted to URLs containing `://` |
| Bookmarks, A-B Loop, Speed, Framing, Snapshots | Seek-bar diamond bookmarks, A-B loop, 0.1x–4.0x speed, aspect/crop/rotate/zoom/picture controls, PNG/JPG/WebP snapshots | `IMPLEMENTED` | [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua), [Db.cs](../../src/Lumina/Library/Db.cs) | `bookmarks` table | — |
| External Player Handoff | Launch VLC, MPC-HC/BE, PotPlayer, mpv, mpv.net, or custom player with resume & subtitle; polls mpv pipe or VLC HTTP for progress | `IMPLEMENTED` | [ExternalPlayer.cs](../../src/Lumina/Player/ExternalPlayer.cs) | External player binaries | Non-mpv/VLC players prompt `"Did you finish it?"` on exit |
| Fullscreen, Miniplayer, Touch & Shortcuts | Borderless topmost fullscreen + auto-hide taskbar reveal, bottom-right miniplayer (`280x160+`), touch swipes, 29 rebindable shortcuts, user `mpv.conf` | `IMPLEMENTED` | [Fullscreen.cs](../../src/Lumina/Player/Fullscreen.cs), [MiniGeometry.cs](../../src/Lumina/Player/MiniGeometry.cs), [Shortcuts.cs](../../src/Lumina/Player/Shortcuts.cs), [UserMpvConf.cs](../../src/Lumina/Player/UserMpvConf.cs) | Win32 DWM / Shell | `UserMpvConf` filters out window/OSC/profile directives |
| Sleep Timer | Countdown (`15m–90m` or `EndOfFile`) triggering Pause, Stop, Windows Sleep, or Shutdown | `IMPLEMENTED` | [SleepTimer.cs](../../src/Lumina/Player/SleepTimer.cs), [PowerAction.cs](../../src/Lumina/Windows/PowerAction.cs) | `rundll32`/`shutdown.exe` | — |
| Accessibility Mirror | Hidden `PlayerMirror` exposing WPF automation controls synced with mpv | `IMPLEMENTED` | [PlayerMirror.cs](../../src/Lumina/Ui/PlayerMirror.cs) | UI Automation | Polls mpv every 400 ms on UI thread |

---

## 4. Sync, Settings, Profiles, OS Integration & Updates

| Feature | Description | Status | Main Files | External / OS Deps | Known Limitations |
|---|---|---|---|---|---|
| Trakt Two-Way Sync & Scrobbling | OAuth device-code sign-in, auto-refresh, start/stop scrobble, sticky merge of watched & playback resume | `IMPLEMENTED` | [Trakt.cs](../../src/Lumina/Sync/Trakt.cs), [TraktMerge.cs](../../src/Lumina/Sync/TraktMerge.cs), [TraktConnectWindow.xaml.cs](../../src/Lumina/Sync/TraktConnectWindow.xaml.cs) | Trakt API v2 | OAuth tokens stored plaintext in SQLite `kv` |
| Settings Catalog & Search | 145 settings across 14 categories and 3 groups (`App`, `Media`, `System`), live search, `config.json` persistence | `IMPLEMENTED` | [Catalog.cs](../../src/Lumina/Settings/Catalog.cs), [SettingsView.cs](../../src/Lumina/Settings/SettingsView.cs), [AppSettings.cs](../../src/Lumina/Settings/AppSettings.cs) | `config.json` | Plaintext API keys in `config.json` |
| Playback Profiles | `Movies`, `Anime`, `Night` presets + custom user profiles, single-step Undo, JSON import/export | `IMPLEMENTED` | [Profiles.cs](../../src/Lumina/Settings/Profiles.cs) | SQLite `kv` | Playback-settings presets only, NOT multi-user library accounts |
| Themes & Accent Swatches | Dark, Light, Follow Windows (`ThemeManager`), 9 accent swatches (`Accent.cs`), optional Windows 11 Acrylic top bar | `IMPLEMENTED` | [ThemeManager.cs](../../src/Lumina/Theme/ThemeManager.cs), [Accent.cs](../../src/Lumina/Settings/Accent.cs), [Tokens.xaml](../../src/Lumina/Theme/Tokens.xaml) | Win32 Registry theme watch | — |
| Windows Shell Integration | Single-instance pipe forwarding, `HKCU` file associations, startup `--background` run key, tray icon, taskbar progress, JumpList, portable mode | `IMPLEMENTED` | [Windows/](../../src/Lumina/Windows) | Win32 Registry, Shell, Pipe | No explicit `SetCurrentProcessExplicitAppUserModelID`; JumpList omits custom categories due to COM crash |
| Diagnostics & Redacted Bug Report | Rolling 14-day plain-text logs + GitHub issue launcher copying redacted last 60 lines to clipboard | `IMPLEMENTED` | [Log.cs](../../src/Lumina/Diagnostics/Log.cs), [Report.cs](../../src/Lumina/Diagnostics/Report.cs) | GitHub Issues URL | — |
| In-App Update Check | Daily/manual check against GitHub `latest.json`, enforces HTTPS + same-host + SHA-256 + byte-size verification before silent Inno launch | `PARTIALLY IMPLEMENTED` | [UpdateCheck.cs](../../src/Lumina/Updates/UpdateCheck.cs), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | GitHub Releases (`latest.json`) | Assumes Inno `.exe` installer; does not handle portable `.zip` self-updates when `AppPaths.IsPortable` is true |
| Multi-User Profiles / Emby / Jellyfin / Plex / Cloud / Linux | Future roadmap items | `NOT FOUND` | [ROADMAP.md](../../ROADMAP.md) | N/A | Explicitly unimplemented in v0.4.0 |
