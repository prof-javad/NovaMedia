# Changelog

All notable changes to **Nova Media** (formerly Lumina) are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [3.0.1] - 2027-01-01

### Fixed
- **Torrent engine included**: Fixed a missing `nova-torrent.exe` file that caused torrent streaming and downloads to fail in `v3.0.0`.

## [3.0.0] - 2027-01-01

### Added
- **Torrent streaming & downloads**: Stream movies and shows directly from Discover or download them in the new **TDM** tab.
- **Resume online streams**: Continue unfinished torrent streams right from the **Resume** tab.
- **Snapshots gallery**: Save favorite moments with `Ctrl+S` and jump straight back to any scene.
- **Dual subtitles**: Watch with two subtitle tracks at the same time.
- **Persian subtitle fonts**: Built-in `IRANSansX` and `B Yekan+` fonts with a redesigned font picker.
- **Banner height option**: Choose between **Compact** and **Full screen** Library banners.

### Improved
- **Faster, clearer playback**: Added stream loading spinner, playing status indicator, and a new startup intro.
- **Better dialogue search**: Now works with embedded subtitles and remembers recent searches.
- **Smoother navigation**: Refined on-screen keyboard and Snapshot gallery navigation.

### Fixed
- **Visual & player polish**: Fixed the fullscreen edge line, player control clicks, Back transitions, and top-bar window dragging.

## [2.1.0] - 2026-12-27

### Added
- **Discover tab**: Browse trending, popular, and top-rated movies and TV shows with posters, details, cast, episodes, and trailers right inside Nova Media. Works with your TMDB key and automatically switches to an English catalog if no key is set or TMDB is unavailable.
- **Search dialogue (Ctrl+F)**: Search subtitle lines while a video is playing and jump straight to the moment. Works with SRT, WebVTT, and ASS/SSA subtitles, including Persian/Arabic text.
- **In Library badge**: Titles you already have on disk are clearly marked in Discover and open directly from your library.

### Improved
- **Home renamed to Library**: Clearer navigation with updated icons. The voice command accepts both "Show Library" and "Show Home".
- **Full-screen banners**: The Library slider now fills the full screen height on FHD and 4K displays with lighter shading, and details pages show the full banner height.
- **Faster Discover opening**: Preloads the first rows quietly during the startup intro so Discover opens smoothly.
- **Keyboard & navigation polish**: Smooth row scrolling, Back button and ESC support on "ALL" pages, better focus handling, and fixed stretched title logos.

## [2.0.9] - 2026-12-26

### Added
- **Smart Persian RTL subtitle detection**: Automatically detects Unicode logical-order and legacy VSFilter Persian/Arabic/Hebrew subtitles (including Windows-1256 files and untagged embedded MKV/MP4 softsubs) with no manual toggle required.
- **Hover scroll arrows on poster rows**: Smooth one-page horizontal scrolling with gradient edge arrows and subtle page indicator bars that appear on hover without affecting keyboard navigation.
- **New update experience**: Replaced the temporary startup toast with a sleek sliding `Update Available` callout under the hamburger menu, a gradient update banner inside the menu, and a keyboard/air-mouse-friendly **What's New** dialog with inline download progress and **Skip this version** support.
- **Release notes in `latest.json`**: `scripts/package.ps1` now automatically populates `latest.json` release notes from `CHANGELOG.md`.

### Improved
- **Settings API key management**: Added clickable **Get a key** links and inline **Test** buttons for TMDB, OMDb, OpenSubtitles, and Subsource directly inside Settings, and updated the Trakt apps URL and OpenSubtitles help text.
- **Automatic OMDb API key extraction**: Pasting the full OMDb email line or URL automatically extracts and stores the bare API key in both Settings and Quick Setup.
- **PC power menu clarity**: Renamed the hamburger menu section to **PC POWER** with **Restart PC** / **Shut down PC** labels and explicit confirmation dialogs.
- **Player controls and UI polish**: Removed the `Hide after` timer so controls show/hide immediately on hover, returned directly to the previous page on `ESC` without leaving fullscreen, defaulted **Start videos in fullscreen** to on, refined menu hover gradients with contrast-aware text, removed search focus outline, aligned the Settings sidebar search bar and scrollbar gutter, clarified the Quick Setup footer hint, and standardized `color` spelling across the UI.

