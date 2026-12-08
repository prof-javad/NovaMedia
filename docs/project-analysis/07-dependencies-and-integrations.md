# 07 — External Dependencies & Integrations

## 1. NuGet & Native Dependencies

| Dependency | Version | Purpose | Where Used | Essential / Optional | License | Replacement / Extension Notes |
|---|---|---|---|---|---|---|
| **.NET 10 / WPF** | `net10.0-windows` (`10.0.404` SDK verified) | Application runtime & desktop UI framework | Entire `src/Lumina` | Essential | MIT | Coupled to Windows via WPF & Win32 P/Invokes |
| **Microsoft.Data.Sqlite** | `10.*` | Embedded SQLite ADO.NET provider & SQLitePCLRaw | `Library/Db.cs` | Essential | MIT / Public Domain | Encapsulated inside static `Db` class |
| **WPF-UI** (`lepoco/wpfui`) | `4.2.0` | `FluentWindow`, `TitleBar`, `SymbolIcon`, `PasswordBox`, `Button`/`TextBox` base styles | `App.xaml`, `MainWindow.xaml`, `SettingsView.cs`, dialogs | Essential (current UI) | MIT | Would be replaced or reworked if adopting a new UI design system |
| **libmpv (`libmpv-2.dll`)** | x64 external binary (not in repo) | Video/audio decoding, D3D11/HDR rendering, Lua OSC host, `FileProbe`, `Thumbnails` | `Player/Mpv.cs`, `Library/FileProbe.cs`, `Player/Thumbnails.cs` | Essential for playback; app builds/browses without it | GPL-2.0+ or LGPL-2.1+ (shipped builds are GPL) | Isolated behind `Mpv.cs`, though `lumina-osc.lua` depends on mpv's Lua/ASS API |
| **Garet Font (`Garet-Book.ttf`, `Garet-Heavy.ttf`)** | Spacetype Free EULA v1.0 (not in repo) | Display/body UI typography & mpv OSD font | `Tokens.xaml`, `AppFonts.cs`, `make_brand.py` | Optional (falls back to `Segoe UI`) | Spacetype EULA (embeddable in apps; no standalone redistribution) | Replace with an open-licensed font (e.g., Inter, Plus Jakarta Sans) during rebrand |
| **xUnit / Microsoft.NET.Test.Sdk / coverlet.collector** | `2.5.3` / `17.8.0` / `6.0.0` | Unit & headless integration test framework | `tests/Lumina.Tests` | Dev/Test only | Apache-2.0 / MIT | — |
| **Inno Setup 6** | External Windows tool | Produces per-user/all-users setup `.exe` | `installer/Lumina.iss`, `scripts/package.ps1` | Packaging only | Inno Setup License | Can be replaced with WiX/MSIX if needed |
| **FFmpeg** | External (`C:\ffmpeg\bin` or `LUMINA_FFMPEG`) | Generates test media fixtures | `scripts/make-fixtures.ps1` | Dev/Test only | GPL/LGPL | Not shipped with Lumina (only bundled inside `libmpv-2.dll` builds) |

---

## 2. External Web Service Integrations

All web integrations are optional and disabled/skipped when keys are unconfigured (or when `privacy.fetchArtwork` / `privacy.scrobble` is off).

### A. TMDB (`Metadata/Tmdb.cs`, `Metadata/MetadataLanguage.cs`)
- **Base URLs**: `https://api.themoviedb.org/3/` with automatic failover to `https://api.tmdb.org/3/` on `HttpRequestException` or `TaskCanceledException` (`LUMINA_TMDB_API`, `LUMINA_TMDB_HOSTS`, `LUMINA_TMDB_TIMEOUT_MS` overrides; 10s connect / 30s request timeout).
- **Image CDN**: `https://image.tmdb.org/t/p/` (`LUMINA_TMDB_IMG`): sizes `w342` (picker `w92`), `w780` (backdrop), `w500` (logo), `w300` (still), `w185` (cast).
- **Auth**: Supports v3 32-char `api_key` query parameter OR v4 Bearer JWT (`key.Length > 40`).
- **Endpoints Used**: `configuration`, `search/movie`, `search/tv`, `tv/{id}`, `tv/{id}/season/{season}`, `movie/{id}` (with `append_to_response=credits,images,content_ratings/release_dates,external_ids`), `person/{id}`.
- **Resilience & Gaps**: Retries `429` once (`RetryAfter` or 2s); falls back to `en-US` for missing translations. Always selects `results[0]` on initial auto-match and re-queries 404 seasons on subsequent scans (`ponytail` comments in `Tmdb.cs:26,328`).

