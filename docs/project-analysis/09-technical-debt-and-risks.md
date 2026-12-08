# 09 — Technical Debt & Future Development Risks

| ID | Issue | Priority | Primary Evidence |
|---|---|---|---|
| TD-01 | `MainWindow.xaml.cs` monolithic god class (3,330 lines) | `HIGH` | [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) |
| TD-02 | Zero MVVM / DI abstractions & static data/service coupling | `HIGH` | [Db.cs](../../src/Lumina/Library/Db.cs), [App.xaml.cs](../../src/Lumina/App.xaml.cs), `MainWindow.xaml.cs` |
| TD-03 | Missing SQLite `PRAGMA` settings (`WAL`, `busy_timeout`, `foreign_keys`) | `HIGH` | `Db.Open()` in [Db.cs](../../src/Lumina/Library/Db.cs) |
| TD-04 | Plaintext API keys & OAuth tokens in `config.json` and SQLite `kv` | `HIGH` | [Config.cs](../../src/Lumina/Metadata/Config.cs), [Trakt.cs](../../src/Lumina/Sync/Trakt.cs) |
| TD-05 | Non-virtualized `JustifiedWrapPanel` & `StackPanel` in `LibraryPage` | `MEDIUM` | [MainWindow.xaml](../../src/Lumina/MainWindow.xaml), [JustifiedWrapPanel.cs](../../src/Lumina/Ui/JustifiedWrapPanel.cs), [Templates.xaml](../../src/Lumina/Theme/Templates.xaml) |
| TD-06 | Synchronous `Db.*` and `mpv` polling on WPF UI thread | `MEDIUM` | `MainWindow.Refresh`, `ShowItemMenu`, `PlayerMirror.cs`, `UpdateTaskbar` |
| TD-07 | Fragile string-based C# ↔ Lua IPC & `lumina-osc.lua` complexity (2,516 lines) | `MEDIUM` | [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) |
| TD-08 | `Mpv` + `MpvHost` full teardown/recreation on every file transition | `MEDIUM` | `MainWindow.Play` / `StopPlayback` in [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) |
| TD-09 | Imperative C# UI construction & `XamlReader.Parse` | `MEDIUM` | [SettingsView.cs](../../src/Lumina/Settings/SettingsView.cs), [EditDetailsForm.cs](../../src/Lumina/Ui/EditDetailsForm.cs), [SmartPlaylistForm.cs](../../src/Lumina/Ui/SmartPlaylistForm.cs) |
| TD-10 | Portable mode in-app updater downloads Inno `.exe` installer | `MEDIUM` | [UpdateCheck.cs](../../src/Lumina/Updates/UpdateCheck.cs), [AppPaths.cs](../../src/Lumina/Windows/AppPaths.cs) |
| TD-11 | TMDB auto-match blind `results[0]` & uncached 404 seasons (`ponytail` markers) | `LOW` | [Tmdb.cs](../../src/Lumina/Metadata/Tmdb.cs) (`:26`, `:328`), [OpenSubtitles.cs](../../src/Lumina/Subtitles/OpenSubtitles.cs) (`:210`) |
| TD-12 | Dead XAML/code (`Tiles` UniformGrid, `FindSubs`), `TrayIcon` GDI handle leak, minor CS8602 warning | `LOW` | `MainWindow.xaml:250`, `MainWindow.xaml.cs:2305`, `TrayIcon.cs`, `Tmdb.cs:139` |

---

## Detailed Findings & Recommendations

### HIGH Priority

1. **God-Class Centralization (`MainWindow.xaml.cs`, 3,330 lines) & Lack of MVVM/DI**
   - **Evidence**: `MainWindow.xaml.cs` directly calls static `Db`, `Tmdb`, `Trakt`, `OpenSubtitles`, `AppSettings`, `Config`, `LockStore`, `CredentialStore`, Win32 APIs, and constructs dialogs/menus inline. Zero ViewModels exist.
   - **Impact**: High risk of regressions during UI redesign; impossible to test `MainWindow` navigation/state logic without spinning up full WPF/E2E mouse automation (`e2e.ps1`).
   - **Suggested Improvement**: Introduce an explicit DI container (`Microsoft.Extensions.DependencyInjection`), split `MainWindow` into dedicated `Page`/ViewModel pairs (`HomeViewModel`, `LibraryViewModel`, `DetailsViewModel`, `FoldersViewModel`, `PlaylistsViewModel`, `SettingsViewModel`), and wrap `Db`/`Mpv`/`Tmdb`/`Trakt` behind interfaces.

2. **Missing SQLite `PRAGMA`s (`journal_mode=WAL`, `busy_timeout`, `foreign_keys`)**
   - **Evidence**: `Db.Open()` ([Db.cs](../../src/Lumina/Library/Db.cs)) opens `SqliteConnection` with no `PRAGMA` commands. DDL declares `ON DELETE CASCADE`, which is silently ignored by SQLite when `foreign_keys=OFF`. No secondary indexes exist outside `bookmarks_path`.
   - **Impact**: Concurrent writes from `Scanner`, `Tmdb.FillAsync`, `FileProbe`, and UI `SaveProgress` risk `SQLITE_BUSY` errors; orphaned child rows could occur if any manual delete path is missed.
   - **Suggested Improvement**: Enable `PRAGMA journal_mode=WAL;` on `Db.Init()`, `PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;` in `Db.Open()`, add a cleanup migration before enabling `foreign_keys=ON` on existing DBs, use SQLite Online Backup API for pre-migration backups, and add indexes on `media(tmdb_id)` and `ep(tmdb_id)`.