### Fixed
- **Settings hyperlink hover crash**: Fixed visual-tree traversal when hovering over `Run` elements inside clickable hyperlinks.
- **Double-click on player controls**: Double-clicking on the control bar or open panels no longer toggles fullscreen or pause.
- **Skipped update behavior**: Manually checking for updates and choosing **Later** now clears a previously skipped version consistently across restarts.

## [2.0.8] - 2026-12-23

### Fixed
- **Startup fullscreen and keyboard focus after the intro**: At Windows sign-in another app can take the foreground while the intro plays. Nova Media now holds the foreground for the startup intro, then takes it back with a topmost fullscreen claim when the intro ends. The taskbar stays hidden and the arrow keys work at once without a mouse click.

## [2.0.7] - 2026-12-23

### Added
- **Quick Setup → Voice command tabs**: Added toggle tabs above the voice commands list so you can view both your selected player's commands (default) and `NOVA Command` app-wide commands in a readable full-width layout.
- **Hamburger menu improvements**: Moved `Customise Home` above `Settings` and added `Check for updates` directly below `Settings`.

### Improved
- **Smooth horizontal & vertical keyboard navigation**: Added eased absolute-target scrolling (`SmoothScroll.To`), intercepted WPF's abrupt arrow-key `RequestBringIntoView` before bubbling, and projected rapid consecutive arrow inputs against the active scroll target so carousels and rows glide continuously.
- **Quick Setup → Voice keyboard navigation**: Allowed `Left`/`Right` arrows to cross cleanly between settings and command tabs at row edges and adjust the microphone sensitivity slider directly.

### Fixed
- **Post-intro startup fullscreen & focus**: Re-asserted fullscreen (`RaiseOverTaskbar`), restarted `WatchTaskbarAfterStart`, and restored keyboard focus right after the startup intro completes so the taskbar stays hidden and arrow keys work immediately without clicking.
- **Last-row poster alignment**: Matched the horizontal gap of an incomplete final grid row to the full row above in `JustifiedWrapPanel`.
- **Safer disk deletion**: Added direct filesystem verification in `DiskDelete` so hidden/unscanned video files, unrelated subfolders, or symlinks/junctions are never deleted when removing a title folder.

## [2.0.6] - 2026-12-23

### Fixed
- **Startup fullscreen above taskbar**: Registered fullscreen windows with `ITaskbarList2::MarkFullscreenWindow`, handled `TaskbarCreated` / `WM_DISPLAYCHANGE` / `SPI_SETWORKAREA`, and added a short self-stopping startup guard timer so late Explorer initialization at sign-in never leaves the taskbar visible over Nova Media.
- **No desktop shortcut recreated on update**: Added `ShouldCreateDesktopShortcut()` check in `installer/Lumina.iss` and `/MERGETASKS="!desktopicon"` in `UpdateCheck.InstallerArguments` so updates never restore a deleted desktop shortcut.
- **Library / Unwatched initial scroll position**: Reset `LibraryPage` scroll and selection to the top when entering `Unwatched`, `Movies`, `TV shows`, `Resume`, `Favourites`, `Top rated`, genres, collections, or person pages without breaking scroll restoration when returning from Details.

## [2.0.5] - 2026-12-22

### Added
- **Startup intro videos (powered by `libmpv`)**: Console-style intro playback on launch while Home loads smoothly behind it, with zero dependency on Windows Media Player.
- **Multi-intro selector & preview**: Choose between built-in intros (**Wednesday** default, **Star Wars**, **The Witcher**), add your own video files, or preview any intro inside **Settings → Interface** without restarting.

### Fixed
- **Intro playback smoothness**: Tuned startup intro `libmpv` options to match the project's D3D11/bilinear baseline and deferred heavy startup tasks (`ApplyVoiceSettings`, `Rescan`, Aurora animations) until after the intro finishes.
- **Intro skip input isolation**: Keeping `IntroHost` hit-testable through fade and swallowing matching mouse-up / key-repeat / key-up events prevents accidental clicks or key holds from opening posters behind the intro.
- **CI startup intro tests**: Made intro overlay and skip tests reliable on headless CI runners without `libmpv-2.dll` or client-area animations.
- **Dual-monitor spurious minimize**: Prevented ordinary desktop (`Progman`/`WorkerW`) focus changes from minimizing Nova Media while preserving real `Win+D` / Show Desktop behavior.
- **Faster Details page loading**: Decoded backdrops, logos, and cast images asynchronously off the UI thread.

