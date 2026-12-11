# Video Wallpaper

Free, open-source animated wallpaper for Windows: pick an `.mp4` and it plays in a loop behind your desktop icons.
Small, no account, no subscription. *(In italiano: sfondo animato gratuito per Windows, scegli un mp4 e va in loop dietro le icone.)*

> **Status: early MVP.** Tested on Windows 11 24H2+ only. The Windows 10 / pre-24H2 code path exists but is untested.
> Full-featured, free alternative: [Lively Wallpaper](https://github.com/rocksdanister/lively) (GitHub build).

## Features
- Video in loop behind the desktop icons (primary monitor).
- Tray icon: choose video, pause/resume, start with Windows, quit.
- Automatic pause when a maximized/fullscreen window is in front and when the screen is locked.
- On laptops: optional pause on battery (tray menu).
- Re-attaches by itself if Explorer restarts or the display changes.
- Single instance; your choice is remembered.

## Build
No SDK needed: it compiles with the `csc.exe` that ships with Windows (.NET Framework 4).
From WSL: `./build.sh [output-dir]` (default `C:\Users\Public\vwproto`). From Windows, use the same `csc` flags found in `build.sh`.

## How it works
Sends `0x052C` to `Progman` so the shell creates a `WorkerW`, then places a layered native child window right under `SHELLDLL_DefView`
and hosts a WPF `MediaElement` inside it. Note: `WS_EX_LAYERED` cannot be applied to a WPF window after creation, hence the native host window.

## Roadmap
Library window (see `docs/mockup.png`), video optimizer (re-encode to a light H.264), multi-monitor, signed releases.

## License
GPL-3.0, see [LICENSE](LICENSE).
