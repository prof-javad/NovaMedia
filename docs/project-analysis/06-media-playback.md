# 06 — Media Playback Architecture

## 1. Overview & Airspace Solution

Lumina embeds **libmpv** (`libmpv-2.dll`, x64) inside a WPF application via a native Win32 child `HWND` (`MpvHost`). Because WPF cannot composite XAML elements over a native `HWND` ("airspace" limitation), **all on-screen player UI is rendered by a Lua script ([lumina-osc.lua](../../src/Lumina/scripts/lumina-osc.lua), 2,516 lines)** drawing vector shapes via mpv's ASS OSD engine (`mp.create_osd_overlay("ass-events")`).

Exceptions that sit outside or above the child `HWND`:
- **Title Chrome (`TitleRow`)**: Shown at the top (`32 px`) during windowed playback so the user can drag, minimize, maximize, or close the window.
- **`SeekPreview` (`Ui/SeekPreview.cs`)**: A separate transparent, non-activating (`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`), `MainWindow`-owned WPF window positioned in screen coordinates over `Stage` on hover.
- **`PlayerMirror` (`Ui/PlayerMirror.cs`)**: Zero-opacity WPF automation controls in `MirrorHost` providing UIA/screen-reader accessibility.

---

## 2. `libmpv-2.dll` Integration & Lifecycle (`Player/Mpv.cs`, `Player/MpvHost.cs`)

### P/Invoke Bindings (`Player/Mpv.cs`)
`Mpv` imports 10 C-API functions directly from `libmpv-2.dll` (placed next to `Lumina.exe` via `Lumina.csproj`):
- Lifecycle: `mpv_create`, `mpv_initialize`, `mpv_terminate_destroy`, `mpv_wakeup`, `mpv_wait_event`, `mpv_free`
- Options & Properties: `mpv_set_option_string`, `mpv_set_property_string`, `mpv_get_property_string`
- Commands: `mpv_command`, `mpv_command_async` (UTF-8 `CoTaskMem` pointer arrays)

### Native Host & Touch/Pen Passthrough (`Player/MpvHost.cs`)
- Inherits `System.Windows.Interop.HwndHost`, creating a Win32 `"static"` child window (`WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN`).
- **Touch/Pen Fix (`PassInputThrough`)**: `mpv` spawns its own internal child window inside `MpvHost.Hwnd`. While mouse events already reach WPF, touch/pen input would be swallowed by mpv's child window. `PassInputThrough()` polls `EnumChildWindows` (every 150 ms up to 6 s), subclasses each child HWND via `SetWindowLongPtrW(GWLP_WNDPROC)`, and returns `HTTRANSPARENT (-1)` for `WM_NCHITTEST` (`0x0084`) so touch/pen input flows to WPF `MouseForwarder`.

### Initialization & Option Precedence
Every `Play()` call tears down any existing `Mpv` and `MpvHost` (`StopPlayback()`) and constructs a fresh `new Mpv(host.Hwnd, AppContext.BaseDirectory, AppSettings.MpvExtra())`. Before `mpv_initialize`, `Mpv` applies options in strict order (later lines win):
1. `wid = hostHwnd`, `config = "no"`, `config-dir = <BaseDirectory>`
2. `input-conf = <BaseDirectory>\input.conf`
3. Base lines from [mpv.conf](../../src/Lumina/mpv.conf)
4. `scripts = <BaseDirectory>\scripts\lumina-osc.lua`
5. `AppSettings.MpvLines()` (non-default `Catalog` settings, `input.generated.conf` if custom shortcuts exist, `screenshot-directory`, `af=<AudioFx>`, startup `volume`, `script-opts=lumina-osc-...`)
6. Extracted font dir (`osd-fonts-dir` / `sub-fonts-dir` if `Garet-Book.ttf` exists, else `script-opts-append=lumina-osc-font=system`)
7. User `%APPDATA%\mpv\mpv.conf` via `UserMpvConf.Load()` (if `advanced.userMpvConf == true`; strips `[profile]` blocks and blocks window/OSC/script-breaking options)
8. `Config.MpvOptions` (Settings → Advanced → Extra mpv options)

Invalid option lines are recorded in `Mpv.BadOptions` rather than throwing, and surfaced as an OSD toast.

