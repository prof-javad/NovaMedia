# 02 — Software Architecture

## 1. Architectural Pattern & Assessment

Lumina is implemented as a **monolithic WPF desktop application using a Transaction Script / Code-Behind pattern** paired with **static domain/data modules** and an **embedded native playback engine**.

- **No MVVM**: There are **0 ViewModels** and **0 `ICommand` implementations** in `src/Lumina`. Only `MetadataPicker.Row` ([MetadataPicker.xaml.cs](../../src/Lumina/Ui/MetadataPicker.xaml.cs)) implements `INotifyPropertyChanged` (to update poster thumbnails asynchronously). XAML templates bind directly to immutable records (`LibraryEntry`, `MediaItem`, `GenreTile`, `CastCard`, `PlaylistRow`, `FolderRow`).
- **No Dependency Injection (DI) Container**: There is no `IServiceCollection` or IoC container. Application startup (`App.xaml.cs`) and main window setup (`MainWindow.xaml.cs`) instantiate objects directly and call static singletons/utilities.
- **God-Object Centralization**: [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) (**3,330 lines**) serves simultaneously as the root shell, navigation router, page controller for all 6 browse views, context-menu builder, modal dialog orchestrator, playback session manager, and IPC dispatcher.
- **Imperative Dynamic UI**: Several views and dialogs are constructed purely in C# code (`SettingsView.cs`, `EditDetailsForm.cs`, `SmartPlaylistForm.cs`, `PlayerMirror.cs`, `SeekPreview.cs`, and `MainWindow` modal helpers) rather than XAML.

## 2. Application Layers & Module Map

```mermaid
flowchart TB
    subgraph Presentation["Presentation Layer (WPF + Lua/ASS)"]
        App["App.xaml.cs (Startup & SingleInstance)"]
        MW["MainWindow.xaml / .cs (3,330 lines)"]
        Modals["Dialogs & Forms (ConfirmDialog, WelcomeWindow, MetadataPicker, TraktConnectWindow, SeekPreview)"]
        UIHelpers["Ui Helpers (Shelf, JustifiedWrapPanel, PlayerMirror, SmoothScroll, SettingsView)"]
        Theme["Theme System (ThemeManager, Tokens.xaml, Controls.xaml, Templates.xaml)"]
        LuaOSC["scripts/lumina-osc.lua (2,516 lines, ASS OSD)"]
    end

    subgraph Playback["Playback & Media Layer"]
        MpvHost["MpvHost (Win32 Child HwndHost)"]
        Mpv["Mpv (libmpv-2.dll P/Invoke + Event Pump)"]
        PlayHelpers["AudioFx, Shortcuts, Fullscreen, Thumbnails, Recorder, SleepTimer, ExternalPlayer"]
    end

    subgraph DomainServices["Domain & Integration Services (Static / Utility)"]
        Lib["Library (Scanner, NameParser, Collections, SmartPlaylists, ParentalLock, PlaybackQueue, SkipMarks)"]
        Meta["Metadata & Sync (Tmdb, TitleDetail/OMDb, OpenSubtitles, BulkSubtitles, Trakt, StreamProbe)"]
        Sys["System & Updates (Settings/Catalog, AppSettings, Profiles, UpdateCheck, Diagnostics/Log, Windows/*)"]
    end

    subgraph Persistence["Persistence & OS Layer"]
        SQLite["Db.cs -> SQLite (lumina.db, 21 tables)"]
        Json["Config.cs -> config.json"]
        CredMan["CredentialStore -> Win32 Advapi32 CredMan"]
        FS["Local Cache & User Art (%LOCALAPPDATA%\\Lumina)"]
        Native["libmpv-2.dll & Win32 APIs (Registry, Shell, DWM)"]
    end

    App --> MW
    MW --> Modals
    MW --> UIHelpers
    MW --> Theme
    MW --> MpvHost
    MW --> Mpv
    MW --> PlayHelpers
    MW --> Lib
    MW --> Meta
    MW --> Sys
    Mpv <-->|"script-message / observe_property"| LuaOSC
    Mpv --> Native
    MpvHost --> Native
    Lib --> SQLite
    Lib --> FS
    Meta --> SQLite
    Meta --> Json
    Sys --> Json
    Sys --> SQLite
    Sys --> CredMan
    Sys --> Native
```

### Layer Responsibilities

