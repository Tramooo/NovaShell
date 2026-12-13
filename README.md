# NovaShell

**English** · [Italiano](README.it.md)

A desktop shell for Windows 11, inspired by Hyprland and [caelestia-dots](https://github.com/caelestia-dots): side bar,
animated panels, launcher, tiling with workspaces, and colours taken from your wallpaper.
Written in WPF on .NET 10, with [ManagedShell](https://github.com/cairoshell/ManagedShell) for the low-level parts.

> **Status**: early preview, tested only in a virtual machine.

![Three tiled windows](docs/tiling.png)

| Dashboard | Launcher | Settings |
|---|---|---|
| ![Dashboard](docs/dashboard-en.png) | ![Launcher](docs/launcher-en.png) | ![Settings](docs/settings-en.png) |

## Download

From [Releases](https://github.com/Tramooo/NovaShell/releases): extract the zip into a folder and open `NovaShell.exe`.
It needs 64-bit Windows 11. It is not signed yet, so for now try it in a virtual machine.

## What it changes in Windows

NovaShell explains this on first run and asks for consent; it touches nothing before that. While it is open, it:
- hides the taskbar;
- moves and resizes your windows;
- uses the `Win` key;
- if you agree, changes the dark mode and accent colour of Windows, reads notifications, and starts with Windows.

Exiting (`Ctrl+Alt+Shift+Q`) puts everything back. It never goes online: see [PRIVACY.md](PRIVACY.md).

**To uninstall**: Settings (`Win+,`) → System → *Uninstall*, then delete the program folder.

## Features

- **Side bar** with workspaces, open windows, system tray and clock, inside a rounded frame around the screen.
- **Panels** that slide out of the frame: dashboard (calendar, media, CPU, RAM, disk), quick controls and notifications,
  volume and brightness, session.
- **Launcher** for classic and Store apps.
- **Tiling** like Hyprland, with 9 workspaces and windows that slide into place. Primary screen only.
- **Colours from the wallpaper**, for NovaShell and, if you want, for Windows too.
- **Settings** for colours, frame, animations, tiling, panels and shortcuts. Changes apply at once.
- **English and Italian**: it follows the language of Windows, or you choose in Settings → System.

## Shortcuts

| Keys | Action |
|---|---|
| `Win` or `Alt+Space` | Launcher |
| `Win+A` | Notifications and quick controls |
| `Win+0` | Dashboard |
| `Win+,` | NovaShell settings |
| `Win+Enter` | Terminal |
| `Win+arrows` | Move to the next window |
| `Win+Shift+arrows` | Swap with the next window |
| `Win+Ctrl+arrows` | Resize |
| `Win+1…9` | Switch workspace |
| `Win+Shift+1…9` | Move the window to another workspace |
| `Win+F` | Maximize or restore |
| `Win+T` | Float or tile the window |
| `Win+Shift+T` | Pause or resume tiling |
| `Win+Q` | Close the window |
| `Ctrl+Alt+Shift+Q` | Exit NovaShell |
| `Ctrl+Alt+Shift+E` | Exit and reopen explorer |

All except the launcher, arrows, workspaces and the two exit shortcuts can be changed in Settings.
With the mouse: drag a window onto another to swap them, or drag an edge to resize.

## Known limits

- Windows of programs run as administrator can't be moved, and shortcuts don't respond while one is active.
- Some apps have a minimum size and may not fit their tile.
- If NovaShell closes unexpectedly, start it again or run `NovaShell.exe --restore` to bring back windows, taskbar and colours.
- Code comments, the error log and the scripts are in Italian.

## Building

You need the .NET 10 SDK.

```powershell
.\scripts\publish.ps1
```

The result is in `dist\NovaShell`. `NovaShell.exe --beside` runs next to the normal taskbar, without touching windows,
the Win key or Windows colours. The [Italian README](README.it.md) also covers the Hyper-V test setup, replacing
explorer entirely, and the code structure.

## Code signing policy

Releases are **not signed yet**: where Smart App Control is on, Windows blocks them. Don't turn it off for NovaShell.
There is no signing certificate for now. [SignPath Foundation](https://signpath.org), which signs open source projects for free,
asks for a better known project: we will apply again when NovaShell has more users.

Every release is built from the public source by `.github/workflows/build.yml`. Privacy: [PRIVACY.md](PRIVACY.md).

## License

Copyright (C) 2026 NovaShell contributors

NovaShell is free software: you can redistribute it and modify it under the [GNU General Public License](LICENSE),
version 3 or later. It comes **without any warranty**.

*Additional permission under GNU GPL version 3 section 7: you may combine NovaShell with the Microsoft .NET runtime,
WPF, Windows Forms and Windows SDK .NET projections, and convey the resulting work, even where those components
are covered by Microsoft license terms.*

Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
