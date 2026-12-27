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

- Use **Intel QuickSync (`obs_qsv11_v2`)** on the GPU that owns your display if you play on an Optimus laptop with a small dGPU.
- Keep **Preview disabled**, set **Process Priority** to **Below Normal**, use a single AAC audio track, and use **30 FPS** (`1080p30` or `720p30`) if 60 FPS capture drops game frame pacing.
- If you use Bluetooth headphones, pin OBS **Mic/Aux** to your built-in microphone instead of `Default` so Windows doesn't drop the headset into Hands-Free mono mode.

## License

MIT