1. **Presentation Layer**:
   - `MainWindow` hosts a horizontal `TopBar` (logo, section pills, search, overflow menu), a `Pages` container switching between 6 page `Visibility` states, a `Stage` container hosting `MpvHost`, and an invisible `MirrorHost` hosting `PlayerMirror` for UI Automation / screen readers.
   - `ThemeManager` ([ThemeManager.cs](../../src/Lumina/Theme/ThemeManager.cs)) swaps WPF-UI themes and mutates `SolidColorBrush` resources at runtime using `Palette.g.cs` and `Accent.cs`.
   - `lumina-osc.lua` draws all playback controls, menus, panels, toasts, and skip prompts directly into mpv's OSD layer.
2. **Domain & Service Layer**:
   - Implemented predominantly as **static classes** (`Scanner`, `Tmdb`, `Trakt`, `OpenSubtitles`, `AppSettings`, `Config`, `LockStore`, `Profiles`, `UpdateCheck`, `Log`).
   - Exceptions using instance state: `PlaybackSession`, `PlaybackQueue`, `SleepTimer`, `Fullscreen`, `TaskbarReveal`, `MouseForwarder`, `TrayIcon`, `CredentialStore`, `AttemptLimiter`, `ExternalPlayer.Session`, and `Mpv`.
3. **Data Access Layer**:
   - **No repository interfaces or ORM**: [Db.cs](../../src/Lumina/Library/Db.cs) (**1,311 lines**) is a static data-access class executing raw parameterized `Microsoft.Data.Sqlite` SQL over short-lived `SqliteConnection` instances.
   - [Config.cs](../../src/Lumina/Metadata/Config.cs) reads/writes `config.json` with `(Path, LastWriteTimeUtc, Length)` stamp-based in-memory caching and atomic temp-file replacement.

## 3. Communication & Event Handling

- **UI ↔ Backend**: Direct synchronous or `async Task` method calls from `MainWindow.xaml.cs` and modal code-behinds to static services (`Db.*`, `Tmdb.*`, `AppSettings.*`).
- **Background ↔ UI**:
  - `Mpv` runs a dedicated background thread (`"mpv-events"`) calling `mpv_wait_event(h, 0.25)` in a loop and firing C# events (`FileLoaded`, `EndFile`, `PlaybackFailed`, `ClientMessage`, `ShutDown`). `MainWindow` marshals handlers onto the WPF UI thread via `Dispatcher.BeginInvoke`.
  - `MouseForwarder` converts WPF mouse/wheel/touch events over `Stage` into `script-message` commands (`CommandAsync` for high-frequency drag/touch streams).
  - `Scanner.ScanAll`, `Tmdb.FillAsync`, `BulkSubtitles.RunAsync`, `Thumbnails.Generate`, and `FileProbe.GetAsync` run on thread-pool tasks, reporting progress via `Action`/`IProgress` callbacks marshaled with `Dispatcher.BeginInvoke`.
- **Single-Instance IPC**: `Windows/SingleInstance.cs` uses a named mutex (`Local\Lumina.{name}`) and `NamedPipeServerStream` (`{name}.pipe`) to forward command-line `LaunchArgs` JSON from secondary launches to the running `MainWindow.OpenFromLaunch`.

## 4. State Management & Application Lifecycle

### State Distribution

- **Persistent User/Library State**: SQLite (`lumina.db`) stores media index, watch progress, bookmarks, playlists, smart playlists, collections, overrides, skip marks, Trakt OAuth tokens, profiles, and PIN hash.
- **Persistent Configuration**: `config.json` stores flat string overrides against `Catalog.All` defaults plus plaintext API keys.
- **Transient UI State**: Held in `MainWindow` private fields (`_entries`, `_page`, `_prevPage`, `_pageBeforePlay`, `_libMode`, `_detailsKey`, `_activeFilter`, `_activeSort`, `_queue`, `_playing`, `_mpv`, `_host`, `_session`, `_sleep`, `_recording`, `_unlockedUntil` via `LockStore` / `AttemptLimiter`).

### Startup & Shutdown Sequence

