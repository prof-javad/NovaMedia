# 03 — UI Pages, Windows & Navigation Architecture

## 1. UI Architecture Overview

Lumina uses **WPF (`FluentWindow` from `WPF-UI` `4.2.0`)** with **code-behind and imperative C# UI builders** (no MVVM framework, no `Frame`/`NavigationService` page router).

- **Main Shell**: [MainWindow.xaml](../../src/Lumina/MainWindow.xaml) defines a single-column, 4-row grid:
  - Row 0 (`TitleRow`, height `0` in browse mode, `32` in windowed playback): hosts `BarTitle` (the file name during windowed playback) and `DragStrip` (the top 12 px that move the window). There is no `TitleBar` control: the window's own commands live in the top bar's menu.
  - Row 1 (`TopBar`, `64 px`): the horizontal navigation bar, three columns `* / Auto / *` so the pill row is centred on the window itself. The Nova Media mark and wordmark sit on the left; the four everyday sections are pills (`NavHome`, `NavMovies`, `NavShows`, `NavUnwatched`, style `Lumina.Nav.Pill`, exactly one checked) in the middle; the search field (`SearchBox`) and the menu button (`MenuBtn`) own the right edge. The window carries no caption buttons of its own: the bar has no fill and no hairline of its own (the page colour shows through), and the menu button opens a `ContextMenu` aligned to the button's right edge, a few pixels below the bar, that a second click on the button closes again; its rows are, in order, Rescan folders, Find missing subtitles, Folders, Playlists, Quick Setup, a separator, Open file, Open stream, Settings, a separator, and the window commands (Full screen, Minimize, Maximize/Restore, Close), marking the current section with the accent. Row 3 (`StatusBar`) is likewise unfilled. `FitTopBar()` drops the wordmark and the pill icons and narrows the search field below `1200 px` window width so the four names still fit. A click or tap in `SearchBox` opens the in-app keyboard (`Ui/ScreenKeyboard.cs`, hosted in `KeyPadHost`, style `Lumina.Key`), so a remote or air mouse can type with no system keyboard. It opens on a click or tap (`PreviewMouseDown` on the field, so a second click opens it again after it was closed) with the caret left in the field, and on `Enter` in the field (`PreviewKeyDown`, `keys: true`) with the focus moved onto the keys. With the focus on the keys (`Lumina.Key` is focusable, `IsTabStop` off) the arrow keys of the air mouse walk the keys (`ScreenKeyboard.Step`, the nearest key of the next row up or down) and `Enter` (the OK button) types the key under the focus (`ButtonBase` clicks it, the text goes in through `CaretIndex`/`Text`). Arriving at the field with the arrow keys alone never opens it, and a `Tab` never opens it. It writes straight into the field, so the pointer can travel from the field to the keyboard without the keyboard closing: hovering the page moves focus to the hovered item and must not close it (`Pages.PreviewMouseMove` stands still while the keyboard is open). Only a click outside the field and the keyboard (`InSearchArea`), the `Escape`/`BrowserBack` (back) key or the close key hides it; the field takes the focus back when the keys had it, and `FocusFirstInPage` skips a render that would steal that focus. The same back key closes the hamburger menu (`OnMenuKeyClose`, also attached to the `ContextMenu` itself because the popup does not see the window's keys). Windows' own keyboards are not used: the touch keyboard often stays hidden after it is closed on Windows 10, and `osk.exe` is ugly on a TV.
  - Row 2 (`Pages`): contains **6 mutually exclusive page panels** toggled via `ShowPage(Page)` in [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs).
  - Row 3 (`StatusBar`): a slim status strip carrying the scan sweep (`ScanBar`) and the `Status` message; it collapses itself when there is no text.
  - Overlay Layer (`Panel.ZIndex="2"` & `"3"`): `Stage` (hosts native `MpvHost` child HWND over rows 1-3 during playback) and `MirrorHost` (invisible accessibility twin `PlayerMirror`).

---

## 2. Complete Window & Modal Inventory