3. **Plaintext API Keys & OAuth Tokens**
   - **Evidence**: [Config.cs](../../src/Lumina/Metadata/Config.cs) persists `tmdbKey`, `omdbKey`, `openSubtitlesKey`, `traktClientId`, and `traktClientSecret` in plaintext `config.json`. [Trakt.cs](../../src/Lumina/Sync/Trakt.cs) stores `trakt.access` and `trakt.refresh` in plaintext SQLite `kv`.
   - **Impact**: Any local process or backup exposing `%APPDATA%\Lumina` exposes user tokens/keys (whereas server passwords properly use `CredentialStore`).
   - **Suggested Improvement**: Encrypt sensitive tokens/keys using Windows DPAPI (`ProtectedData`) or `CredentialStore`, with a transparent one-time upgrade migration.

---

### MEDIUM Priority

4. **UI Virtualization Gaps & UI-Thread Synchronous Work**
   - **Evidence**: `LibGrid` uses non-virtualizing `JustifiedWrapPanel` and `LibList` uses `StackPanel` inside `LibraryPage` `ScrollViewer`. `MainWindow` calls `Db.*` synchronously on UI thread (e.g., `ShowItemMenu` calls `Db.List()`). `SettingsView.Rebuild()` rebuilds all rows on every search keystroke without debouncing. `PlayerMirror` polls 10+ mpv properties every 400 ms on the UI thread.
   - **Impact**: Layout/memory degradation on libraries with thousands of items and micro-stutters during browsing or playback.
   - **Suggested Improvement**: Implement virtualization (or custom `VirtualizingPanel` for justified wrap), move `Db` reads off the UI thread (`async`/`Task.Run`), and debounce `SettingsView` search.

5. **`lumina-osc.lua` Monolith & Per-File `Mpv` Recreation**
   - **Evidence**: `lumina-osc.lua` (2,516 lines) combines 4 UI themes, ASS vector drawing, state machine, and test IPC. `MainWindow.Play` tears down `Mpv` + `MpvHost` on every track change.
   - **Impact**: Brief flash/re-init delay between playlist episodes, complex C#↔Lua resync (`lumina-queue`, `lumina-segments`, `lumina-fx-state`), and hard-to-maintain stringly typed IPC messages.
   - **Suggested Improvement**: Reuse a single `Mpv`/`MpvHost` instance across queue items (`loadfile` replace) and formalize a typed C# ↔ Lua JSON message envelope / modular Lua files (`require`).

6. **Imperative C# UI Construction & `XamlReader.Parse`**
   - **Evidence**: [SettingsView.cs](../../src/Lumina/Settings/SettingsView.cs), [EditDetailsForm.cs](../../src/Lumina/Ui/EditDetailsForm.cs), [SmartPlaylistForm.cs](../../src/Lumina/Ui/SmartPlaylistForm.cs), and `MainWindow` dialog helpers construct WPF trees in C#.
   - **Impact**: Harder to style, preview, and redesign visually in XAML.
   - **Suggested Improvement**: Convert to XAML `UserControl`s / `DataTemplateSelector`s bound to ViewModels during the UI redesign.

7. **Portable Self-Update Mismatch**
   - **Evidence**: [UpdateCheck.cs](../../src/Lumina/Updates/UpdateCheck.cs) and `scripts/package.ps1` `latest.json` only handle the Inno Setup `.exe`, ignoring `AppPaths.IsPortable`.
   - **Impact**: Running the in-app updater from a portable install launches a standard non-portable setup `.exe`.
   - **Suggested Improvement**: Include portable zip metadata in `latest.json` or disable/redirect in-app `.exe` auto-install when `AppPaths.IsPortable` is `true`.

---

### LOW Priority

8. **Explicit Code `ponytail` Markers & Dead Code**:
   - `Tmdb.cs:26` blindly takes `results[0]`; `Tmdb.cs:328` re-fetches 404 seasons on every scan; `OpenSubtitles.cs:210` title fallback can mis-match releases.
   - `MainWindow.xaml:250` (`Tiles` `UniformGrid`) is permanently `Collapsed`; `MainWindow.FindSubs` (`:2305`) appears unused; `TrayIcon` (`TrayIcon.cs`) does not call `DestroyIcon` on `_icon`; `Tmdb.cs:139` produces 1 `CS8602` compiler warning; `ContrastReportTests.cs` writes LF into a CRLF-tracked file (`docs/brand/contrast-report.md`).
9. **Missing Explicit AppUserModelID**: Relies on Windows implicit EXE AUMID for SMTC/JumpList; setting an explicit AUMID is cleaner when rebranding.
10. **No Test Coverage for `MainWindow` Browse State Without E2E**: Pure helpers have 1,241 unit/headless tests, while `MainWindow` logic is only exercised via brittle real-mouse `scripts/e2e.ps1`.