```mermaid
sequenceDiagram
    participant OS as Windows / User
    participant App as App.xaml.cs
    participant SI as SingleInstance
    participant MW as MainWindow
    participant DB as Db / Config

    OS->>App: Launch (e.Args)
    App->>App: ThemeManager.Apply(), SmoothScroll.Install(), Log.Install(), AppFonts.EnsureOnDisk()
    App->>App: LaunchArgs.Parse(e.Args)
    alt Launch.Action != null (--register-types / --unregister-types / --forget-logins)
        App->>App: Maintenance.Run() & Shutdown()
    end
    opt general.singleInstance == true
        App->>SI: Acquire Mutex Local\Lumina.main
        alt Not first instance
            SI->>SI: Send LaunchArgs over NamedPipe -> Shutdown(0)
        else First instance
            SI->>MW: Listen on pipe -> OpenFromLaunch()
        end
    end
    App->>App: Show SplashScreen (unless --background)
    App->>MW: Create MainWindow (StartupUri)
    MW->>DB: Db.Init() (create tables & run v1..v13 migrations)
    MW->>MW: Wire Fullscreen, TaskbarReveal, MouseForwarder, Queue, SleepTimer
    MW-->>MW: Loaded: Refresh(), StartWithWindows, WelcomeWindow (if tour), Scan/Update/Trakt tasks, OpenFromLaunch
    OS->>MW: Close Window
    alt general.tray == true and not _quitting
        MW->>MW: Pause mpv, Show TrayIcon, Hide()
    else Quitting
        MW->>MW: LeaveMiniplayer, SaveWindow, Stop PlaybackSession, SaveVolume, Dispose Mpv
    end
```

## 5. Concurrency, Threading & Error Handling

- **Thread Safety**:
  - `Config.cs` protects reads/writes with `lock (Gate)`.
  - `Log.cs` serializes file appends with `lock (Gate)`.
  - `FileProbe.cs` uses a `SemaphoreSlim(1, 1)` so only one headless probe runs at a time.
  - `Db.cs` opens a new `SqliteConnection` per call without explicit `WAL` or `busy_timeout` PRAGMAs (see [09-technical-debt-and-risks.md](09-technical-debt-and-risks.md)).
  - `MainWindow` guards rescan/TMDB fill with `_scanning` / `_tmdbRunning` boolean flags.
- **Error Handling & Logging**:
  - `Log.Install(Application)` attaches global handlers to `DispatcherUnhandledException` (sets `e.Handled = true` to keep app alive and rate-limits `ConfirmDialog.Tell` to once every 5s), `AppDomain.CurrentDomain.UnhandledException` (logs `FATAL`), and `TaskScheduler.UnobservedTaskException` (`e.SetObserved()`).
  - Logs write to `%APPDATA%\Lumina\logs\lumina-yyyyMMdd.log` (or `LUMINA_LOG`), pruned after 14 days.
  - `PlaybackSession`, `PlayerMirror`, `MouseForwarder`, and `MainWindow` wrap `_mpv` accesses in `try/catch (ObjectDisposedException | InvalidOperationException)` to tolerate mid-teardown races.
  - Known weakness: multiple `async void` event handlers in `MainWindow.xaml.cs` rely on the global `DispatcherUnhandledException` safety net if unexpected exceptions escape.

## 6. Architectural Strengths & Weaknesses

| Strengths | Weaknesses / Maintenance Risks |
|---|---|
| Clean, decoupled pure-logic helpers (`NameParser`, `AudioFx`, `Shortcuts`, `MiniGeometry`, `SkipMarks`, `SmartPlaylists`, `TraktMerge`) easily covered by 1,241 tests. | `MainWindow.xaml.cs` (3,330 lines) and `lumina-osc.lua` (2,516 lines) are monolithic god objects mixing UI, state, persistence, and Win32 P/Invoke. |
| Authoritative `Settings/Catalog.cs` guarantees every setting has UI, config persistence, defaults, and mpv mapping in one place. | Zero ViewModels or service interfaces make UI changes and large-scale redesigns tightly coupled to `MainWindow` internals. |
| Token-driven theme generation (`tokens.json` -> `Tokens.xaml` + `Palette.g.cs`) with automated WCAG contrast verification. | Synchronous `Db.*` calls on the WPF UI thread and non-virtualized `JustifiedWrapPanel`/`StackPanel` risk UI stalls on very large libraries. |
| Creative airspace solution using Lua/ASS vector controller + `PlayerMirror` for screen-reader accessibility. | C# ↔ Lua protocol is string-based (`script-message` / `user-data/lumina/*`) with implicit coupling across C#, `input.conf`, and Lua. |