## [2.0.4] - 2026-12-21

### Improved
- **Immediate Start with Windows**: Switched autostart from a delayed Run key to an immediate per-user Task Scheduler logon trigger (`Priority=4`, `LeastPrivilege`, battery-safe) with legacy Run-key and uninstall cleanup.

## [2.0.3] - 2026-12-21

### Added
- **Delete from disk**: Added a `Delete from disk...` action in poster right-click and Details 3-dot menus with a confirmation dialog that defaults to **No**.

### Fixed
- **In-app update relaunch**: Relaunches Nova Media reliably after installing an update (`/RELAUNCH=1`) without conflicting with manual launches.
- **Start with Windows fullscreen**: Removed `--background` from autostart so Nova Media opens fullscreen cleanly when Windows starts.

## [2.0.2] - 2026-12-21

### Changed
- **Unified `FloatingToast` notifications**: Replaced remaining bottom-bar status text with consistent top-left floating toasts, keeping Rescan and Update notices scoped to the app window only (`appOnly`).

## [2.0.1] - 2026-12-21

### Added
- **Live microphone monitor & manual sensitivity**: Added a `Microphone sensitivity` slider and live `Listen` toggle in both **Settings → Voice** and **Quick Setup → Voice** (auto-stops when leaving the page or closing).

### Improved
- **Voice recognition accuracy**: Added pre-roll audio buffering and `[unk]` token stripping to reduce missed commands.
- **Quick Setup Library step**: Lists all added folders inline (with duplicate prevention) as you add them.

### Fixed
- **Autostart white screen**: Removed `StartupUri` from `App.xaml`, switched to explicit `StartInTray()`, and added `TaskbarCreated` retry handling for the tray icon.

## [2.0.0] - 2026-12-18

### Added
- **Fullscreen online trailers**: Watch movie and TV show trailers directly inside Nova Media (online stream, no local caching) via right-click menu, Details 3-dot menu, or the **`Show Trailer`** voice command, with keyboard-navigable controls, theme-matched accents, and inline loading indicators.
- **New top-bar navigation & redesigned menus**: Replaced the left sidebar with a streamlined 64 px top bar (`Home`, `Movies`, `TV shows`, `Resume`, `Unwatched`, `Playlists`), reorganized the main menu, and prioritized context/3-dot menus with `Watch Trailer` first and `Hide from library...` last.
- **Selectable `Neon` accent color**: Made the Neon accent available across all themes (and selected by default for Neon Aurora).
- **Power actions in menu**: Added convenient quick access options alongside window controls.

### Fixed
- **Rescan folders no longer freezes the window** and stays silent during background auto-rescans when nothing changed.
- **Empty status box removed** after quiet rescans with no changes.
- **Clicking the menu button again closes the open menu.**
- **Alt+Tab and Win+D work in fullscreen.**
- **Collapsible search CI width assertion & keyboard focus guard.**

## [1.0.0] - 2026-12-09

