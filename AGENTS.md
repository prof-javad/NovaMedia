# AGENTS.md — Lumina Repository Guide

## Project Overview

**Lumina** (`v0.4.0`) is a Windows-only (`x64`) desktop media library manager and hardware-accelerated video player. It indexes local folders and network shares into SQLite, enriches metadata/ratings/subtitles/watch sync via optional web APIs (TMDB, OMDb, OpenSubtitles, Trakt), and embeds `libmpv` with a custom Lua/ASS on-screen controller.

## Verified Technology Stack

- **Runtime & Language**: C# / .NET 10 (`net10.0-windows`, `x64`, `Nullable=enable`)
- **UI Framework**: WPF (`UseWPF=true`) + `WPF-UI` `4.2.0` (code-behind architecture; no MVVM/DI currently)
- **Media Engine**: `libmpv` (`libmpv-2.dll`, x64 P/Invoke via `Mpv.cs` + `HwndHost` via `MpvHost.cs`) + Lua/ASS controller (`src/Lumina/scripts/lumina-osc.lua`)
- **Database**: SQLite via `Microsoft.Data.Sqlite` `10.*` (`src/Lumina/Library/Db.cs`, schema v13, 21 tables)
- **Testing**: `xUnit` `2.5.3` (`tests/Lumina.Tests`, 79 test files, 1,241 tests)

## Windows Build & Test Commands

Prerequisites: `.NET 10 SDK` (verified with `10.0.404`), `libmpv-2.dll` (x64) in `third_party/libmpv/` for playback, optional Garet TTFs in `src/Lumina/Assets/Fonts/`, and Python 3.12 for design-token checks.

```powershell
# Build (Release)
dotnet build -c Release

# Run full test suite (redirects user data via LUMINA_* env vars)
dotnet test -c Release --no-build

# Run application
dotnet run --project src/Lumina -c Release

# Full non-UI quality gate (zero-warning build, token/contrast checks, fixtures, tests)
powershell -File scripts\gate.ps1 -SkipUi
```

Commits go through `backup-and-commit.bat` (double-click it, or pass the message as an argument): it first zips the source and the `.git` history into the git-ignored `backups\` folder, then asks for a message and commits with the GitHub identity set at the top of that file.

## Architecture & Technical Documentation

Before modifying any subsystem, **read the relevant technical documentation** starting from the index:

- **[docs/project-analysis/README.md](docs/project-analysis/README.md)** — Full architecture, UI/page inventory, feature matrix, SQLite schema, playback pipeline, dependencies, build/release, technical debt, rebranding map, and future development guide.

## Agent Guidelines

1. **Read Before Editing**: Inspect the corresponding `docs/project-analysis/` document and referenced source files before changing any module (`MainWindow.xaml.cs`, `Db.cs`, `Mpv.cs`, `lumina-osc.lua`, `Catalog.cs`, `Lumina.iss`).
2. **Preserve Existing Functionality**: Keep existing features, settings keys (`Settings/Catalog.cs`), appended database migrations (`Db.Migrations`), and tests working unless an intentional breaking change is planned.
3. **Keep Documentation Updated**: Whenever you make architectural changes, add/remove pages or features, modify database migrations, or update build/rebranding surfaces, update the corresponding files in `docs/project-analysis/` and `AGENTS.md`.
