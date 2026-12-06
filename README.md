# Red Alert 3 1.12 High FPS (60 / 120 fps)

**English** | [简体中文](README.zh-CN.md)

Unlocks the 30 fps limit of *Command & Conquer: Red Alert 3* **retail / Origin version 1.12** (`Data\ra3_1.12.game`). You can pick 60 or 120 fps, and the game keeps its normal speed. An optional **camera upgrade** gives a wider zoom range and a free tilt with the middle mouse button.

Author: **Richard Jin**

## Features

- **Normal game speed:** game logic still runs at 15 ticks per second on a real-time clock. Unit movement, animation, particles, camera, construction and UI run at the same speed as stock 30 fps.
- **Smooth motion:** units, turrets and vehicle sway are interpolated every drawn frame.
- **Camera upgrade (default, optional):**
  - Zoom range doubled: you can zoom out to 2× the game's (or mod's) maximum height and in to 0.5× its minimum.
  - Comfortable starting view: a match starts at height 260 (or the game's / mod's own maximum if that is lower), not at the far end of the wider range.
  - Nothing disappears when zoomed out: the far clipping distance goes from 1800 to 5760, so map edges, units and effects stay visible.
  - Hold the **middle mouse button and drag up / down** to tilt the camera, from close to level to almost straight down. Dragging left / right still rotates, and a middle click still resets the view.
- **Install once:** after that, every way of starting the game uses the new settings (launcher / control center, mods, shortcuts).
- **4 GB patch:** the 4 GB (LARGE_ADDRESS_AWARE) flag is set, and an existing 4 GB patch is kept.
- **Safe install:** every patched byte is checked against the original 1.12 code first. If anything differs, nothing is written. The original file is backed up, and uninstall restores it byte for byte.

## Install

1. Download `RA3-HighFPS-1.12-v1.1.1.zip` from the latest release and unzip it.
2. Copy `RA3-HighFPS-Installer.exe` into your Red Alert 3 folder, where `RA3.exe` is. A subfolder of it also works.
3. Quit the game, then double-click the installer and accept the administrator prompt.
4. Type a number and press Enter:

| Key | Action |
|---|---|
| `1` | 60 fps + camera upgrade (recommended) |
| `2` | 120 fps + camera upgrade |
| `3` | Uninstall (restore the original file) |
| `4` | 60 fps, stock camera |
| `5` | 120 fps, stock camera |
| `0` | Exit |

To switch to another option, run the installer again and pick it. The file is rebuilt from the backup, so you never stack patches. The installer shows English or Chinese depending on your Windows language.

**Upgrading from v1.0:** just run the new installer and pick an option. v1.0 installs show up as "stock camera".

Choose a frame rate your PC can hold in big battles. The RA3 engine runs on one CPU core, so late-game frame rate depends mostly on the CPU. Zooming far out puts more units on screen and costs more CPU too.

## Camera controls (with the camera upgrade)

| Input | Effect |
|---|---|
| Mouse wheel | Zoom in / out, now over a wider range |
| Middle button + drag left / right | Rotate (unchanged) |
| Middle button + drag up / down | Tilt the camera (new) |
| Middle click | Reset the view (unchanged) |

Tilting is ignored while the game locks the camera (cutscenes, scripted camera moves), the same way the game blocks zooming there.

Because the game sets the camera angle by how far the current height is between the minimum and maximum, the default angle at a given height is a little flatter than before. Tilt to taste.

## Compatibility

| Item | Status |
|---|---|
| Remix | Tested, works |
| Armor Rush (AR) | Tested, works |
| Corona | **Does not work** |
| Cheat Engine trainers for 1.12 (e.g. the "+31" trainer) | Works with the frame-rate patch (tested). Its version check and its 22 code hooks don't touch any patched place, including its "Zoom" cheat (checked in the code). |
| Other 4 GB patchers | Fine, before or after |
| Other frame-rate unlockers (e.g. d3d9.dll-based) | **Do not combine**, remove them first |
| Game repair / reinstall / official patches | They overwrite the game file. Run the installer again afterwards. |

Mods that start the standard 1.12 game (`ra3_1.12.game` with `-modConfig`) generally work. The camera upgrade scales whatever zoom limits a mod sets, so each mod keeps its own proportions.

## Notes

- Tested in single-player and replays only. Uninstall before playing online.
- Known limits: falling trees and lamp posts are not interpolated, and floating text may run slightly fast.
- Steam version 1.13 and Uprising are not supported.
- The installer is not code-signed and needs administrator rights to change the game file, so some antivirus programs may warn about it. The full source is in this repository.

## What the installer changes

- Backs up `Data\ra3_1.12.game` as `Data\ra3_1.12.game.fps-original`.
- Adds a small code section to `ra3_1.12.game` (`.fps60c` / `.fps120c` with the camera upgrade, `.fps60` / `.fps120` without it, about 2.4 KB) and rewrites 110 places in the engine (104 without the camera upgrade).
- Sets the 4 GB flag and recomputes the PE checksum.

## How it works (short)

The SAGE engine runs game logic at 15 Hz. Each tick is split into 6 sub-steps, and stock 30 fps draws 2 frames per tick. Many effects count one drawn frame as 1/30 s, so a plain frame-rate unlock speeds them up.

This patch:

- **Schedules logic by real time:** sub-steps 1–3 run at tick start and 4–6 after 33 ms.
- **Computes interpolation from real time** on every drawn frame.
- **Adds a 30 Hz clock:** effects that counted drawn frames (fades, particles, tracers, lasers, lightning, camera shake, UI timers, construction progress, vehicle sway) now follow that clock.
- **Rescales camera input:** pan, zoom and rotation are scaled by the real frame time.
- **Keeps the exact rate:** the frame limiter carries the fraction of a millisecond, so the target rate is held exactly.

Camera upgrade:

- **Zoom range:** the camera controller's min / max height getters are replaced, so all engine code that reads the limits sees the scaled values. The two places that set the starting height (which used the maximum) use 260 instead.
- **Far plane:** the fixed 1800 far clipping distance is raised to 5760.
- **Tilt:** every drawn frame, while the middle button is held in the game window, the vertical mouse movement is added to the view's pitch offset (the same value the engine's own pitch control uses) and the camera is rebuilt.

## Building from source

Requires only the .NET Framework 4 compiler that ships with Windows:

```
build.cmd
```

Output: `out\RA3-HighFPS-Installer.exe`. Command-line options (`-install 60|120 [-nocam]`, `-uninstall`, `-verify <file>`, `-lang en|zh`) are listed at the top of [`src/RA3Fps112.cs`](src/RA3Fps112.cs).

## License

Copyright (C) 2026 Richard Jin. Released under the [GNU General Public License v3.0](LICENSE).

Command & Conquer and Red Alert are trademarks of Electronic Arts. This project is not affiliated with EA.

This work is a modified version of RA3 High FPS by lemiqx (GPL-3.0). The original notice is kept in [NOTICE.txt](NOTICE.txt), as the license requires.
