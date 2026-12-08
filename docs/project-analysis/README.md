# Lumina Technical Architecture & Analysis Documentation

This directory contains the code-verified architectural analysis and technical reference for **Lumina** (inspected at version `0.4.0`, commit baseline on `main`). It is designed to serve as the permanent engineering foundation for future UI redesign, architectural evolution, feature expansion, and complete rebranding.

> [!NOTE]
> Every architectural claim, file path, symbol name, database schema element, and implementation status in these documents was verified directly against the repository source code. Items inferred rather than explicitly declared (such as implicit OS behaviors or unexecuted packaging steps) are marked as **INFERRED** or **UNVERIFIED**.

## Document Index

| Document | Purpose | Key Topics Covered |
|---|---|---|
| [01-project-overview.md](01-project-overview.md) | Repository & stack overview | Technology stack, solution layout, directory responsibilities, build/test/packaging assets, core terminology |
| [02-architecture.md](02-architecture.md) | Software architecture | Pattern analysis (code-behind vs MVVM), manual wiring, layers, state management, lifecycle, concurrency, error handling, Mermaid architecture diagrams |
| [03-ui-pages-and-navigation.md](03-ui-pages-and-navigation.md) | Complete UI & navigation inventory | All 8 windows/surfaces, 6 MainWindow pages (including 9 Library modes), overlays, dialogs, reusable controls, theme system, Mermaid navigation graph |
| [04-feature-inventory.md](04-feature-inventory.md) | Complete feature catalog | Verified status (`IMPLEMENTED`, `PARTIALLY IMPLEMENTED`, `PLACEHOLDER`, etc.) across library, playback, metadata, subtitles, sync, settings, and OS integration |
| [05-data-and-database.md](05-data-and-database.md) | Data & persistence architecture | SQLite schema (all 21 tables, v1–v13 migrations), `kv` keys, `config.json`, Credential Manager, caches, Mermaid ER diagram, migration risks |
| [06-media-playback.md](06-media-playback.md) | Video & audio playback pipeline | `libmpv-2.dll` P/Invoke bindings, `MpvHost` HWND & touch passthrough, `lumina-osc.lua` ASS controller, C#↔Lua IPC, AudioFX, HDR, subtitles, fullscreen/miniplayer |
| [07-dependencies-and-integrations.md](07-dependencies-and-integrations.md) | Dependencies & external APIs | NuGet/native dependencies, licenses, TMDB, OMDb, OpenSubtitles, Trakt, GitHub update feed, `StreamProbe`, security & credential handling |
| [08-build-test-and-release.md](08-build-test-and-release.md) | Build, test & release workflow | Windows SDK/toolchain, verified vs inferred commands, CI/CD (`.github/workflows/`), `gate.ps1`, Inno Setup, Scoop/winget/Chocolatey |
| [09-technical-debt-and-risks.md](09-technical-debt-and-risks.md) | Technical debt & risk register | God-class coupling, SQLite PRAGMA omissions, UI virtualization gaps, security findings, prioritized recommendations (`HIGH`/`MEDIUM`/`LOW`) |
| [10-rebranding-impact-analysis.md](10-rebranding-impact-analysis.md) | Rebranding impact map | Every namespace, assembly property, resource key, icon, font, registry key, Inno AppId, path, URL, and IPC identifier requiring change |
| [11-future-development-guide.md](11-future-development-guide.md) | Future engineering roadmap | Safe modification boundaries, dependency coupling map, recommended phased refactoring & UI redesign sequence, high-risk zones |

## Related Repository Files

- Root agent instructions: [AGENTS.md](../../AGENTS.md)
- Existing upstream architecture summary: [docs/architecture.md](../architecture.md)
- Existing development guide: [docs/development.md](../development.md)
- Existing brand documentation: [docs/brand/brand-system.md](../brand/brand-system.md)
