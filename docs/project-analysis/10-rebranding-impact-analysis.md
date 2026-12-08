# 10 — Rebranding & Modification Impact Analysis

This document identifies **every location** tied to the **Lumina** name, brand, identity, visual assets, paths, and upstream URLs so a complete rebrand can be executed safely without breaking upgrades, data persistence, Windows integration, or tests.

---

## 1. Application Identity, Namespaces & Build Metadata

| Item | Current Value | Exact File(s) | Consequence of Changing |
|---|---|---|---|
| **Solution & Project Names** | `Lumina.sln`, `Lumina.csproj`, `Lumina.Tests.csproj` | [Lumina.sln](../../Lumina.sln), [Lumina.csproj](../../src/Lumina/Lumina.csproj), [Lumina.Tests.csproj](../../tests/Lumina.Tests/Lumina.Tests.csproj) | Requires updating CI workflows, `scripts/*.ps1`, and `ProjectReference` paths. |
| **Product / Company / Copyright / Exe** | `Lumina` (`OutputType=WinExe` -> `Lumina.exe`) | [Lumina.csproj](../../src/Lumina/Lumina.csproj) | Changes compiled `.exe` name, File Properties metadata, and `AssemblyName` unless overridden. |
| **Root C# Namespaces** | `Lumina.*` (`Lumina.Library`, `Lumina.Player`, `Lumina.Ui`, `Lumina.Themes`, etc.) | All `.cs` and `.xaml` (`x:Class`, `xmlns`) in `src/Lumina` and `tests/Lumina.Tests`; `build_wpf.py` (`namespace Lumina.Themes`) | High-churn refactor across ~190 files; also affects `LogicalName="Lumina.baked-keys.json"` in `Lumina.csproj` & `Config.cs`. |
| **AppInfo Display Name** | `"Lumina"` | [AppInfo.cs](../../src/Lumina/Windows/AppInfo.cs) | Used in About dialog and diagnostics. |

---

## 2. Visual Identity, Icons, Fonts & Theme Tokens

| Item | Current Value / File | Exact File(s) | Consequence of Changing |
|---|---|---|---|
| **Window Title & Wordmark** | `"Lumina"`, `"Welcome to Lumina"`, `"Your media, in the light."`, `"About Lumina"` | [MainWindow.xaml](../../src/Lumina/MainWindow.xaml), [MainWindow.xaml.cs](../../src/Lumina/MainWindow.xaml.cs), [WelcomeWindow.xaml](../../src/Lumina/Ui/WelcomeWindow.xaml), [Onboarding.cs](../../src/Lumina/Ui/Onboarding.cs), [ConfirmDialog.xaml.cs](../../src/Lumina/Ui/ConfirmDialog.xaml.cs), [TraktConnectWindow.xaml.cs](../../src/Lumina/Sync/TraktConnectWindow.xaml.cs) | Visible user-facing brand strings; note `e2e.ps1` / UI tests may assert window title/automation names. |
| **App Icon, Splash & Tray Icons** | `lumina.ico`, `splash-680x420.png`, `lumina-tray-dark.ico`, `lumina-tray-light.ico` | [Lumina.csproj](../../src/Lumina/Lumina.csproj), [App.xaml.cs](../../src/Lumina/App.xaml.cs), [MainWindow.xaml](../../src/Lumina/MainWindow.xaml), [BrandIcons.cs](../../src/Lumina/Ui/BrandIcons.cs), `assets/brand/**` | Compiled into pack URIs (`Assets/Brand/...`); keep `Link` targets aligned or update pack URIs. |
| **Vector Brand Marks** | `Lumina.Brand.Mark`, `Lumina.Brand.MarkFlat` (6-blade amber aperture) | [BrandMark.xaml](../../src/Lumina/Theme/BrandMark.xaml), [make_brand.py](../../scripts/brand/make_brand.py) | Referenced in `MainWindow.xaml` and `WelcomeWindow.xaml`. |
| **XAML Resource Keys** | `Lumina.Color.*`, `Lumina.Brush.*`, `Lumina.Font.*`, `Lumina.Space.*`, `Lumina.Radius.*`, `Lumina.Btn.*`, `Lumina.Text.*`, `Lumina.Logo.*` | [Tokens.xaml](../../src/Lumina/Theme/Tokens.xaml), [Controls.xaml](../../src/Lumina/Theme/Controls.xaml), [Templates.xaml](../../src/Lumina/Theme/Templates.xaml), [ThemeManager.cs](../../src/Lumina/Theme/ThemeManager.cs), [build_wpf.py](../../replica/design/build_wpf.py), `Ui/*.cs` | Changing prefix requires regenerating `Tokens.xaml`/`Palette.g.cs` and updating all XAML + imperative `FindResource` calls. |
| **Typography (Garet)** | `Garet-Book.ttf`, `Garet-Heavy.ttf` (Spacetype EULA; git-ignored) | [Tokens.xaml](../../src/Lumina/Theme/Tokens.xaml), [AppFonts.cs](../../src/Lumina/Ui/AppFonts.cs), [NOTICE.txt](../../src/Lumina/Assets/Fonts/NOTICE.txt), [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) | `AppFonts.EnsureOnDisk()` hardcodes `Garet-Book.ttf`/`Garet-Heavy.ttf`; `AppSettings.MpvExtra()` checks `Garet-Book.ttf`; `lumina-osc.lua` defaults font to `Garet Book`/`Garet Heavy`. |
| **Third-Party Attribution & Marks** | IMDb, TMDB, Rotten Tomatoes logos + Lumina trademark clause | [RatingLogos.xaml](../../src/Lumina/Theme/RatingLogos.xaml), `Assets/Ratings/*.png`, [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) | Upstream notice states Lumina name & logo may not imply a modified build is official; must remove/replace Lumina marks and review third-party brand usage. |

