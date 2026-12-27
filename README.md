# local-clip

A small Windows tray helper that saves OBS Replay Buffer clips locally with a configurable hotkey, zero external dependencies, and automatic start/stop when a game opens or closes.

Built because cloud clipping apps use extra RAM/background services and I just wanted local MP4 clips without keeping OBS running all day.

## Features

- **Zero dependencies:** compiles with Windows' built-in .NET Framework `csc.exe` (~50 KB executable).
- **Configurable hotkey:** defaults to `Ctrl + Alt + F10`, adjustable in `config.json`.
- **Optional per-keyboard lock:** listens to all keyboards by default (`"deviceFilter": []`), or restrict it to a specific keyboard (e.g. built-in laptop keyboard only) via Win32 Raw Input device IDs.
- **Lightweight game watcher:** single-pass `EnumWindows` check every 10 seconds (only inspects visible titled windows, never scans all background processes).
- **OBS WebSocket v5:** reads your port and password directly from OBS's own `obs-websocket/config.json`.
- **Silent by default:** no overlay, no telemetry, no account required.

## Requirements

- Windows 10 or 11 (.NET Framework 4.8, pre-installed)
- [OBS Studio](https://obsproject.com/) 28+ with:
  - A profile and scene collection configured with **Replay Buffer** enabled (e.g. named `Replay`)
  - **Tools → WebSocket Server Settings → Enable WebSocket server**

## Build & Run

```powershell
git clone https://github.com/jjkingty/local-clip.git
cd local-clip
.\build.ps1
.\bin\LocalClip.exe --self-test
.\bin\LocalClip.exe
```

On first run, `LocalClip.exe` creates `config.json` next to the executable. Edit it to change the hotkey, OBS profile/collection names, clips folder, or optional `deviceFilter`.

To auto-start on login, put a shortcut to `bin\LocalClip.exe` in `shell:startup`.

## Configuration (`config.json`)

```json
{
  "hotkey": {
    "modifiers": ["Ctrl", "Alt"],
    "key": "F10",
    "rolloverMs": 400,
    "cooldownMs": 3000
  },
  "deviceFilter": [],
  "obs": {
    "exePath": "C:\\Program Files\\obs-studio\\bin\\64bit\\obs64.exe",
    "profile": "Replay",
    "collection": "Replay",
    "clipsDir": "",
    "wsHost": "127.0.0.1",
    "wsPort": 0,
    "autoStartForGames": true,
    "watcherIntervalSeconds": 10,
    "exitGraceSeconds": 30
  },
  "notifications": {
    "sound": true,
    "balloon": true
  }
}
```

- `hotkey.modifiers`: any combination of `Ctrl`, `Alt`, `Shift`, or `[]` for a single key.
- `hotkey.key`: key name such as `F1`-`F24`, `A`-`Z`, `0`-`9`, `NumpadAdd`, `NumpadEnter`, `OemPlus`, `Enter`, etc.
- `deviceFilter`: leave empty to accept every keyboard, or open **Device Inspector** from the tray menu to copy a substring token from one keyboard's Raw Input ID (for example `["ACPI#MSFT0001"]`).
- `obs.clipsDir`: leave empty to default to `%USERPROFILE%\Videos\Clips`.
- `obs.wsPort`: leave `0` to read port and auth directly from OBS WebSocket config.

## CLI Flags

- `--self-test` — runs built-in unit checks for hotkey matching, device filtering, WebSocket auth token derivation, watcher state transitions, and window enumeration.
- `--trigger` — sends a single `SaveReplayBuffer` request to OBS and exits `0` on success.

## Low-Impact OBS Tips (Especially Laptops)

These settings come from controlled CPU+GPU frame-pacing benchmarks on a dual-GPU (Optimus) laptop:

- **Do NOT set Process Priority to `Below Normal`.** Under heavy CPU load, `Below Normal` starves OBS's DXGI frame acquisition and causes multi-second capture stalls (13–15% dropped/skipped frames in our tests). Keep **Process Priority** at **`Normal`**, or **`Above Normal`** when playing CPU-heavy games (`0%` dropped frames).
- **Use a 2-minute (`120 s`) Replay Buffer** (`~75–100 MB` RAM). It is lighter than a 5-minute buffer while still long enough for full fights/rounds.
- **Capture on the GPU that owns your display.** On Optimus laptops where the screen is wired to Intel Iris Xe, pin `obs64.exe` to **Power Saving (iGPU)** in Windows Graphics settings, use **DXGI Desktop Duplication**, and encode with **Intel QuickSync (`obs_qsv11_v2`)** (`TU7`, `bframes=0`, `latency=normal`). Using WGC on the dGPU adds extra DWM copy overhead and drops game FPS.
- **Match Base and Output resolution to `1280×720` (`720p30`).** Setting both Base Canvas and Output to `1280×720` (4500 kbps) avoids a full 1080p render + downscale pass. Under heavy 4-thread CPU+GPU load in our full-frame benchmark, `720p30` beat `720p60` by **+17% on 1% low FPS** (`150.4` vs `128.5 FPS`), **+20% on 0.1% low FPS** (`104.4` vs `87.3 FPS`), and cut max frame time (`10.9 ms` vs `13.1 ms`) with `0%` dropped frames. After changing Base resolution, right-click **Display Capture → Transform → Fit to screen** (in OBS scene JSON, `bounds_rel` uses half-height normalized units: `3.5556 × 2.0` for full 16:9).
- **Keep Preview disabled**, disable **Browser Source Hardware Acceleration**, and record a **single AAC audio track** (`128 kbps`, `hybrid_mp4`).
- **Pin video-playing browsers to the iGPU** (Windows Graphics settings → Power Saving) and **disable unused vendor overlays** (such as NVIDIA ShadowPlay / Highlights) so you aren't silently double-recording.
- **Bluetooth headsets:** pin OBS **Mic/Aux** to your built-in or standalone microphone instead of `Default` so Windows keeps your headset in 48 kHz stereo instead of switching into Hands-Free mono mode.

## License

MIT
