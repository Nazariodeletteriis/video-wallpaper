# Video Wallpaper

Free, open-source animated wallpaper for Windows: pick an `.mp4` and it plays in a loop behind your desktop icons.
Small, no account, no subscription. *(In italiano: sfondo animato gratuito per Windows, scegli un mp4 e va in loop dietro le icone.)*

> **Status: early release.** Tested on Windows 11 24H2+ only. The Windows 10 / pre-24H2 code path exists but is untested.
> Full-featured, free alternative: [Lively Wallpaper](https://github.com/rocksdanister/lively) (GitHub build).

## Features
- Video in loop behind the desktop icons.
- **Library window**: pick any folder, every video inside it shows up; import single files or a whole folder; remove a video from its card; clean names (`kgtMwdAyTU-zenitsu-thunder-breathing-live-wallpaper` becomes `zenitsu-thunder-breathing`).
- **Multi-monitor**: one stretched video across all screens, the same video on every screen, or a different video per screen (landscape and portrait monitors supported). Live to-scale preview of every layout before you apply it, and an "Identify" button that flashes the screen numbers.
- **Fit modes**: fill (crop), fit (letterbox) or stretch.
- **Download from a site**: paste a [DesktopHut](https://www.desktophut.com/) page or category URL, browse the wallpapers and download them straight into your folder (video wallpapers only; Wallpaper Engine scenes are not playable and are skipped). For personal use; the wallpapers belong to their authors.
- **Optimize video** (needs ffmpeg, downloaded on request): replaces a heavy video with a light 1080p/30 fps copy to save disk space and CPU.
- Tray icon: pause/resume, start with Windows, quit. Automatic pause when a maximized/fullscreen window covers a monitor and when the screen is locked; optional pause on battery.
- Re-attaches by itself if Explorer restarts or the display layout changes.
- Single instance; your choices are remembered (`%APPDATA%\VideoWallpaper`).

## Build
No SDK needed: it compiles with the `csc.exe` that ships with Windows (.NET Framework 4).
From WSL: `./build.sh [output-dir]` (default `C:\Users\Public\vwproto`). From Windows, use the same `csc` flags found in `build.sh`.
Close the running app first (tray icon, Exit), otherwise the `.exe` is locked.

## How it works
Sends `0x052C` to `Progman` so the shell creates a `WorkerW`, then places one layered native child window per monitor (or one over the whole virtual desktop in stretched mode) right under `SHELLDLL_DefView`
and hosts a WPF `MediaElement` inside each. Note: `WS_EX_LAYERED` cannot be applied to a WPF window after creation, hence the native host windows.

## Roadmap
Signed releases (SmartScreen), lighter decoder, smoother loop point, automatic naming from the video content.

## License
GPL-3.0, see [LICENSE](LICENSE).