| # | Screen Name | File Path | ViewModel | Purpose & Key Elements | Entry Point(s) | Services / Data Used |
|---|---|---|---|---|---|---|
| 1 | **MainWindow** | [MainWindow.xaml](../../src/Lumina/MainWindow.xaml), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs) | None (code-behind) | Primary application shell hosting `TopBar`, 6 browse pages, playback `Stage`, `MirrorHost`, and `TaskbarItemInfo`. | `App.xaml` `StartupUri` | All services (`Db`, `Tmdb`, `Trakt`, `Mpv`, `AppSettings`, `TrayIcon`, etc.) |
| 2 | **WelcomeWindow** | [WelcomeWindow.xaml](../../src/Lumina/Ui/WelcomeWindow.xaml), [WelcomeWindow.xaml.cs](../../src/Lumina/Ui/WelcomeWindow.xaml.cs) | None (code-behind) | Non-modal 5-step first-run and Quick Setup wizard (fixed frame 960 wide and 740 tall, clamped to the work area, so every step fills the same box and switching steps never jumps): (1) Library folder picker, (2) Player choice as focusable cards (style `Lumina.Btn.Card`, 4 per row) plus a path bar and Browse, (3) Voice on/off switch, listening mode, push-to-talk key and microphone beside a preview of the player's voice phrases, (4) Subtitle service and language beside TMDB/OMDb/subtitle key rows with `PasswordBox`, `Test` and signup links, (5) Theme (`dark`/`light`/`aurora`/`system`) + 9 accent swatches. Every step is laid out to fit without scrolling, and the whole wizard works without a mouse: the arrow keys walk all focusable controls (`MoveFocus`, nearest control in the pressed direction; a row of choices in a horizontal `StackPanel` keeps `Left`/`Right` to itself, `Up`/`Down` stay in the step body and land on the nearest edge line when focus comes from the tab bar or the footer), `Enter` presses the focused control (and opens a `ComboBox`), `BrowserBack`/`Escape` return to the previous step and `Escape` closes the wizard on step 1, while an open drop-down keeps its own arrows, `Enter` and `Escape`. | `MainWindow.Loaded` via `Onboarding.Show` when `general.tour` is true and no media args | `Onboarding`, `KeyCheck`, `Config`, `AppSettings`, `ThemeManager`, `SettingsView.AccentRow` |
| 3 | **ConfirmDialog** | [ConfirmDialog.xaml](../../src/Lumina/Ui/ConfirmDialog.xaml), [ConfirmDialog.xaml.cs](../../src/Lumina/Ui/ConfirmDialog.xaml.cs) | None (code-behind) | Shared borderless transparent modal factory (`Question`, `Ask`, `Prompt`, `Choose`, `AskPin`, `CaptureKey`, `SignIn`, `PromptWithRecents`, `Form`, `ShowContent`, `Tell`). | Context menus, buttons, settings actions, playback shortcuts, error handler | `AppSettings`, `MpvKeys`, `CredentialStore` (via callers), hosted forms |
| 4 | **MetadataPicker** | [MetadataPicker.xaml](../../src/Lumina/Ui/MetadataPicker.xaml), [MetadataPicker.xaml.cs](../../src/Lumina/Ui/MetadataPicker.xaml.cs) | Inner `Row` (`INotifyPropertyChanged`) | Borderless modal (660×720) to search TMDB with 380 ms debounce, preview `w92` posters, pick a match, or clear match (`"None, use the file's own information"`). | Context menu (`Fix match...` / `Edit metadata`), or `LUMINA_EDIT` env var | `Tmdb.SearchMany`, `Tmdb.SmallPosterAsync` |
| 5 | **TraktConnectWindow** | [TraktConnectWindow.xaml](../../src/Lumina/Sync/TraktConnectWindow.xaml), [TraktConnectWindow.xaml.cs](../../src/Lumina/Sync/TraktConnectWindow.xaml.cs) | None (code-behind) | Borderless modal (width 480) showing Trakt device code, opening `https://trakt.tv/activate`, and polling for OAuth completion. | `OnTrakt` (Trakt sign-in) | `Trakt.StartDeviceAuth`, `Trakt.WaitForDeviceAuth` |
| 6 | **SeekPreview** | [SeekPreview.cs](../../src/Lumina/Ui/SeekPreview.cs) | None (imperative `Window`) | Non-activating click-through transparent `Window` (`WS_EX_TRANSPARENT \| WS_EX_NOACTIVATE \| WS_EX_TOOLWINDOW`) floating thumbnail + timecode over `MpvHost`. | `lumina-osc.lua` `lumina-thumb <t> <x> <y>` message | `Thumbnails`, `Timecode` |
| 7 | **SplashScreen** | [App.xaml.cs](../../src/Lumina/App.xaml.cs) | N/A (`System.Windows.SplashScreen`) | Displays `Assets/Brand/splash.png` (`splash-680x420.png`) during startup unless `--background`. | `App.OnStartup` | Embedded WPF resource |
| 8 | **TrayIcon Host** | [TrayIcon.cs](../../src/Lumina/Windows/TrayIcon.cs) | N/A (`HwndSource`) | Hidden `HWND_MESSAGE` window owning Win32 `Shell_NotifyIcon`, balloon notifications, and native context menu (`Open Lumina`, `Quit`). | Close-to-tray (`general.tray`) or `--background` launch | `BrandIcons`, Win32 `shell32`/`user32` |