### B. OMDb (`Metadata/TitleDetail.cs`)
- **Base URL**: `https://www.omdbapi.com/?i={imdbId}&apikey={key}` (`LUMINA_OMDB_API` override, 20s timeout; Ping verifies `tt0111161`).
- **Behavior**: Extracts IMDb and Rotten Tomatoes scores into `meta.ratings` JSON (`{}` cached to prevent re-querying titles without ratings). No 429 retry logic.

### C. OpenSubtitles REST API v1 (`Subtitles/OpenSubtitles.cs`, `Subtitles/BulkSubtitles.cs`)
- **Base URL**: `https://api.opensubtitles.com/api/v1/` (`LUMINA_OPENSUBTITLES_API` override, 30s timeout, `User-Agent: Lumina v0.1`).
- **Auth**: `Api-Key` header (`Config.OpenSubtitlesKey`).
- **Workflow**: Computes 64-bit OpenSubtitles moviehash (first+last 64 KiB + file size) → `GET subtitles?...` (sorted lowercase `CanonicalQuery` to avoid 301) → ranks by language, hash match, human, trusted, non-HI → `POST download` → downloads `.srt` to `AppPaths.Cache\subs\{file_id}.srt`. Retries `429` once (`RetryAfter` or 1.5s). `BulkSubtitles` stops on 401/403, 406 daily quota, or 3 consecutive failures.

### D. Trakt.tv API v2 (`Sync/Trakt.cs`, `Sync/TraktMerge.cs`, `Sync/TraktConnectWindow.xaml.cs`)
- **Base URL**: `https://api.trakt.tv/` (`LUMINA_TRAKT_API` override, `trakt-api-version: 2`, `User-Agent: Lumina/0.1`).
- **Auth**: OAuth 2.0 Device Flow (`POST oauth/device/code`, validates activation URL host is `trakt.tv`/`www.trakt.tv`, polls `POST oauth/device/token`), auto-refreshes tokens within 60s of expiry or on `401`.
- **Operations**: `POST scrobble/start`, `POST scrobble/stop`, `GET sync/watched/movies`, `GET sync/watched/shows`, `GET sync/playback`, `POST sync/history`, `POST sync/history/remove`. `TraktMerge` resolves conflicts using sticky watched status unless `local.UnwatchedAt >= remote.WatchedAt`.

### E. GitHub Releases & Issues (`Updates/UpdateCheck.cs`, `Diagnostics/Report.cs`)
- **Update Feed**: `https://github.com/nomoron28/lumina/releases/latest/download/latest.json` (`LUMINA_UPDATE_FEED` override). Enforces `https://` (loopback `http://` for tests), same-host download URL, `64 KB` feed limit, `600 MB` installer limit, byte-size and SHA-256 verification.
- **Issue Reporting**: Opens `https://github.com/nomoron28/lumina/issues/new` with prefilled OS/version body; copies redacted log tail to clipboard.

### F. Network Stream Probing (`Network/StreamProbe.cs`)
- Performs HTTP/HTTPS `GET` (`Range: bytes=0-0`, 6s connect / 8s total timeout), honoring `network.proxy`, `CredentialStore` Basic auth, and `network.verifyTls`.

---

## 3. Security & Credential Storage Summary

- **No Baked Keys in Public Builds**: Optional `secrets.local.json` embeds as `Lumina.baked-keys.json`, stripped by `-NoKeys` (`NoBakedKeys=true`) in official releases.
- **Plaintext Secrets**: User API keys (`tmdbKey`, `omdbKey`, `openSubtitlesKey`, `traktClientId`, `traktClientSecret`) reside in plaintext `config.json`; Trakt OAuth tokens (`trakt.access`, `trakt.refresh`) reside in plaintext SQLite `kv`.
- **Encrypted / OS-Protected Secrets**:
  - Server/SMB logins use Windows Credential Manager (`CredentialStore.cs` via `advapi32.dll`, NOT `ProtectedData`/DPAPI).
  - Parental PIN uses PBKDF2-SHA256 (`120,000` iterations, 16-byte random salt, `FixedTimeEquals`).
  - `Report.Redact()` strips secrets, drive/UNC paths, and Windows usernames from clipboard bug reports.
