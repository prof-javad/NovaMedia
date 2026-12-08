# 05 — Data Architecture & Database

## 1. Storage Mechanisms Overview

Lumina persists data across four distinct storage mechanisms:

| Mechanism | File / Target | Scope & Purpose | Path Resolution |
|---|---|---|---|
| **SQLite Database** | `lumina.db` | Media index, watch history, metadata/episodes/credits/persons, collections, playlists, smart playlists, overrides, skip marks, bookmarks, `kv` store | `LUMINA_DB` env var, else `%APPDATA%\Lumina\lumina.db` (or `<ProgramDir>\data\lumina.db` in portable mode) |
| **JSON Configuration** | `config.json` | Flat string key-value settings (omitting defaults) + plaintext API keys (`tmdbKey`, `omdbKey`, `openSubtitlesKey`, `traktClientId`, `traktClientSecret`) | `LUMINA_CONFIG` env var, else `%APPDATA%\Lumina\config.json` (or `<ProgramDir>\data\config.json`) |
| **Windows Credential Manager** | Generic & Domain Credentials | Server/stream HTTP/FTP logins (`Lumina:<origin>`) and SMB share credentials via `advapi32.dll` (`CredWriteW`/`CredReadW`) | `LUMINA_CRED_PREFIX` env var (default `"Lumina:"`) |
| **Local File Caches & User Art** | `art/`, `subs/`, `thumbs/`, `user-art/`, `fonts/`, `logs/` | TMDB images (`600 MB` LRU), downloaded `.srt` files, seek thumbnails (`300 MB` LRU), custom user artwork, extracted Garet TTFs, 14-day logs | `%LOCALAPPDATA%\Lumina` (cache/fonts) & `%APPDATA%\Lumina` (user-art/logs), or `<ProgramDir>\data[\cache]` |

---

## 2. SQLite Architecture (`Library/Db.cs`)

- **Driver**: `Microsoft.Data.Sqlite` (`10.*`).
- **Connection Lifecycle**: Static `Db.Open()` creates and opens a new `SqliteConnection($"Data Source={DbFile}")` per operation (`using var con = Open();`). No persistent singleton connection is kept.
- **PRAGMA Configuration**: **None.** Verified across the entire codebase that neither `Db.Open()` nor `Db.Init()` sets `PRAGMA journal_mode=WAL`, `PRAGMA busy_timeout`, or `PRAGMA foreign_keys=ON`.
  - Consequence: Although `ON DELETE CASCADE` is declared on `watch`, `playlist_items`, and `collection_items`, SQLite leaves `foreign_keys` `OFF` per connection by default. `Db.cs` manually deletes dependent rows inside `RemoveRoot`, `SyncRoot`, `Hide`, `DeleteCollection`, `SavePlaylist`, and `DeletePlaylist` to compensate.
- **Initialization & Schema Versioning**:
  - `Db.Init()` executes `CREATE TABLE IF NOT EXISTS` for the 6 base v1 tables, then calls `Db.Migrate()`.
  - Version is stored in `kv` under `key = 'schema_version'` (defaults to `1` if missing).
  - **Current Schema Version**: **`13`** (`Db.Migrations` contains 12 incremental steps, v2 through v13).
  - **Pre-Migration Backup**: Before executing pending migrations, `Db.Migrate()` calls `SqliteConnection.ClearAllPools()` and copies `lumina.db` to `lumina.db.bak-v{from}` (preserving an existing backup if already present). Each migration step runs inside an explicit `SqliteTransaction`.

---

## 3. Complete Database Schema (All 21 Tables)

### Core Library & Watch State (v1 + v3 + v10)
1. **`roots`**: `id INTEGER PRIMARY KEY`, `path TEXT UNIQUE NOT NULL` — Library root directories.
2. **`media`**: `id INTEGER PRIMARY KEY`, `path TEXT UNIQUE NOT NULL`, `kind TEXT NOT NULL` (`movie`/`show`), `title TEXT NOT NULL`, `year INTEGER`, `season INTEGER`, `episode INTEGER`, `tmdb_id INTEGER`, `duration_sec REAL`, `size INTEGER NOT NULL`, `mtime INTEGER NOT NULL`, `added_at INTEGER NOT NULL`.
3. **`watch`**: `media_id INTEGER PRIMARY KEY REFERENCES media(id) ON DELETE CASCADE`, `position_sec REAL NOT NULL`, `watched INTEGER NOT NULL`, `played_at INTEGER NOT NULL`, `trakt_synced_at INTEGER`, `unwatched_at INTEGER` *(added v3)*.
4. **`hidden`**: *(v3)* `path TEXT PRIMARY KEY` — Paths excluded from browse views.
5. **`kv`**: `key TEXT PRIMARY KEY`, `value TEXT` — General-purpose key-value store (schema version, auth tokens, caches, PIN, profiles).

