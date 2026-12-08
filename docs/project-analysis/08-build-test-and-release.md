# 08 — Build, Test & Release Architecture

## 1. Windows Development Environment

- **Operating System**: Windows 10 version 1809 (`10.0.17763`) or Windows 11, 64-bit (`x64`).
- **SDK Verified**: `.NET 10.0 SDK` (`10.0.404` verified via `dotnet --version`).
- **Required Runtime Asset**: `libmpv-2.dll` (`x64`) placed in `third_party\libmpv\libmpv-2.dll` (sourced from `mpv-winbuild-cmake` or `mpv-winbuild` releases). The project builds without it, and playback/probe tests skip themselves when absent, but video playback and `FileProbe` require it at runtime.
- **Optional Assets & Tools**:
  - `Garet-Book.ttf` and `Garet-Heavy.ttf` placed in `src/Lumina/Assets/Fonts/` (falls back to `Segoe UI` if missing or `-p:NoFonts=true`).
  - `Python 3.12` (required for `build_wpf.py`, `contrast.py`, and `scripts/brand/*.py`).
  - `FFmpeg` (`C:\ffmpeg\bin\ffmpeg.exe` or `LUMINA_FFMPEG`) for generating test fixtures (`scripts/make-fixtures.ps1`).
  - `Inno Setup 6` (`ISCC.exe`) for building the Windows installer (`scripts/package.ps1`).

---

## 2. Build, Run & Test Commands

### Verified by Direct Execution in This Environment
The following commands were executed and verified on this machine with `sdk-10.0.404-win`, Garet TTFs in `src/Lumina/Assets/Fonts/`, and `libmpv-2.dll` in `third_party/libmpv/`:

| Action | Command | Verified Result |
|---|---|---|
| Check .NET SDK | `dotnet --version` | `10.0.404` |
| Release Build | `dotnet build -c Release` | Succeeded: `0 Error(s)` (1 `CS8602` warning in `Tmdb.cs:139`) |
| Full Test Suite | `dotnet test -c Release --no-build` | Passed: `1,241` total (`Failed: 0, Passed: 1241, Skipped: 0`, 34s) |
| Launch Application | `Lumina.exe` (`src\Lumina\bin\Release\net10.0-windows\Lumina.exe`) | Started cleanly and remained active without errors |

> [!NOTE]
> Running `dotnet test` executes `ContrastReportTests.cs`, which rewrites [docs/brand/contrast-report.md](../brand/contrast-report.md) using `\n` line endings (causing Git to show a whitespace/EOL diff if the checked-in file uses CRLF).

### Inferred from Repository Scripts & Workflows (Not Executed Here)

| Action | Command | Source |
|---|---|---|
| Debug / Run via CLI | `dotnet run --project src/Lumina` | [README.md](../../README.md) |
| Design Token Sync Check | `python replica/design/build_wpf.py --check` | [ci.yml](../../.github/workflows/ci.yml) |
| WCAG Contrast Gate (Dark & Light) | `python replica/design/contrast.py replica/design/tokens.json` (and `--theme light`) | [ci.yml](../../.github/workflows/ci.yml) |
| Non-UI Regression Gate | `powershell -File scripts\gate.ps1 -SkipUi` | [gate.ps1](../../scripts/gate.ps1) |
| Full Regression Gate (Drives Mouse/Keyboard) | `powershell -File scripts\gate.ps1 -Soak 30 -Package` | [gate.ps1](../../scripts/gate.ps1), [e2e.ps1](../../scripts/e2e.ps1), [smoke.ps1](../../scripts/smoke.ps1) |
| Self-Contained Publish & Installer | `powershell -File scripts\package.ps1 -NoKeys` (or `-NoFonts`) | [package.ps1](../../scripts/package.ps1) |
| Version Bump & Tag | `powershell -File scripts\release.ps1 -Version X.Y.Z` | [release.ps1](../../scripts/release.ps1) |
| Package Manager Manifests | `powershell -File scripts\packages.ps1 -Version X.Y.Z` | [packages.ps1](../../scripts/packages.ps1) |

---

## 3. Publishing, Installer & Release Pipeline

### Self-Contained Publish (`scripts/package.ps1`)
- Publishes `src\Lumina\Lumina.csproj` for `win-x64` (`--self-contained`, `DebugType=none`, `DebugSymbols=false`, `-p:NoBakedKeys=true` when `-NoKeys` is passed, `-p:NoFonts=true` when `-NoFonts` is passed) to `artifacts\publish`.
- Verifies output contains `Lumina.exe`, `libmpv-2.dll`, `mpv.conf`, `input.conf`, and `scripts\lumina-osc.lua`.
- Packages:
  1. `artifacts\Lumina-<version>-portable.zip` (adds empty `portable.txt` next to `Lumina.exe`).
  2. `artifacts\Lumina-<version>-setup.exe` via Inno Setup 6 ([installer/Lumina.iss](../../installer/Lumina.iss)).
  3. `artifacts\SHA256SUMS.txt` and `artifacts\latest.json`.

### Installer Behavior ([installer/Lumina.iss](../../installer/Lumina.iss))
- **Scope**: Per-user by default (`PrivilegesRequired=lowest`, `%LOCALAPPDATA%\Programs\Lumina`), overridable via dialog or `/ALLUSERS`.
- **Downgrade Guard**: `InitializeSetup()` inspects `HKCU`/`HKLM` uninstall `DisplayVersion` for AppId `{B6D1F5E2-6C1B-4B7D-9E64-6A1E5C0E5F10}_is1` and aborts if installed version > installer version.
- **Install/Uninstall Tasks**: Runs `Lumina.exe --register-types` (if `assoc` task checked, default on) and `--unregister-types` on uninstall. Optional `/PURGE=1` (or interactive prompt) invokes `--forget-logins` and deletes `%APPDATA%\Lumina` and `%LOCALAPPDATA%\Lumina`.

### CI/CD Workflows
- **[.github/workflows/ci.yml](../../.github/workflows/ci.yml)**: Runs on `push` to `main` and `pull_request` (`windows-latest`): builds `Lumina.sln -c Release`, runs `dotnet test`, verifies `build_wpf.py --check`, and runs dark + light `contrast.py`.
- **[.github/workflows/release.yml](../../.github/workflows/release.yml)**: Manual `workflow_dispatch` (`tag` input): fetches `libmpv-2.dll` from `vars.LIBMPV_URL` (optional `vars.LIBMPV_SHA256`), installs Inno Setup via Chocolatey, runs `scripts/package.ps1 -NoKeys`, and creates a draft GitHub Release with setup `.exe`, portable `.zip`, `SHA256SUMS.txt`, and `latest.json`.

### Package Managers
- **Scoop**: [bucket/lumina.json](../../bucket/lumina.json) (portable zip, persists `data/`).
- **Winget**: [packaging/winget/manifests/n/nomoron28/Lumina/](../../packaging/winget/manifests/n/nomoron28/Lumina/0.4.0) (Inno setup `.exe`, scope `user`).
- **Chocolatey**: [packaging/chocolatey/lumina.nuspec](../../packaging/chocolatey/lumina.nuspec) (Inno setup `.exe` with `/ALLUSERS`).