### Added
- **Nova Media rebrand & packaging**: Renamed application identity, executable (`NovaMedia.exe`), Windows installer (`NovaMedia-1.0.0-win-x64-setup.exe`, per-user `%LOCALAPPDATA%\Programs\Nova Media` with selectable install path), and portable archive (`NovaMedia-1.0.0-win-x64-portable.zip` extracting cleanly into `Nova Media\`).
- **Neon Aurora theme**: Cosmic midnight-indigo theme with cyan/violet aurora accents alongside Dark, Light, and Match Windows.
- **100% Offline Voice Control (`Nova ...`)**: Powered by Vosk + NAudio (zero cloud dependency) with Push-to-Talk and Open (RMS energy-gated) modes, microphone selector, player hotkeys for Nova Media, VLC, MPC-HC/BE, PotPlayer, mpv, mpv.net, and global App Control commands (`Nova Find Subtitles`, `Nova Rescan`, `Nova App Fullscreen`, `Nova Continue Watching`, `Nova Light/Dark/Neon`, navigation, and playback controls) with Toast notifications.
- **5-step Quick Setup wizard**: Non-modal setup accessible anytime from the sidebar (`Quick Setup`), covering Library, Player, Voice, Keys & Subtitles, and Theme.
- **Subsource subtitle provider**: Added Subsource alongside OpenSubtitles, with subtitle source and language selection in Quick Setup and Settings.
- **Smart external player detection & fallback**: Auto-detects installed external players across App Paths, Program Files, `PATH`, and Uninstall registry; lets you browse for an `.exe` in Quick Setup or on playback failure (or fall back to the built-in player).
- **Full Keyboard & D-Pad navigation**: Spatial navigation across Home, Library, Details, Settings, and modal dialogs with automatic cursor hiding.

### Fixed
- True borderless fullscreen startup over the Windows taskbar (preventing `WindowChrome` clamping to `WorkArea` and preserving `Topmost` when owned dialogs open).
- Synthetic initial mouse-move handling so keyboard focus mode stays intact when opening the main window or modal dialogs.

## [0.4.0] - 2026-11-29

### Added
- **Metadata language** (Settings, Library): choose the language of TMDB's titles, summaries, taglines, genres, episode names, posters and logos, such as Portuguese (Brazil) or Chinese (traditional) ([#41](https://github.com/nomoron28/lumina/issues/41)). English fills in whatever TMDB has not translated. Changing it fetches your library's details again; matches, favourites, watch progress and what you typed with Edit details stay. Genre names follow the language, so a smart playlist's genre rule has to use the name in that language. Lumina's own menus are still in English.
- **Smart playlists**: on Playlists, **New smart playlist...** makes a playlist that fills itself from rules, such as unwatched films rated 7 or more, comedies added in the last month, or anything from the 1990s. Rules you can set: films or shows, watched, unwatched or started, genre, years, lowest TMDB score, added in the last so many days, a collection or box set, the order (or random) and how many titles. Every rule must match. The list is worked out again each time you open or play it, so it follows your library. **Edit rules** changes one later.
- **Edit details**: right-click a film or show, **Edit details...**, to type your own title, year, summary, genres, poster and backdrop over what TMDB says. Pictures come from a JPG, PNG or BMP file on your PC (up to 25 MB). What you type is kept when Lumina refreshes the title from TMDB, and found again if the title is matched or matched to something else later. Empty a box, or press **Use TMDB's** for a picture, to go back to TMDB for that one thing; **Reset to TMDB** drops all your changes for the title. Your own title also replaces TMDB's logo on the title's page.
- **Cast pages**: press a person on a title's cast row to see their films and shows in your library, with their birthday, birthplace and biography from TMDB. Lumina asks TMDB about your titles once more after updating to learn who is who; until then the cast cards stay as they were.
- **Several versions of one film**: a 1080p and a 4K copy, or a theatrical and an extended cut, now show as one film once TMDB has matched them. The film's page has a **Version** picker that names each file by its picture (from the file name) and size. Play opens the version you watched last, or the biggest file if you have not watched one. A film counts as watched once any version is, and marking it watched or unwatched covers every version. Files TMDB has not matched stay separate, so two different films with the same name are never merged.
- **Box sets**: when TMDB puts your films in a set, such as a trilogy, Lumina groups the ones you own in a box set tile in Home's Collections row, in release order. A set needs at least two of your films to show. Right-click a box set tile, **Hide this box set**, to get rid of one; **Show hidden box sets again** is in Settings, Library. After updating, Lumina asks TMDB about your films once more to learn their sets.
- Sort the library by **File size, largest first** (a show counts all its episodes), in Settings, Interface or the sort menu.
- **Use my own mpv.conf** (Settings, Advanced, off by default): Lumina also reads `%APPDATA%\mpv\mpv.conf`, after its own settings and before Extra mpv options. Lines that would break the window or controller are skipped and noted in the log.
- Drag the window from the empty space along the top of any page, not just the thin strip above it; double-click there to maximise or restore.

### Fixed
- **Mouse wheel and touchpad on the episodes and cast rows**: when a show's page was taller than the window, the wheel scrolled the page and never the row, so episodes cut off on the right could only be reached with the arrow keys or by dragging. The wheel now scrolls the row sideways, and the page once the row is at its end ([#42](https://github.com/nomoron28/lumina/issues/42)).
- **Menus with a list inside did nothing**: **Add to collection**, **Move into show** and the film's per-version actions opened no list when clicked, so nothing could be chosen. They now open their list beside the menu, with an arrow marking which items have one ([#43](https://github.com/nomoron28/lumina/issues/43)).
- **Add to collection** is now in the menu of a show's page (the ... button), and when you right-click an episode, where it was missing: those menus are for the selected episode, so a show could only be added from its poster ([#43](https://github.com/nomoron28/lumina/issues/43)).
- The window now fits small screens: on a 1366×768 screen it used to open taller than the screen, with the title bar out of reach ([#34](https://github.com/nomoron28/lumina/issues/34)). It opens inside the usable area, and a saved size or position that hangs off the screen is pulled back in.
- **No ratings when TMDB is silently blocked**: if a network just drops api.themoviedb.org without refusing the connection, Lumina now gives up after a few seconds and tries api.tmdb.org instead of waiting 30 seconds and reporting "TMDB timed out".

## [0.3.0] - 2026-11-24

### Added
- **Skip intro, recap and credits**: a Skip button shows in the player while one plays. Lumina finds them from chapter names (Opening, Previously on, Ending) and from marks you set in the player's Bookmarks menu, **Skip marks**; a mark set on one episode counts for its whole season. Turn on **Skip intros and recaps on their own** in Settings, Playback, Skipping to skip without pressing anything (credits are never skipped on their own).
- **Up Next**: when an episode's credits start (or 30 seconds before the end), a card names the next episode and counts down 10 seconds before playing it. **Play now** goes straight away; **Cancel** stays on this one. It follows Settings, Playback, After an episode.
- **Touch swipes** over the picture: sideways to seek (a full width is 90 seconds), up and down on the right for volume, on the left for brightness.
- **Extras** on a title's page: trailers and bonus videos named the way Plex and Jellyfin name them (`Inception-trailer.mkv`, `trailer.mkv` in the film's folder, or files in `Extras`, `Trailers`, `Featurettes`, `Behind The Scenes`, `Deleted Scenes` and similar folders). Press one to play it.
- Right-click a show or an episode and choose **Move into show** to put it in another show's Specials or one of its seasons, for example specials that Lumina filed as a show of their own ([#16](https://github.com/nomoron28/lumina/issues/16)). The move is kept across rescans; **Make this its own show again** undoes it.
- **Collections**: right-click a film or show, **Add to collection**, and group titles your way, such as a Terminator collection ([#16](https://github.com/nomoron28/lumina/issues/16)). Collections get their own row on Home and list their titles in release order.
- **Customise Home**: hide Home's rows or change their order, from the link at the bottom of Home or in Settings, Interface ([#15](https://github.com/nomoron28/lumina/issues/15)).

### Fixed
- Trailers, featurettes and release samples no longer appear in the library as films of their own. They leave on the next scan.
- A show named like another show plus "Specials" or "OVA" (`One Punch Man Specials`) now becomes that show's Specials instead of a separate show. Your library is re-read once after updating.
- When TMDB turns down your key, Lumina now says so ("TMDB did not accept your key. Check it in Settings, Accounts") instead of "Response status code does not indicate success: 401 (Unauthorized)". Edit metadata's search says the same.
- Posters and backdrops were never downloaded when a show had a season TMDB numbers differently (common for anime): the "404 (Not Found)" for that season stopped the rest. Now that season is skipped and the artwork arrives.
- With an auto-hiding taskbar, a window you opened from the taskbar while Lumina was maximized or fullscreen was pushed back behind it a moment later. Lumina now takes the front back only when you look at the taskbar and move away without opening anything.

## [0.2.0] - 2026-11-20

### Added
- Install with Scoop: `scoop bucket add lumina https://github.com/nomoron28/lumina`, then `scoop install lumina/lumina`. Manifests for winget and Chocolatey are ready for submission.
- **Play with another player**: choose VLC, MPC-HC, MPC-BE, PotPlayer, mpv, mpv.net or any other program in Settings, Playback, Player, or right-click a title and pick **Play with** for one time. The player starts where you left off with your subtitle. VLC and mpv report where you stopped; with the others Lumina asks whether you finished.
- The welcome tour now sets up the TMDB, OMDb and OpenSubtitles keys: paste each one, press **Test** to see whether it works, or follow **Get a key** to sign up for free. A TMDB key added after a folder dresses the library straight away.

### Changed
- Lumina now checks for a newer version when it starts, at most once a day. It asks the release feed on GitHub and sends nothing else; a new version is only downloaded and installed if you say yes. Turn it off in Settings, Advanced, Updates. If you upgrade from 0.1, this is switched on for you as well.

## [0.1.1] - 2026-11-10

### Fixed
- TV episodes named without an `S01E02` tag no longer land in Movies ([#1](https://github.com/nomoron28/lumina/issues/1)). Lumina now reads season folders (`Season 2`, `S03`, `Specials`), names like `Episode 12`, `Ep 03` or `E05`, and folders of three or more files numbered `01`, `02`, `03`. Your library is re-read once after updating.
- A long file name no longer pushes the minimise, maximise and close buttons out of the window during playback; it is shortened with "…" instead.

### Added
- **Report a problem** in Settings, Advanced: opens a new GitHub issue with your Lumina and Windows versions filled in, and copies the end of today's log with file paths, your user name and any keys removed. Nothing is sent until you submit the issue.
- Right-click a title and choose **This is a TV show, not a movie** (or the reverse) when Lumina still files something wrongly. The choice is remembered across rescans.

### Changed
- A quieter interface around your artwork: lighter section headings, a small dot instead of the coloured corner on titles you have not started, an off-white Resume button, a neutral ring on the selected episode, and neutral step numbers in the welcome tour.
- The player shows both times in one format set by the length (`0:40:00 / 2:23:02` for a film, `4:05 / 21:30` for an episode). Episode headings read `E5 · Name`, and the Settings search has its magnifier.
- The player bar's buttons are grouped by kind: subtitles, audio and speed, then the queue and chapters (the same order as the side panel's tabs), then snapshot and settings, with fullscreen last. A custom order from Customise the controller is kept.

## [0.1.0] - first public release

### Library
- Scans local folders and network shares; tells movies and TV shows apart from file names; rescans when folders change.
- Posters, backdrops, title logos, summaries, genres, certificates, cast and episode stills from TMDB; IMDb and Rotten Tomatoes scores through OMDb; falls back to TMDB's alias host when `api.themoviedb.org` is blocked.
- Home with continue watching, favourites, recently added, genres, unwatched and top rated; Movies and TV pages with filters, sort, grid and list views and poster sizes.
- Details pages with a resume button, round actions, episode row, cast row and file information.
- **Edit metadata** to fix a wrong match; mark watched, favourites, playlists, bookmarks, resume points; per-folder PIN lock.
- Optional two-way watched sync with Trakt (device-code sign-in with a client id only).

### Player
- libmpv engine with zero-copy hardware decoding (with fallback), HDR tone mapping, and bit-perfect high-resolution audio (WASAPI exclusive).
- A new **Modern controller**: one slim floating glass bar (transport on the left, seek bar in the middle, volume and tools on the right), with drag-to-scrub, touch support, seek-bar preview thumbnails (switchable in Settings and in the player), notes drawn in the app's typeface, and a Back button. VLC, Classic and Floating styles remain as options.
- OpenSubtitles search that shows a list of matches; subtitle size, position and delay remembered per video.
- Aspect ratio and crop pick-lists as in VLC, speed in 0.1 steps, A-B loop, chapters, equaliser and audio effects, recording, sleep timer, miniplayer.
- Playback kept in step with the sound by default, which is smooth at 1.5x to 2x speed and in 4K HDR; a cheap-scaler default for integrated graphics.

### App
- Nine named accent colours, dark, light or follow Windows, a frosted-glass sidebar (switchable), compact sidebar, profiles (Movies, Anime, Night and your own).
- Every keyboard shortcut can be rebound; command-line options (`--fullscreen`, `--paused`, `--start-time`, `--sub-file`).
- Touch scrolling and tapping throughout, including over the video.
- Per-user installer and portable zip; file associations, jump list, taskbar progress, media keys, tray, start with Windows, single instance, an auto-hide taskbar that can be revealed in fullscreen.
- Update check against a release feed (off by default), verified with a checksum.

[2.0.8]: https://github.com/prof-javad/NovaMedia/releases/tag/v2.0.8
[1.0.0]: https://github.com/prof-javad/NovaMedia/releases/tag/v1.0.0
[0.4.0]: https://github.com/nomoron28/lumina/releases/tag/v0.4.0
[0.3.0]: https://github.com/nomoron28/lumina/releases/tag/v0.3.0
[0.2.0]: https://github.com/nomoron28/lumina/releases/tag/v0.2.0
[0.1.1]: https://github.com/nomoron28/lumina/releases/tag/v0.1.1
[0.1.0]: https://github.com/nomoron28/lumina/releases/tag/v0.1.0