### Metadata, Episodes, Credits & People (v1 + v4 + v10 + v11)
6. **`meta`**: `kind TEXT NOT NULL`, `tmdb_id INTEGER NOT NULL`, `title TEXT NOT NULL`, `overview TEXT`, `poster_path TEXT`, `backdrop_path TEXT`, `rating REAL`, `year INTEGER`, `PRIMARY KEY(kind, tmdb_id)`. Added in v4: `runtime INTEGER`, `certification TEXT`, `genres TEXT`, `tagline TEXT`, `logo_path TEXT`, `imdb_id TEXT`, `ratings TEXT`, `detail_at INTEGER`. Added in v10: `collection_id INTEGER`.
7. **`ep`**: `tmdb_id INTEGER NOT NULL`, `season INTEGER NOT NULL`, `episode INTEGER NOT NULL`, `name TEXT`, `overview TEXT`, `still_path TEXT`, `PRIMARY KEY(tmdb_id, season, episode)`. Added in v4: `air_date TEXT`, `runtime INTEGER`, `rating REAL`.
8. **`credits`**: *(v4 + v11)* `kind TEXT NOT NULL`, `tmdb_id INTEGER NOT NULL`, `pos INTEGER NOT NULL`, `person TEXT NOT NULL`, `role TEXT`, `photo_path TEXT`, `person_id INTEGER` *(v11)*, `PRIMARY KEY(kind, tmdb_id, pos)`.
9. **`person`**: *(v11)* `id INTEGER PRIMARY KEY`, `name TEXT NOT NULL`, `biography TEXT`, `birthday TEXT`, `birthplace TEXT`, `fetched_at INTEGER`.
10. **`tmdb_collections`**: *(v10)* `id INTEGER PRIMARY KEY`, `name TEXT NOT NULL`, `backdrop_path TEXT`, `hidden INTEGER NOT NULL DEFAULT 0`.