### Event Pump & Disposal
A background thread (`"mpv-events"`) polls `mpv_wait_event(h, 0.25)` and raises `FileLoaded`, `EndFile`, `PlaybackFailed` (when `reason == 4`), `ClientMessage`, and `ShutDown`. `Dispose()` sets `_stop = true`, calls `mpv_wakeup(h)`, joins `"mpv-events"`, and calls `mpv_terminate_destroy(h)`.

---

## 3. Playback Pipeline Diagram

```mermaid
flowchart LR
    WPF["MainWindow & MouseForwarder"] -->|"PreviewKeyDown / Mouse / Touch -> CommandAsync"| MpvCSharp["Mpv.cs (P/Invoke + mpv-events thread)"]
    MpvCSharp -->|"mpv_command / set_property"| LibMpv["libmpv-2.dll (D3D11VA / gpu-next / WASAPI)"]
    LibMpv -->|"Renders video into"| ChildHWND["MpvHost Child HWND"]
    LibMpv <-->|"observe_property / script-message"| LuaOSC["lumina-osc.lua (ASS OSD 30Hz)"]
    LuaOSC -->|"EventClientMessage (lumina-*)"| MpvCSharp
    MpvCSharp -->|"Dispatcher.BeginInvoke"| WPF
    WPF -->|"lumina-thumb <t> <x> <y>"| SeekWin["SeekPreview Owned Window"]
    WPF -->|"400ms poll"| Mirror["PlayerMirror (UIA)"]
```

---

## 4. C# ↔ `lumina-osc.lua` Communication Protocol

### C# → Lua (`_mpv.Command("script-message", ...)`)
- **Appearance & Layout**: `lumina-accent <hex>`, `lumina-do style <modern|vlc|classic|floating>`, `lumina-controls <btn+btn...>`, `lumina-fullscreen-state <yes|no>`, `lumina-mini-state <yes|no>`.
- **Feedback & Metadata**: `lumina-toast <text> <ms>`, `lumina-title <title> <sub_line>`, `lumina-neighbors <prev> <next>`.
- **State Sync (JSON)**: `lumina-queue`, `lumina-fx-state`, `lumina-bookmarks`, `lumina-segments` (`auto`, `marks`, `segments`, `upnext`), `lumina-sleep-state`, `lumina-record-state`, `lumina-thumbs-state`, `lumina-substyle-apply <delay> <scale> <pos>`.
- **High-Frequency Pointer/Touch**: `lumina-drag <x> <y>`, `lumina-touch <phase> <x> <y>` (dispatched via `mpv_command_async` so dragging never stalls WPF).
- **Test Seams**: `lumina-do <action> [arg]` (`sync`, `click`, `panel-open`, `gear-open`, `queue-open`, `draw-test`, `layout-test`, `thumb-test`, `wheel-at`).

### Lua → C# (`mp.commandv("script-message", ...)` → `Mpv.ClientMessage`)
- **Transport / Nav**: `lumina-eof` (on `eof-reached == true`), `lumina-next`, `lumina-prev`, `lumina-fullscreen`, `lumina-exit-fullscreen`, `lumina-miniplayer`, `lumina-jump`, `lumina-info`.
- **Subtitles**: `lumina-subs`, `lumina-subs-pick`, `lumina-substyle <delay> <scale> <pos>`.
- **Bookmarks & Skip Marks**: `lumina-bookmark`, `lumina-bookmark-clear`, `lumina-mark <kind> <edge> <time>`, `lumina-mark-clear`, `lumina-upnext-cancel`.
- **Audio, Queue, Sleep, Record, Thumbs**: `lumina-fx <cmd> [arg]`, `lumina-audio-device <name>`, `lumina-queue-*`, `lumina-sleep <cmd>`, `lumina-record`, `lumina-thumb <t> <x> <y>`, `lumina-thumb-hide`, `lumina-thumbs-toggle`.

### Property Observation & Test IPC
`lumina-osc.lua` observes `pause`, `eof-reached`, `speed`, `sid`, `aid`, `paused-for-cache`, `osd-dimensions`, `time-pos`, `duration`, `volume`, `mute`, `volume-max`, and publishes state under `user-data/lumina/*` (for automated UI tests; `MainWindow` also writes `user-data/lumina/taskbar`).

