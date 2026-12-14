# Getting started

## Install

Download from the [latest release](https://github.com/prof-javad/NovaMedia/releases/latest):

- **`NovaMedia-<version>-win-x64-setup.exe`**: a per-user installer. It needs no administrator rights and defaults to `%LOCALAPPDATA%\Programs\Nova Media` (you can change the folder during setup). Uninstalling asks whether to keep your library and settings.
- **`NovaMedia-<version>-win-x64-portable.zip`**: unzip anywhere (extracts cleanly into a `Nova Media` folder). A file named `portable.txt` sits next to `NovaMedia.exe`, keeping everything (settings, library, artwork cache) in a `data` folder beside it.

Requirements: Windows 10 version 1809 or newer, 64-bit. The .NET 10 runtime, `libmpv`, and the offline Vosk voice model are included in both.

The installer is not code-signed yet. Windows SmartScreen will say "Windows protected your PC": choose **More info**, then **Run anyway**. Each release lists SHA-256 checksums in `SHA256SUMS.txt`.

## First run

**Quick Setup** (also reachable anytime from the menu button at the right end of the top bar) offers five optional steps:

1. **Library:** Choose the folder or network share (`\\nas\media`) where your films and shows live. Nova Media only reads it.
2. **Player:** Use the built-in `libmpv` player or pick an auto-detected external player (with **Browse...** if needed).
3. **Voice:** Optionally enable 100% offline voice control (`Nova ...`), pick your microphone, and choose Push-to-Talk or Open listening.
4. **Keys & Subtitles:** Paste optional free keys for artwork, ratings, and subtitles (TMDB, OMDb, OpenSubtitles, Subsource), choose your subtitle source and languages, and press **Test**.
5. **Theme:** Pick Dark, Light, **Neon Aurora**, or Match Windows.

Nova Media then scans the folder. Movies and shows are told apart from file names such as `Movie Name (2014).mkv` and `Show Name S02E05.mkv`; nested folders are fine.

## Keys for artwork, ratings and subtitles

The services Nova Media uses are free but ask each user for their own key, so none is bundled. Add them in Quick Setup, or later in **Settings, Accounts**:

| Service | What you get | Key |
|---|---|---|
| TMDB | posters, backdrops, summaries, cast, episode stills | <https://www.themoviedb.org/settings/api> |
| OMDb | IMDb and Rotten Tomatoes scores | <https://www.omdbapi.com/apikey.aspx> |
| OpenSubtitles | subtitle search and download | <https://www.opensubtitles.com/en/consumers> |
| Subsource | subtitle search and download | <https://subsource.net/> |
| Trakt | two-way watched status; sign in with a device code | <https://trakt.tv/oauth/applications> (client id) |

Paste the key, and Lumina fills in what is missing the next time it scans (or choose **Refresh metadata** on the Folders page). Keys are stored in `config.json` on your computer.

## Playing something

- Double-click a poster, or press **Play** on a details page. Lumina resumes where you left off.
- **Open file** and **Open stream** (Ctrl+U, a web address) on the Home page play anything without adding it to the library.
- Right-click a video in Explorer, **Open with Lumina**, or make it the default player from **Settings, General, Windows**.
- From a command prompt: `Lumina.exe movie.mkv --fullscreen --start-time=95 --sub-file=movie.en.srt --paused`.

Next: the [user guide](user-guide.md) and the [shortcut list](shortcuts.md).