### User Organization, Playlists & Bookmarks (v2 + v4 + v5 + v8 + v13)
11. **`playlists`**: *(v2)* `id INTEGER PRIMARY KEY`, `name TEXT UNIQUE NOT NULL COLLATE NOCASE`, `created_at INTEGER NOT NULL`.
12. **`playlist_items`**: *(v2)* `playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE`, `pos INTEGER NOT NULL`, `path TEXT NOT NULL`, `title TEXT NOT NULL`, `PRIMARY KEY(playlist_id, pos)`.
13. **`smart_playlists`**: *(v13)* `id INTEGER PRIMARY KEY`, `name TEXT UNIQUE NOT NULL COLLATE NOCASE`, `rules TEXT NOT NULL` (JSON `SmartRules`), `created_at INTEGER NOT NULL`.
14. **`favourite`**: *(v4)* `kind TEXT NOT NULL`, `tmdb_id INTEGER NOT NULL`, `added_at INTEGER NOT NULL`, `PRIMARY KEY(kind, tmdb_id)`.
15. **`bookmarks`**: *(v5)* `id INTEGER PRIMARY KEY`, `path TEXT NOT NULL`, `position_sec REAL NOT NULL`, `label TEXT NOT NULL`, `created_at INTEGER NOT NULL`. *(Has the schema's only explicit secondary index: `CREATE INDEX bookmarks_path ON bookmarks(path)`.)*
16. **`collections`**: *(v8)* `id INTEGER PRIMARY KEY`, `name TEXT UNIQUE NOT NULL COLLATE NOCASE`, `created_at INTEGER NOT NULL`.
17. **`collection_items`**: *(v8)* `collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE`, `ref TEXT NOT NULL COLLATE NOCASE`, `added_at INTEGER NOT NULL`, `PRIMARY KEY(collection_id, ref)`.

### Overrides & Playback Marks (v6 + v7 + v9 + v12)
18. **`kind_override`**: *(v6)* `path TEXT PRIMARY KEY COLLATE NOCASE`, `kind TEXT NOT NULL`.
19. **`show_override`**: *(v7)* `path TEXT PRIMARY KEY COLLATE NOCASE`, `title TEXT NOT NULL`, `year INTEGER`, `season INTEGER NOT NULL`.
20. **`skip_marks`**: *(v9)* `scope TEXT NOT NULL COLLATE NOCASE` (`file:<path>`, `season:tmdb:<id>:<season>`, `season:title:<title>:<season>`), `kind TEXT NOT NULL` (`intro`, `recap`, `credits`), `start REAL`, `end_at REAL`, `PRIMARY KEY(scope, kind)`.
21. **`meta_override`**: *(v12)* `ref TEXT PRIMARY KEY COLLATE NOCASE` (`movie:tmdb:<id>`, `show:tmdb:<id>`, `movie:path:<path>`, `show:title:<title>`), `title TEXT`, `year INTEGER`, `overview TEXT`, `genres TEXT`, `poster TEXT`, `backdrop TEXT`.

---

## 4. Entity-Relationship Diagram

```mermaid
erDiagram
    roots ||--o{ media : "scanned from (prefix match)"
    media ||--o| watch : "has progress"
    meta ||--o{ media : "matched via (kind, tmdb_id)"
    meta ||--o{ ep : "has episodes (tmdb_id)"
    meta ||--o{ credits : "has cast (kind, tmdb_id)"
    person ||--o{ credits : "person_id"
    tmdb_collections ||--o{ meta : "collection_id"
    meta ||--o| favourite : "starred (kind, tmdb_id)"
    playlists ||--o{ playlist_items : "contains"
    collections ||--o{ collection_items : "contains ref"
    media ||--o{ bookmarks : "path"
    media ||--o| hidden : "path"
    media ||--o| kind_override : "path"
    media ||--o| show_override : "path"
    media ||--o| meta_override : "ref"
    media ||--o{ skip_marks : "scope"
```

---

## 5. Active `kv` Store Keys

| Key Pattern | Owner Module | Contents |
|---|---|---|
| `schema_version` | `Db.cs` | Integer `1`–`13` |
| `parse_v` | `Scanner.cs` | Parser version (`"4"`) triggering one-time re-parse |
| `last_scan` | `MainWindow.xaml.cs` | Unix timestamp of last scan |
| `meta_language` / `episodes_stale` | `Tmdb.cs` | Tracks language changes to refresh episode metadata |
| `alias:{kind}\|{title}\|{year}` | `Db.cs` | Maps parsed title/year to `tmdb_id` for fast rematch sharing |
| `parental_pin` / `parental_folders` | `ParentalLock.cs` | PBKDF2-SHA256 PIN hash (`salt:hash`) and JSON list of locked root paths |
| `spec:{fullPath}\|{size}\|{mtime}` | `FileProbe.cs` | Cached JSON `FileSpec` (codecs, HDR, channels, audio languages) |
| `sub:{hashOrPath}:{langs}` | `OpenSubtitles.cs` | Cached local `.srt` path |
| `substyle:{sha1_16}` | `SubStyle.cs` | Per-file subtitle `(Delay, Scale, Position)` JSON |
| `trakt.access`, `trakt.refresh`, `trakt.expires` | `Trakt.cs` | Plaintext OAuth bearer token, refresh token, expiry timestamp |
| `profiles`, `profile_undo` | `Profiles.cs` | Custom playback profile JSON list and single-level Undo snapshot |
| `recent_files`, `recent_streams` | `MainWindow.xaml.cs` | MRU local files and stream URLs |
| `update_last_check` | `MainWindow.xaml.cs` | Timestamp throttling daily startup update checks |

---

## 6. Configuration, Backups, Cache & Migration Considerations

- **`config.json` Persistence (`Metadata/Config.cs`)**:
  - Uses `(Path, LastWriteTimeUtc, Length)` stamp check to serve cached snapshots without reparsing JSON.
  - Writes atomically (`config.json.tmp` → `File.Move(..., overwrite: true)`). If existing `config.json` is malformed JSON, saves `config.json.bak` before overwriting.
  - Only non-default settings (per `Catalog.All`) and user API keys are written.
- **Cache Limits**:
  - TMDB artwork (`Db.ArtDir`): trimmed LRU-by-`LastWriteTimeUtc` to **600 MB** (`Tmdb.ArtLimitBytes`).
  - Seek thumbnails (`Thumbnails.Dir`): trimmed LRU to **300 MB** (`Thumbnails.LimitBytes`).
  - User custom artwork (`Db.UserArtDir`): garbage-collected by `Db.CleanUserArt()`.
- **Backup & Recovery**:
  - Automatic pre-migration SQLite copies (`lumina.db.bak-v{N}`). No scheduled user-facing database backup/export feature exists yet.
- **Future Data Migration Concerns**:
  1. **Enabling `PRAGMA foreign_keys=ON` or `WAL`**: Must be audited carefully because `ON DELETE CASCADE` has never executed at runtime; legacy orphaned rows could exist in older user DBs, and WAL introduces `-wal`/`-shm` files that affect `lumina.db` file copying in `Migrate()` unless checkpointed or backed up via SQLite Backup API.
  2. **Lack of Secondary Indexes**: `media(tmdb_id)`, `media(kind, title)`, `ep(tmdb_id)`, and `playlist_items(path)` have no indexes beyond `PRIMARY KEY` / `UNIQUE`. Adding indexes will benefit large libraries.
  3. **Plaintext Secrets in `config.json` and `kv`**: Moving Trakt tokens and API keys to encrypted storage (DPAPI / Windows Credential Manager) will require a one-time secret migration on upgrade.
  4. **Path Rebranding**: Moving `%APPDATA%\Lumina` → a new brand folder will require an automatic first-launch migration/copy step (see [10-rebranding-impact-analysis.md](10-rebranding-impact-analysis.md)).
