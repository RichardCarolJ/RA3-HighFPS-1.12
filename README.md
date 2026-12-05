# Red Alert 3 1.12 High FPS (60 / 120 fps)

**English** | [简体中文](README.zh-CN.md)

Unlocks the 30 fps limit of *Command & Conquer: Red Alert 3* **retail / Origin version 1.12** (`Data\ra3_1.12.game`). You can pick 60 or 120 fps, and the game keeps its normal speed.

Author: **Richard Jin**

## Features

- **Normal game speed:** game logic still runs at 15 ticks per second on a real-time clock. Unit movement, animation, particles, camera, construction and UI run at the same speed as stock 30 fps.
- **Smooth motion:** units, turrets and vehicle sway are interpolated every drawn frame.
- **Install once:** after that, every way of starting the game uses the new frame rate (launcher / control center, mods, shortcuts).
- **4 GB patch:** the 4 GB (LARGE_ADDRESS_AWARE) flag is set, and an existing 4 GB patch is kept.
- **Safe install:** every patched byte is checked against the original 1.12 code first. If anything differs, nothing is written. The original file is backed up, and uninstall restores it byte for byte.

## Install

1. Download the latest release and unzip it.
2. Copy `RA3-HighFPS-Installer.exe` into your Red Alert 3 folder, where `RA3.exe` is. A subfolder of it also works.
3. Quit the game, then double-click the installer and accept the administrator prompt.
4. Type `1` for 60 fps or `2` for 120 fps, then press Enter.

To switch between 60 and 120 fps, run the installer again and pick the other option. To uninstall, run it again and pick `3`.

Choose a frame rate your PC can hold in big battles. The RA3 engine runs on one CPU core, so late-game frame rate depends mostly on the CPU.

## Mod compatibility

| Mod | Status |
|---|---|
| Remix | Tested, works |
| Armor Rush (AR) | Tested, works |
| Corona | **Does not work** |

Mods that start the standard 1.12 game (`ra3_1.12.game` with `-modConfig`) generally work.

## Notes

- Do not combine with other frame-rate unlockers. Remove those first.
- Tested in single-player and replays only. Uninstall before playing online.
- Known limits: falling trees and lamp posts are not interpolated, and floating text may run slightly fast.
- Steam version 1.13 and Uprising are not supported.

## What the installer changes

- Backs up `Data\ra3_1.12.game` as `Data\ra3_1.12.game.fps-original`.
- Adds a small code section (`.fps60` / `.fps120`, under 2 KB) to `ra3_1.12.game` and rewrites 104 places in the engine code.
- Sets the 4 GB flag and recomputes the PE checksum.

## How it works (short)

The SAGE engine runs game logic at 15 Hz. Each tick is split into 6 sub-steps, and stock 30 fps draws 2 frames per tick. Many effects count one drawn frame as 1/30 s, so a plain frame-rate unlock speeds them up.

This patch:

- **Schedules logic by real time:** sub-steps 1–3 run at tick start and 4–6 after 33 ms.
- **Computes interpolation from real time** on every drawn frame.
- **Adds a 30 Hz clock:** effects that counted drawn frames (fades, particles, tracers, lasers, lightning, camera shake, UI timers, construction progress, vehicle sway) now follow that clock.
- **Rescales camera input:** pan, zoom and rotation are scaled by the real frame time.
- **Keeps the exact rate:** the frame limiter carries the fraction of a millisecond, so the target rate is held exactly.

## Building from source

Requires only the .NET Framework 4 compiler that ships with Windows:

```
build.cmd
```

Output goes to `out\`: `RA3-HighFPS-Installer.exe` (English UI) and `RA3-HighFPS-Installer-zh.exe` (Chinese UI). Command-line options (`-install 60|120`, `-uninstall`, `-verify <file>`, `-lang en|zh`) are listed at the top of [`src/RA3Fps112.cs`](src/RA3Fps112.cs).

## License

Copyright (C) 2026 Richard Jin. Released under the [GNU General Public License v3.0](LICENSE).

Command & Conquer and Red Alert are trademarks of Electronic Arts. This project is not affiliated with EA.

This work is a modified version of RA3 High FPS by lemiqx (GPL-3.0). The original notice is kept in [NOTICE.txt](NOTICE.txt), as the license requires.