---

## 3. Navigable Pages & Modes Inside `MainWindow`

`MainWindow` switches between 6 XAML page panels (`enum Page { Home, Library, Details, Folders, Playlists, Settings }`):

### Page 1: `HomePage` (`MainWindow.xaml:222`)
- **ViewModel**: None (`MainWindow.xaml.cs`).
- **Purpose**: Personalized landing dashboard with media shelves and quick actions.
- **Key Elements**: Header buttons (`Rescan folders`, `Open file`, `Open stream`) moved to the top bar's menu; `KeyBanner` (missing TMDB key alert), `EmptyState` (when `_entries.Count == 0`, supports drag-and-drop), `HomeRows` hosting 10 `Shelf` controls (`ShelfContinue` using `Lumina.HeroCard`, `ShelfFavourites`, `ShelfCollections` using `Lumina.GenreCard`, `ShelfRecent`, `ShelfFilmGenres`, `ShelfShowGenres`, `ShelfUnwatched`, `ShelfTopRated`, `ShelfMovies`, `ShelfShows`), and `"Customise Home"` link.
- **Note on Dead XAML**: `UniformGrid x:Name="Tiles"` (`MainWindow.xaml:250`) is permanently `Visibility="Collapsed"` and never shown, though code-behind still updates its labels/visibility.
- **Interactions**: Click shelf card → `ShowDetails` or `OpenGenre`/`OpenCollection`; click shelf `See all` → `Navigate(...)`; customize row order/visibility via `interface.homeRows`. The page carries no `Home` heading: the checked pill in the top bar names it.
- **Entry Points**: Startup default, top bar `NavHome`, empty Search box exit.
- **Services/Data**: `Db.List()`, `HomeShelves`, `Collections.All()`, `Config.TmdbKey`, `AppSettings`.

### Page 2: `LibraryPage` (`MainWindow.xaml:327`) — 9 Shared Modes
- **ViewModel**: None (`MainWindow.xaml.cs`).
- **Purpose**: Unified browsing, filtering, sorting, and search view controlled by `_libMode`:
  1. `"movies"` — All movies (top bar `NavMovies` / `ShelfMovies` See all)
  2. `"shows"` — All TV shows (top bar `NavShows` / `ShelfShows` See all)
  3. `"unwatched"` — Unwatched titles (top bar `NavUnwatched` / `ShelfUnwatched` See all)
  4. `"favourites"` — Starred items (`ShelfFavourites` See all)
  5. `"toprated"` — Rated titles sorted by score (`ShelfTopRated` See all)
  6. `"genre"` — Filtered by selected genre (`_activeGenre`, from `GenreTile` click)
  7. `"collection"` — Custom collection or TMDB box set (`_activeCollection`, from `ShelfCollections`)
  8. `"person"` — Filmography + bio for a cast/crew person (`_activePersonId`/`Name`, from `DetailsPage` cast click)
  9. `"search"` — Live search results from the top bar `SearchBox` (`SearchBox.TextChanged`)