---

## 5. Subsystems Inside Playback

1. **Hardware Decoding & Rendering**: Default `vo=gpu-next`, `gpu-api=d3d11`, `hwdec=d3d11va,d3d11va-copy`, `video-sync=audio`, bilinear scalers for smooth 4K/HDR playback on integrated GPUs.
2. **HDR Support**: `hdr-compute-peak=yes` and `target-colorspace-hint=yes` by default; live OSC panel inspects `video-params/gamma` (`pq`/`hlg`), `video-params/primaries`, and cycles `tone-mapping`, `target-peak`, `hdr-compute-peak`, and `target-colorspace-hint`.
3. **Audio Processing (`Player/AudioFx.cs`)**: Composes `lavfi=[...]` graphs combining 10-band EQ (with automatic negative gain headroom trim), compressor, spatial effects (`crossfeed`/`aecho`), stereo width (`extrastereo`), loudness normalization (`dynaudnorm`), and night mode. Also supports WASAPI exclusive (`audio-exclusive=yes`) and S/PDIF bitstream passthrough.
4. **Subtitles (`Subtitles/SubStyle.cs`, `OpenSubtitles.cs`)**: Supports embedded tracks, fuzzy/exact sidecar loading, per-file `(Delay, Scale, Position)` saved in `kv('substyle:...')`, and in-player OpenSubtitles hash/query pickup.
5. **Skip Marks & Up Next (`Library/SkipMarks.cs`)**: Merges file-scoped marks, season-scoped marks, and chapter-name regex matches; shows a dedicated `skip_ov` overlay even when main controls are hidden, auto-skips intros/recaps once if enabled, and runs a 10-second Up Next episode countdown.
6. **Thumbnails & Recording**: `Thumbnails.Generate` spawns a headless `Mpv(IntPtr.Zero, ...)` with `vo=image` on a `BelowNormal` task to capture 12–120 JPEGs (`240px` wide) into `%LOCALAPPDATA%\Lumina\thumbs\`. `Recorder.cs` records network streams (`://`) via `stream-record` after checking for `>= 500 MiB` free disk space.
7. **Fullscreen & Miniplayer (`Fullscreen.cs`, `MiniGeometry.cs`)**: Fullscreen cannot use mpv's built-in `fs` (since mpv renders into a child HWND), so `Fullscreen` transitions `MainWindow` to borderless `Topmost`, suppresses Win11 DWM rounded corners/borders (`DWMWA_WINDOW_CORNER_PREFERENCE`, `DWMWA_BORDER_COLOR`), and shrinks 1 px on auto-hide taskbar edges with `TaskbarReveal`. Miniplayer locks `MainWindow` to bottom-right (`480 px` wide default, `280x160` min) and triggers `lumina-osc.lua` compact layout.
8. **Shortcuts & External Players**: `Shortcuts.cs` manages 28 rebindable actions (`input.generated.conf` + live `keybind` updates). `ExternalPlayer.cs` detects VLC/MPC/PotPlayer/mpv/mpv.net and tracks resume position via mpv named pipe IPC or VLC HTTP `/requests/status.json`.

---

## 6. Coupling Assessment

- **Easily Extensible / Decoupled**: `AudioFx`, `Shortcuts`, `MpvKeys`, `MiniGeometry`, `SleepTimer`, `Recorder`, `Thumbnails`, `ExternalPlayer`, `SkipMarks`, `UserMpvConf`, and `Mpv.cs` itself have clean boundaries and minimal/no WPF coupling.
- **Tightly Coupled**:
  - `MainWindow.xaml.cs` owns `Mpv`, `MpvHost`, `PlaybackSession`, `PlayerMirror`, `SeekPreview`, `SleepTimer`, `PlaybackQueue`, `ClientMessage` routing, and database progress writes (`Db.SaveProgress`).
  - Destroying and recreating `Mpv` + `MpvHost` on every file change forces queue, sleep timer, and subtitle/UI state resynchronization on `MainWindow`.
  - Redundant polling: `PlaybackSession` (1s), `PlayerMirror` (400ms), `MainWindow.UpdateTaskbar` (1s), and `lumina-osc.lua` (`observe_property` + 33ms draw tick) all query mpv properties independently.
