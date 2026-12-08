# 11 — Future Development Guide

This guide outlines a safe, pragmatic engineering strategy for evolving Lumina into a redesigned, rebranded, and architecturally clean Windows media application while preserving its existing 1,241-test baseline and working playback engine.

---

## 1. Recommended Development Approach

1. **Preserve the Pure-Logic Core**: Modules like `NameParser`, `Scanner`, `LibraryEntry`, `SmartPlaylists`, `Collections`, `SkipMarks`, `AudioFx`, `Shortcuts`, `MiniGeometry`, `Thumbnails`, `ExternalPlayer`, `TraktMerge`, and `OpenSubtitles` are already cleanly factored and heavily unit-tested. Keep them intact while refactoring the shell around them.
2. **Treat `Catalog.cs` as an Architectural Asset**: Keep the single-source-of-truth pattern for settings ([Catalog.cs](../../src/Lumina/Settings/Catalog.cs)), even when rebuilding the Settings UI in XAML.
3. **Keep the `gate.ps1` / `dotnet test` Green at Every Step**: Run `dotnet test` after every incremental change; tests redirect storage via `LUMINA_*` environment variables and never touch real user data.
4. **Decide Early on Airspace Strategy**:
   - **Option A (Low Risk / Recommended First)**: Keep `MpvHost` (`HwndHost`) + `lumina-osc.lua` for video playback while completely redesigning the WPF browse shell (`Home`, `Library`, `Details`, `Folders`, `Playlists`, `Settings`). Restyle `lumina-osc.lua` colors/typography/layout to match the new brand.
   - **Option B (High Effort / Optional Later)**: Replace `HwndHost` + ASS Lua OSC with Direct3D texture sharing (`mpv_render_context` / `D3DImage`) so WPF XAML overlays can sit directly on top of video. Only pursue Option B if native WPF playback overlays are strictly required and GPU interop performance at 4K/HDR is benchmarked.

---

## 2. Safe Modification Boundaries vs. Tightly Coupled Areas

### Safe to Modify / Extract Independently
- **Theme & Brand Assets**: `replica/design/tokens.json` → regenerate `Tokens.xaml` & `Palette.g.cs` via `build_wpf.py`, replace `assets/brand/*`, `BrandMark.xaml`, and `Assets/Fonts/*` (remember `AppFonts.cs` & `Lumina.csproj`).
- **Standalone Domain Helpers**: `AudioFx.cs`, `NameParser.cs`, `SmartPlaylists.cs`, `Shortcuts.cs`, `ExternalPlayer.cs`, `TitleDetail.cs`.
- **Installer & Packaging**: `installer/Lumina.iss`, `bucket/`, `packaging/`.

### High-Coupling Zones Requiring Extra Care
- **[MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) (3,330 lines)**: Every browse page, dialog, and playback state transition shares private fields here. Do not add new features directly into `MainWindow.xaml.cs`—extract controllers/ViewModels incrementally instead.
- **C# ↔ Lua Contract (`MainWindow` / `Mpv` / `input.conf` / `lumina-osc.lua`)**: Renaming any `lumina-*` script-message, `user-data/lumina/*` property, or `Shortcuts.Actions` ID breaks playback controls and `ControllerLuaTests` / `e2e.ps1` unless all four places are updated together.
- **[Db.cs](../../src/Lumina/Library/Db.cs) Migrations**: Schema changes must **always** be appended to `Db.Migrations` (next version = `14`), never editing v1–v13 migrations retroactively. Any PRAGMA changes (`WAL`, `foreign_keys=ON`) must account for pre-migration backups and legacy orphaned rows.
- **`SmoothScroll.cs` & `ScrollForward.cs`**: Mouse wheel and touch scrolling across nested `ListBox` / `ScrollViewer` elements depend on these attached behaviors; test thoroughly if changing page templates.

---

## 3. Recommended Implementation Order

### Phase 1: Rebranding & Identity Cutover
1. Establish new product name, GitHub repository URL, AppId GUID (decide upgrade vs side-by-side), AUMID, and open-licensed typeface.
2. Update `Lumina.csproj`, `AppInfo.cs`, `AppPaths.cs` (add optional one-time data migration if importing from `%APPDATA%\Lumina`), `FileAssociations.cs`, `StartWithWindows.cs`, `CredentialStore.cs`, `Catalog.cs` (`updates.feedUrl`), `Report.cs`, and `Lumina.iss`.
3. Replace icons, splash screen, tray icons, `BrandMark.xaml`, and `tokens.json` palette.

### Phase 2: Architectural Foundation (Before Major UI Rewrite)
1. **Database Hardening**: Enable `WAL` mode and `busy_timeout`, add missing secondary indexes (`media(tmdb_id)`, `ep(tmdb_id)`), and convert `Db` into an injectable repository/service interface (`ILibraryRepository`) with async methods so UI threads never block on SQLite.
2. **DI & Navigation Shell**: Add `Microsoft.Extensions.DependencyInjection` in `App.xaml.cs`; extract `NavigationService`, `PlaybackCoordinator`, `LibraryService`, and `DialogService` out of `MainWindow.xaml.cs`.
3. **Security Hardening**: Encrypt API keys and Trakt OAuth tokens at rest using Windows DPAPI or `CredentialStore`, and handle portable-mode updates cleanly in `UpdateCheck.cs`.

### Phase 3: UI Redesign (MVVM + XAML)
1. Break the 6 monolithic panels in `MainWindow.xaml` into dedicated XAML `Page`/`UserControl` + `ViewModel` pairs (`HomeView`, `LibraryView`, `DetailsView`, `FoldersView`, `PlaylistsView`, `SettingsView`).
2. Replace `JustifiedWrapPanel` / non-virtualized `StackPanel` with a virtualizing panel (`VirtualizingStackPanel` / virtualized wrap panel) for large-library scalability.
3. Convert imperative forms (`SettingsView.cs`, `EditDetailsForm.cs`, `SmartPlaylistForm.cs`) to XAML templates.
4. Update `lumina-osc.lua` visual tokens/accent/fonts to match the redesigned shell.

### Phase 4: New Features
- Build new capabilities (e.g., server integrations, enhanced metadata matching, profile switching, or playback enhancements) on top of the extracted ViewModels and service interfaces, adding unit/headless tests alongside each feature.