- **Key Elements**: `LibTitle` (hidden in the three tab modes `movies`/`shows`/`unwatched`, where the top bar names the page; kept for the modes with no tab), `LibCount`, `LibAbout` (person bio via `People.About`), filter pills (`FilterAll`, `FilterUnwatched`, `FilterProgress`), `SortBox` (`LibrarySort.Choices`), `ViewGrid`/`ViewList` toggle, `SizeS`/`SizeM`/`SizeL` poster zoom (`0.82x`, `1.0x`, `1.2x`), `LibGrid` (`JustifiedWrapPanel` + `Lumina.PosterCard`), `LibList` (`Lumina.EntryRow`), `LibEmpty`.
- **Interactions**: Click card/row → `ShowDetails`; right-click / `Apps` / `Shift+F10` → `ShowItemMenu` context menu.

### Page 3: `DetailsPage` (`MainWindow.xaml:368`)
- **ViewModel**: None (`MainWindow.xaml.cs`).
- **Purpose**: Rich title detail screen for a movie or TV show (`_detailsKey`).
- **Key Elements**:
  - `DHero` (400–580 px adaptive height via `FitHero()`): `DBackdrop` image with vertical/horizontal scrims, glass Back button, `DLogo` or `DTitle`, `DPlay` button + `DProgressBlock`, `DActions` (`DWatched`, `DFavourite`, `DPlaylist`, `DMore`), `DEpisodeTitle`, `DMeta` + rating `Badge`, `DOverview` (`TextDirection.For` RTL/LTR), `DScores` (IMDb, TMDB, Rotten Tomatoes).
  - `DShowBlock`: Season `RadioButton` tabs (`DSeasons`) + horizontal episode list (`DEpisodes`, `Lumina.EpisodeCard`).
  - `DCastBlock`: Horizontal clickable `DCast` `ItemsControl` (`CastTemplate` → `OpenPerson`).
  - `DExtrasBlock`: WrapPanel of local trailers/featurettes/deleted scenes (`Extras.For`).
  - `DMovieBlock`: `DVersion` `ComboBox` (multi-version films), `DFile`, `DSpecs` (`FileProbe.GetAsync`).
- **Entry Points**: Clicking any `LibraryEntry` card/row on `HomePage` or `LibraryPage`.
- **Related Screens**: Navigates back to `_prevPage` (`OnDetailsBack`), opens `EditDetailsForm` or `MetadataPicker` via `DMore`, opens `LibraryPage` (`"person"`) on cast click, launches playback `Stage` on `DPlay` / episode / extra click.

### Page 4: `FoldersPage` (`MainWindow.xaml:476`)
- **ViewModel**: None (`MainWindow.xaml.cs`).
- **Purpose**: Manage media root folders, library stats, metadata refresh, and folder parental locks.
- **Key Elements**: `StatFilms`, `StatEpisodes`, `StatSize` (`LibraryStats.Compute`), `FolderUpdated`, `FolderShowMovies`/`FolderShowShows` checkboxes, `Add folder`, `Scan now`, `FolderUnlockBtn` (Lock now / Unlock), `Refresh metadata`, `FolderList` (`FolderRow`: `Subtitles`, `Lock`/`Unlock`, `Remove`), `FolderStatus`.
- **Services/Data**: `Db`, `Scanner`, `Tmdb`, `ParentalLock` (`LockStore`, `Pin`, `AttemptLimiter`), `BulkSubtitles`.

### Page 5: `PlaylistsPage` (`MainWindow.xaml:515`)
- **ViewModel**: None (`MainWindow.xaml.cs` binds `ObservableCollection<PlaylistRow> _playlistRows`).
- **Purpose**: Manage manual playlists and rule-based smart playlists.
- **Key Elements**: `New smart playlist...` button + `PlaylistList` rows (`Play`, `Subtitles` [manual playlists], `Edit rules` [smart playlists], `Rename`, `Delete`).
- **Related Screens**: Opens `SmartPlaylistForm` inside `ConfirmDialog.Form`; `Play` launches `PlaybackQueue` on `Stage`.