---

## 3. Windows OS Integration, Registry & Data Paths

| Item | Current Value | Exact File(s) | Consequence of Changing |
|---|---|---|---|
| **Data & Cache Directories** | `%APPDATA%\Lumina` (`lumina.db`, `config.json`, `logs\lumina-*.log`, `user-art\`), `%LOCALAPPDATA%\Lumina` (`art\`, `subs\`, `thumbs\`, `fonts\`) | [AppPaths.cs](../../src/Lumina/Windows/AppPaths.cs), [Db.cs](../../src/Lumina/Library/Db.cs), [Log.cs](../../src/Lumina/Diagnostics/Log.cs), [AppFonts.cs](../../src/Lumina/Ui/AppFonts.cs), [Lumina.iss](../../installer/Lumina.iss) | **CRITICAL**: Changing folder names breaks continuity for existing users unless a startup migration copies/migrates `%APPDATA%\Lumina` → new brand folder. |
| **Registry — File Associations** | `HKCU\Software\Classes\Lumina.Video`, `HKCU\Software\Lumina\Capabilities`, `HKCU\Software\RegisteredApplications\Lumina`, `ms-settings:defaultapps?registeredAppUser=Lumina` | [FileAssociations.cs](../../src/Lumina/Windows/FileAssociations.cs) | Changing keys orphans old `Lumina.Video` registrations unless uninstall/migration cleans them up. |
| **Registry — Startup Run Key** | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `"Lumina"` | [StartWithWindows.cs](../../src/Lumina/Windows/StartWithWindows.cs) | Old `"Lumina"` entry would remain if renamed without cleanup. |
| **Credential Manager Prefix** | `"Lumina:"` (e.g., `Lumina:https://host`) | [CredentialStore.cs](../../src/Lumina/Network/CredentialStore.cs) | Existing saved server passwords become invisible if prefix changes without migration. |
| **Single-Instance Mutex & Pipe** | `Local\Lumina.{name}`, `{name}.pipe` | [SingleInstance.cs](../../src/Lumina/Windows/SingleInstance.cs) | Safe to rename; isolates instances from upstream Lumina. |
| **Tray Icon HWND & Menu** | `"LuminaTray"`, `"Open Lumina"` | [TrayIcon.cs](../../src/Lumina/Windows/TrayIcon.cs) | User-visible tray tooltip and menu text. |
| **Default Media Folders** | `Videos\Lumina recordings`, `Pictures\Lumina` | [Catalog.cs](../../src/Lumina/Settings/Catalog.cs), [Recorder.cs](../../src/Lumina/Player/Recorder.cs) | Affects default recording and screenshot output paths. |
| **AppUserModelID (AUMID)** | Implicit (derived from `.exe` name; no `SetCurrentProcessExplicitAppUserModelID` call) | N/A (`e2e.ps1` checks `Lumina*`) | Changing `.exe` name automatically changes SMTC / taskbar grouping identity; consider setting an explicit AUMID for clean Windows 11 integration. |

---

## 4. Installer, Updates, Packaging & External Identifiers

| Item | Current Value | Exact File(s) | Consequence of Changing |
|---|---|---|---|
| **Inno Setup Identity & Paths** | `AppId={{B6D1F5E2-6C1B-4B7D-9E64-6A1E5C0E5F10}`, `AppName=Lumina`, `DefaultDirName={autopf}\Lumina`, `Lumina-{#AppVersion}-setup` | [Lumina.iss](../../installer/Lumina.iss) | **CRITICAL**: Changing `AppId` creates a brand-new application installation (side-by-side instead of upgrading Lumina); keeping `AppId` replaces Lumina in-place. |
| **Update Feed & Issue URLs** | `https://github.com/nomoron28/lumina/releases/latest/download/latest.json`, `https://github.com/nomoron28/lumina/issues/new` | [Catalog.cs](../../src/Lumina/Settings/Catalog.cs), [Report.cs](../../src/Lumina/Diagnostics/Report.cs) | **CRITICAL**: Leaving upstream URL causes auto-updater to download upstream Lumina and bug reports to go to `nomoron28/lumina`. |
| **HTTP `User-Agent` Headers** | `Lumina v0.1` (OpenSubtitles), `Lumina/0.1` (Trakt) | [OpenSubtitles.cs](../../src/Lumina/Subtitles/OpenSubtitles.cs), [Trakt.cs](../../src/Lumina/Sync/Trakt.cs) | Identifies client to external APIs. |
| **Lua OSC & Environment Vars** | `scripts/lumina-osc.lua`, `lumina-*` script-messages, `user-data/lumina/*`, `LUMINA_*` env vars | [lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua), [Mpv.cs](../../src/Lumina/Player/Mpv.cs), `AppPaths.cs`, `Db.cs`, `Log.cs`, `tests/`, `scripts/` | Internal protocol (`lumina-*`) and test env vars (`LUMINA_*`) only need renaming if desired for clean separation, and must be updated atomically across C#, Lua, `input.conf`, PowerShell scripts, and 79 test files. |
| **Package Manager Manifests & CI** | `bucket/lumina.json`, `packaging/winget/`, `packaging/chocolatey/`, `.github/workflows/release.yml`, `scripts/package*.ps1` | [release.yml](../../.github/workflows/release.yml), [package.ps1](../../scripts/package.ps1), [packages.ps1](../../scripts/packages.ps1) | Must match new repo URL, binary name, and installer filename. |
