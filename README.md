# mzry

A minimalist, dark desktop browser for Windows 10. Built with C#, .NET 8, WPF, WebView2 (Evergreen) and SQLite.

## Download

Get **`mzry-setup.exe`** from the [latest release](https://github.com/vkfq/mzry/releases/latest) and run it. It installs for your user only (no admin), and the WebView2 runtime is installed too if Windows doesn't have it. To make mzry your default browser: *Settings → Navegador padrão → Definir…*, then pick mzry under *Web browser*.

Highlights: live frosted glass panels, spring-physics animations, a customizable clock start page, built-in ad and tracker blocking (EasyList/EasyPrivacy), history kept in memory only, F11 full screen, pt-BR and English.

The installer isn't code-signed, so Windows SmartScreen may warn on first run: choose *More info → Run anyway*.

## Screenshots

| Start page | Settings |
|---|---|
| ![Start page](docs/start-page.png) | ![Settings](docs/settings.png) |

## Contributing

Bug reports, ideas and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for how to build and test.

## Build output

- **App:** `dist\app\mzry.exe` (self-contained, so no .NET install is needed)
- **Installer:** `dist\mzry-setup.exe`
- **Uninstaller:** installed as `mzry-uninstall.exe`, or use *Settings → Apps*

## Build

Requires the .NET 8 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

This script:

1. Publishes the app (self-contained win-x64, ReadyToRun) to `dist\app`.
2. Builds the uninstaller.
3. Packs `payload.zip`.
4. Builds `dist\mzry-setup.exe`.

Use `tools\publish.ps1` to build the app only.

## Installer

`mzry-setup.exe` is a .NET Framework 4.8 program. That framework ships with Windows 10, so the installer itself needs no extra runtime. It installs for the current user only, with no admin rights, to `%LOCALAPPDATA%\Programs\mzry`.

What it does:

- Creates a Start menu shortcut, plus an optional desktop shortcut.
- Registers an entry under *Apps & features* (HKCU).
- Extracts into a staging folder and checks every file against a SHA-256 manifest made at build time. Only then does it replace the installed copy, so a broken or interrupted install never leaves a half-written app behind. Only one installer can run at a time. Log: `%TEMP%\mzry-setup.log`.
- Installs the **Microsoft Edge WebView2 Runtime** only if it is missing. It downloads Microsoft's official Evergreen bootstrapper and runs it with `/silent /install`.
- It installs **no** services, scheduled tasks, autoruns or updaters.

Command-line switches:

- `mzry-setup.exe /silent` installs without a UI.
- `mzry-uninstall.exe /quiet` uninstalls without prompts and keeps user data. The interactive uninstall asks whether to delete `%LOCALAPPDATA%\mzry`.

## Architecture

```
src/mzry/
  App.xaml.cs            startup order, single instance (mutex + named pipe), multi-window, shutdown
  Core/
    AppData.cs           %LOCALAPPDATA%\mzry: profile\, filters\, mzry.db (SQLite: settings, filter list metadata)
    SessionHistory.cs    in-memory history only (normal / incognito stores)
    AdBlock/             FilterEngine (ABP syntax, token index) + FilterListService (EasyList/EasyPrivacy)
    Downloads.cs         download items shared across windows
    Loc.cs               pt-BR (default) / en strings
    Motion.cs            spring easing, interruptible animations, tactile press/hover
    Sounds.cs            UI sounds synthesized in memory (no audio assets), played via winmm
    BenchMonitor.cs      frame/latency probe, only when MZRY_BENCH_LOG is set
    Physics.cs           Render-loop spring physics (velocity carries over when retargeted, throw on release)
    Native.cs            Win32/DWM interop (rounded regions for window and page, maximize fit)
  Browser/BrowserTab.cs  one WebView2 per tab: settings, blocking, context menu, downloads, permissions
  UI/                    MainWindow, TabStrip, SearchPopup, Panels (history/settings/downloads/context menu), GlassOverlay
  Assets/inject.js       Ctrl/middle-click link → background tab, mouse X1/X2 → back/forward
installer/Setup          mzry-setup.exe (net48 WPF, embeds payload.zip)
installer/Uninstall      mzry-uninstall.exe (net48)
tests/FilterCheck        filter engine check against the real lists (16 cases + throughput)
tools/                   publish, build-installer, bench, dev harness
```

### Startup order

1. Purge stale history state. This covers crashes and kills.
2. Load settings.
3. Check for the WebView2 runtime.
4. Create the WebView2 environment, in parallel with the first window showing the mzry mark.
5. Load the filter lists, from cache first.

There are no artificial delays.

### History

History is kept in memory only. Chromium's own history artifacts are deleted at every startup, so history starts empty even after a crash. They are deleted again after the browser process exits on shutdown. The deleted files are:

- History
- Visited Links
- Top Sites
- Shortcuts
- Favicons
- Network Action Predictor
- Sessions

Cookies, logins, cache and storage persist. *Settings → Site data* clears them on demand.

### Incognito

Incognito windows use WebView2's `IsInPrivateModeEnabled`. They never write to normal history. Their in-memory data is dropped when the last incognito window closes.

### Ad and tracker blocking

All requests go through a native filter engine via `WebResourceRequested`, covering all frames, workers and resource types. The engine supports:

- ABP network syntax: `||`, `|`, `^`, `*`
- Resource-type options
- `$third-party` and `$domain=`
- `@@` exceptions and `$document` allow-listing

Matching uses a token index: rules are bucketed by a hashed literal token. Unsupported options and regex rules are skipped, so nothing is matched naively. The top-level document is never blocked.

Measured with `tests\FilterCheck` against the live lists:

| Measure | Result |
|---|---|
| Rules loaded | ~109k |
| Parse time | ~180 ms |
| Managed heap | ~23 MB |
| Match time | ~6 µs per request |

The lists are refreshed only at launch, with a conditional GET. When offline, mzry uses the cached copy.

### Windows 10 notes

Windows 10 has no public API for rounded corners or Mica. So:

- The main window is clipped with a window region.
- The floating glass panels draw their own frosted glass (Windows 10 DWM acrylic can't have rounded corners). The owner's chrome is snapshotted when a panel opens. The page behind it is streamed with the DevTools screencast at quarter resolution, which sends frames only when the page repaints. The blur runs on the GPU (WPF `BlurEffect`), with a saturation lift and a veil that thickens only over bright content.
- Cost while a panel is open: about 0 extra in the page process over a still page. Over a page animating at 60 fps it is about 0.4 of a core (page + shell), measured on the test machine. Nothing runs while no panel is open.
- If the page can't be captured, panels fall back to a translucent dark fill.
- Maximize is corrected to the monitor's work area, so the window never covers the taskbar.

## Benchmarks

Run with `powershell -ExecutionPolicy Bypass -File tools\bench.ps1`. Results are written to `bench\results.json`.

Memory and CPU always cover the **whole process tree**: `mzry.exe` plus every `msedgewebview2.exe` descendant. Memory is *private bytes*; working set is listed next to it. CPU is the share of one core.

**Test machine:**

| | |
|---|---|
| OS | Windows 10 Pro 19045 |
| CPU | Ryzen 5 1600 (12 threads) |
| RAM | 16 GB |
| WebView2 | 158.0.4370.61 |
| Build | Release, self-contained, ReadyToRun |
| Date | 2026-12-06 |

| # | Scenario | Result |
|---|---|---|
| 1 | Cold start (launch → ready for input) | 1368 ms. First launch after publish; the OS file cache was partly warm, not a cold boot. |
| 2 | Warm start, 5 runs | 718–756 ms, median 737 ms |
| 3 | Idle, 1 tab (Wikipedia) | 7 processes, 386 MB private (515 MB working set), 1.0% CPU |
| 4 | Idle, 5 tabs | 11 processes, 578 MB private (887 MB WS), 1.1% CPU |
| 5 | Idle, 10 tabs | 16 processes, 778 MB private (1265 MB WS), 2.3% CPU |
| 6 | Sustained idle, empty window, 30 s | 1 process, 165 MB private, 0.16% CPU. No timers run while idle. |
| 7 | Heavy sites, 5 tabs (YouTube, CNN, Reddit, Amazon, NYT), loaded | 18 processes, 970–1008 MB private (~1.6 GB WS), 9–17% CPU from page scripts. See note below. |
| 8 | UI during heavy loading | Frame p95 12–17 ms; UI-thread lag p95 20–88 ms, max ~200 ms during WebView2 controller creation |
| 8b | Rapid Ctrl+W, 10 tabs at ~30/s | All 10 closed in 486 ms, window stays open on the search state. Frame p95 21.5 ms; UI lag p95 40 ms, max 97 ms. The tree drops to 1 process. |
| 9 | Animation smoothness (search pop-up, settings and history panels, ×3) | 1605 frames, avg 13.5 ms, p95 16.4 ms; 32 frames over 25 ms, 1 over 50 ms |
| 10 | Multiple windows, 3 windows × 3 tabs | One mzry process (single instance), 19 processes, 1062 MB private, 5.4% CPU |

**Caveats:**

- **Scenario 7:** in the first full suite run, the WebView2 tree had disappeared by the time it was measured (1 process, 183 MB). This could not be reproduced. Two isolated re-runs of the exact same scenario measured 18 processes and 970 / 1008 MB, and those are the numbers above. Bench mode now logs any WebView2 `ProcessFailed` event, so a recurrence will be diagnosable.
- **NYT result:** NYT served a bot-check page to the automated run, so its share is not representative.
- **Network-dependent numbers:** idle and heavy memory depend on page content and the network at the time of measurement.
- **Frame timing:** measured with WPF `CompositionTarget.Rendering`, i.e. WPF's UI thread. Page rendering inside WebView2 runs in Chromium's GPU process and is not included.
- **Cold start:** a true cold start, after a reboot with an empty file cache, will be slower than 1368 ms.

## Verified behavior

Each item below was checked in the running app.

- **Search pop-up:** live frosted glass (no dimming); placeholder phrases swap with a blur crossfade; URL vs Google detection; session-only suggestions.
- **Tabs:**
  - Favicons, spinner and globe fallback
  - Shrinking to a compact mode (20 tabs)
  - Middle-click and Ctrl+click open background tabs
  - Animated drag reorder
- **Keyboard:**
  - Ctrl+Shift+T restores tabs in LIFO order.
  - Held Ctrl+W closes every tab and the window stays open.
- **Mouse:** X1/X2 go back and forward exactly one step.
- **Context menu:** three items, including on linked images.
- **Panels:** Ctrl+H history and Ctrl+I settings, with real blur.
- **Downloads:** native Save dialog; the panel auto-closes about 4 s after completion.
- **Incognito:** isolated window with a badge and an indigo frame.
- **Maximize:** respects the taskbar.
- **Shutdown:** all processes exit within 0.5 s. History files are deleted; cookies are kept.
- **Installer:** silent install puts 273 files in `%LOCALAPPDATA%\Programs\mzry` and creates Start menu and desktop shortcuts plus the uninstall entry. The installed app launches from the shortcut. Quiet uninstall removes the folder, shortcuts and registry key, keeps user data, and leaves no processes behind.

**Not yet verified by hand:**

- Camera, location and notification denial (the code sets `Deny` on every `PermissionRequested`)
- Live language switch
- The "Save image as" single-dialog fix
- Hover Cancel and Delete in the download panel
- UI sounds
- The installer's graphical window (the same install code was tested through `/silent`)
- The WebView2 bootstrapper path (the runtime was already present on the test machine)

## Licensing and assets

- **Filter lists:** EasyList and EasyPrivacy are **not bundled**. They are downloaded at runtime from easylist.to and cached locally. The lists are dual-licensed GPLv3 / CC BY-SA 3.0 by The EasyList authors.
- **Emoji:** no Apple emoji or other proprietary emoji assets are included. Pages render emoji with the system font (Segoe UI Emoji).
- **Mark and icon:** the mzry mark is original, drawn procedurally by `tools\make-icon.ps1`.
- **UI sounds:** synthesized at runtime, so the app ships no audio files.
- **Dependencies:**
  - Microsoft.Web.WebView2 (Microsoft license)
  - Microsoft.Data.Sqlite (MIT)
  - .NET (MIT)

## Notes

- **No update mechanism:** mzry has no updater, no update check and no background tasks. WebView2 Evergreen updates itself through Microsoft's own mechanism.
- **.NET 8 support:** .NET 8 reaches end of support in November 2026. Moving to .NET 10 (LTS) only means changing `TargetFramework` once that SDK is installed. The code uses nothing that is specific to .NET 8.
- **Install size:** about 151 MB, almost all of it the self-contained .NET runtime and WPF.