### Page 6: `SettingsPage` (`MainWindow.xaml:531`)
- **ViewModel**: None ([SettingsView.cs](../../src/Lumina/Settings/SettingsView.cs), 336 lines, imperative C# UI).
- **Purpose**: Searchable 14-category settings UI generated entirely from `Catalog.Categories` and `Catalog.All`.
- **Key Elements**: Left category rail (3 groups: `App`, `Media`, `System`) + live search `TextBox`; right scrollable stack dynamically generating `Toggle`, `Choice`, `Segmented`, `Slider` (250 ms debounced), `Secret` (`PasswordBox`), `Text`, `Multiline`, `Color`, `Swatches`, and `Button` rows.
- **Related Screens**: Action buttons open `ConfirmDialog` sub-dialogs (`ShowProfiles`, `ShowLogins`, `EditKeys`, `ShowShortcuts`, `ShowAbout`, `EditLayout` for controller/home, PIN dialogs) or navigate to `FoldersPage`.

---

## 4. Imperative Dialog Contents & Context Menus (Inside `ConfirmDialog` / `MainWindow`)

| Surface | Builder Location | Purpose |
|---|---|---|
| **Edit Details Form** | [EditDetailsForm.cs](../../src/Lumina/Ui/EditDetailsForm.cs) | Edit title, year, overview, genres, and pick custom local poster/backdrop art (saved to `meta_override` + `user-art`). |
| **Smart Playlist Form** | [SmartPlaylistForm.cs](../../src/Lumina/Ui/SmartPlaylistForm.cs) | Configure name, match mode (`All`/`Any`), rule rows (genre, year, rating, watched, kind, added days, duration), sort, and limit. |
| **Customise Controller / Home** | `MainWindow.EditLayout` | Reorder/toggle OSC right-cluster buttons (`interface.controls`) or Home shelves (`interface.homeRows`). |
| **Profiles Manager** | `MainWindow.ShowProfiles` | Apply built-in (`Movies`, `Anime`, `Night`) or custom profiles, Undo last apply, Save, Import/Export JSON, Delete. |
| **Saved Logins Manager** | `MainWindow.ShowLogins` | Add/view/forget server credentials stored in Windows Credential Manager (`CredentialStore`). |
| **Keybind Customiser** | `MainWindow.EditKeys` | Rebind 28 `Shortcuts.Actions` using `ConfirmDialog.CaptureKey`, swap conflicts, reset defaults. |
| **Keyboard Shortcuts Reference** | `MainWindow.ShowShortcuts` | Read-only two-column shortcut cheat sheet. |
| **About Lumina** | `MainWindow.ShowAbout` | Version, data/cache paths, libmpv/FFmpeg versions, license/notice summary. |
| **Media Info Overlay** | `MainWindow.ShowMediaInfo` | Live codec/resolution/HDR/audio/container inspection (`MediaInfo.cs`) during playback. |
| **Item & Playlist Context Menus** | `MainWindow.ShowItemMenu`, `OnDetailsPlaylist` | Play, Play with external player, Fix match, Edit details, Mark watched, Favourite, Add to playlist/collection, Move into show, Hide, Reveal in Explorer, Delete/Remove. |

---

## 5. Reusable UI Components & Helpers (`Ui/` & `Theme/`)

- **`Shelf`** ([Shelf.xaml](../../src/Lumina/Ui/Shelf.xaml), [Shelf.xaml.cs](../../src/Lumina/Ui/Shelf.xaml.cs)): Titled horizontal `ListBox` with `See all` button, `<`/`>` scroll arrows, and auto-collapse when empty.
- **`JustifiedWrapPanel`** ([JustifiedWrapPanel.cs](../../src/Lumina/Ui/JustifiedWrapPanel.cs)): Custom layout `Panel` stretching row items evenly across width while keeping the last row left-aligned. *(Not virtualized.)*
- **`PlayerMirror`** ([PlayerMirror.cs](../../src/Lumina/Ui/PlayerMirror.cs)): Zero-opacity accessibility overlay exposing real WPF `Button`s and `Slider`s with `AutomationProperties` backed by 400 ms `mpv` polling.
- **`SmoothScroll` & `ScrollForward`** ([SmoothScroll.cs](../../src/Lumina/Ui/SmoothScroll.cs), [ScrollForward.cs](../../src/Lumina/Ui/ScrollForward.cs)): Smooth vertical/horizontal wheel scrolling (`CompositionTarget.Rendering` easing + `WM_MOUSEHWEL`) and nested scroll forwarding.
- **`FocusMode`**, **`TextDirection`**, **`DragZone`**, **`Conv`**: Attached properties, RTL/LTR detection, top-72 px drag hit-testing, and visibility converters.
- **Theme Resources**: [Tokens.xaml](../../src/Lumina/Theme/Tokens.xaml) (generated), [Controls.xaml](../../src/Lumina/Theme/Controls.xaml) (612 lines), [Templates.xaml](../../src/Lumina/Theme/Templates.xaml) (290 lines), [BrandMark.xaml](../../src/Lumina/Theme/BrandMark.xaml), [RatingLogos.xaml](../../src/Lumina/Theme/RatingLogos.xaml).

---

## 6. Complete Navigation Structure

```mermaid
flowchart TD
    Launch["App Startup (App.xaml.cs)"] -->|"Launch.Action != null"| Maint["Maintenance CLI & Exit"]
    Launch -->|"SingleInstance Secondary"| Forward["Forward Args via Pipe & Exit"]
    Launch -->|"Primary Instance"| Main["MainWindow (Page.Home)"]

    Main -->|"First Run (general.tour && !HasMedia)"| Tour["WelcomeWindow (Modal)"]
    Main -->|"Launch.HasMedia"| PlayStage["Playback Stage (MpvHost + lumina-osc.lua)"]

    subgraph BrowseMode["MainWindow Browse Mode (TopBar Visible, Stage Collapsed)"]
        Home["HomePage"]
        LibMovies["LibraryPage (movies)"]
        LibShows["LibraryPage (shows)"]
        LibUnwatched["LibraryPage (unwatched)"]
        LibFav["LibraryPage (favourites)"]
        LibTop["LibraryPage (toprated)"]
        LibGenre["LibraryPage (genre)"]
        LibColl["LibraryPage (collection)"]
        LibPerson["LibraryPage (person)"]
        LibSearch["LibraryPage (search)"]
        Details["DetailsPage"]
        Folders["FoldersPage"]
        Playlists["PlaylistsPage"]
        Settings["SettingsPage (14 categories)"]
    end

    Home -->|"See all / Nav"| LibMovies & LibShows & LibUnwatched & LibFav & LibTop
    Home -->|"GenreTile click"| LibGenre & LibColl
    Home & LibMovies & LibShows & LibUnwatched & LibFav & LibTop & LibGenre & LibColl & LibPerson & LibSearch -->|"Card / Row click"| Details
    Details -->|"CastCard click"| LibPerson
    Details -->|"Back button"| Home
    Details -->|"Context / DMore"| EditModals["EditDetailsForm / MetadataPicker / ConfirmDialog"]
    TopBar["TopBar pills + SearchBox + More menu"] --> Home & LibMovies & LibShows & LibUnwatched & Playlists & Folders & Settings & LibSearch
    TopBar -->|"OnTrakt"| TraktWin["TraktConnectWindow (Modal)"]
    Settings -->|"Action Buttons"| SettingsModals["Profiles / Logins / Keys / Shortcuts / Layout / About / PIN"]

    Home & Details & Playlists -->|"Play / Open File / Open Stream"| PlayChoice{"External Player?"}
    PlayChoice -->|"player.external == lumina"| PlayStage
    PlayChoice -->|"vlc / mpc / mpv / custom"| ExtPlayer["ExternalPlayer Process"]
    PlayStage -->|"Fullscreen"| FS["Borderless Topmost Fullscreen"]
    PlayStage -->|"Miniplayer"| Mini["Topmost Corner Window (280x160+)"]
    PlayStage -->|"Hover Seek Bar"| Seek["SeekPreview Window"]
    PlayStage -->|"Sub Search / Jump / Info"| PlayModals["ConfirmDialog (Sub Picker / Jump / MediaInfo)"]
    PlayStage -->|"Stop / Esc / EOF"| ReturnPrev["Return to DetailsPage or _pageBeforePlay"]
```
