# NovaShell

**English** · [Italiano](README.it.md)

A desktop shell for Windows 11, inspired by Hyprland and [caelestia-dots](https://github.com/caelestia-dots): side bar,
animated panels, launcher, tiling with workspaces, and colours taken from your wallpaper.
Written in WPF on .NET 10, with [ManagedShell](https://github.com/cairoshell/ManagedShell) for the low-level parts.

> **Made with AI**: the entire project, from the code to the documentation, was made using artificial intelligence.

> **Status**: early preview, tested in a virtual machine and on one PC with two screens.

![Three tiled windows](docs/tiling.png)

Workspaces slide with the mouse (`Win` + middle button):

![Dragging from one workspace to the next](docs/workspace.gif)

| Dashboard | Launcher |
|---|---|
| ![Dashboard](docs/dashboard-en.png) | ![Launcher](docs/launcher-en.png) |
| **Wallpapers** | **Settings** |
| ![Choosing a wallpaper](docs/wallpapers-en.png) | ![Settings](docs/settings-en.png) |

## Download

From [Releases](https://github.com/Tramooo/NovaShell/releases): extract the zip into a folder and open `NovaShell.exe`.
It needs 64-bit Windows 11. It is not signed yet, so Smart App Control blocks it. If you can, try it in a virtual machine first.

## What it changes in Windows

NovaShell explains this on first run and asks for consent; it touches nothing before that. While it is open, it:
- hides the taskbar;
- moves and resizes your windows;
- uses the `Win` key;
- if you agree, changes the dark mode and accent colour of Windows, reads notifications, and starts with Windows.

Exiting (`Ctrl+Alt+Shift+Q`) puts everything back. It never goes online: see [PRIVACY.md](PRIVACY.md).

**To uninstall**: Settings (`Win+Alt+,`) → System → *Uninstall*, then delete the program folder.

## Features

- **Side bar** with workspaces, open windows, system tray and clock, inside a rounded frame around the screen.
- **Panels** that slide out of the frame: dashboard (calendar, media with bars that follow the music, CPU, RAM, disk), quick controls and notifications,
  volume and brightness, session.
- **Launcher** for classic and Store apps. Type `>wallpaper` to browse wallpapers: NovaShell tries on their colours as you move with the arrows,
  `Enter` confirms, `Esc` cancels. Pictures come from `Pictures\Wallpapers` and from Windows, or from a folder you choose in Settings.
  It also finds windows that are already open, in any workspace, and takes you there; does sums such as `12*3.5` or `200+10%`, and `Enter` copies the result;
  and lists commands when you type `>`: wallpapers, settings, tiling, layout, lock, restart, shut down. The last two ask for a second `Enter`.
  It finds **files and folders** by name too, on all the disks of the PC, with words in any order. `Enter` opens them, `Ctrl+Enter` shows the containing folder; for programs and scripts `Enter` shows the folder. Hidden files, Windows, programs, app data, Steam games, network and USB drives are left out. Turn it off in Settings → Panels.
- **Large clock** on the wallpaper, in four positions. You can turn it off in Settings.
- **Tiling** in a spiral like Hyprland, with windows that slide into place and 9 workspaces on each screen. If NovaShell restarts, the windows still open go back to their workspace and place.
- **Three layouts**: spiral, main and stack, columns. Pick one in Settings → Windows; `Win+Alt+O` changes it in the current workspace only.
- **App rules** (Settings → Windows): for each program, choose whether it floats, and which workspace and screen it opens on.
- **Scratchpad**: set windows aside and call them back in the centre of the screen, above whatever you are doing. They hide again when you switch workspace or click outside.
- **Workspace overview**: all the workspaces of the screen in a column, with their windows live, and the selected one large beside it. Click to go there, drag a window to move it, also in and out of the scratchpad.
- **Quiet while you play**: banners wait until the full-screen game ends, even if you use the other screen. Then a single one sums them up.
- **Metrics in game**: when a game is full screen, a small tab at the top edge shows FPS, graphics card use and temperature, processor and memory. Clicks go through to the game. `Win+Shift+F` switches between all, FPS only and hidden; position and contents are in Settings → Panels.
  Nothing is injected into the game. It does not show over exclusive full screen: use borderless. For FPS, Windows requires your account to be in the `Performance Log Users` group.
- **Screen capture**: the screen freezes; drag an area, click a window or press `Enter` for the whole screen. The image goes straight to the clipboard, and a banner lets you save or open it.
  Press `T` before choosing, or *Text* in the banner, to copy the **text** inside it instead, read on your PC by Windows. Double-check code and web addresses. Over a full-screen game, Windows' own tool opens instead.
- **Clipboard in the launcher**: `Win+V` lists the latest texts and images you copied. Type to search, `Enter` pastes, `Del` removes. Kept in memory only; what password managers mark as private is never read.
- **Photos and files from your phone**: type `>phone` in the launcher and scan the code with the camera. No app needed, on iPhone or Android. Files go to `Downloads`.
  It works on your home network only, while the panel is open, and only for the first phone that scans the code. Files are not encrypted on their way to the PC.
  An app rule can open a program there every time.
- **File manager** (`Win+E`, or `>files` in the launcher): folders as a list or thumbnails, previews of pictures, text, PDF, audio and video (several selected items show as small thumbnails side by side), a filter as you type
  and, with `Enter`, search in subfolders. Each folder remembers its view. Windows itself copies, moves and recycles, so `Ctrl+Z` undoes, and the menu with the Windows options is one click away.
  Select a folder to see its size, or sort by size to bring the heaviest to the top. `F3` opens a second folder in the same window: `Tab` switches side, `F5` copies and `F6` moves to the other one.
  If a file can't be deleted, moved or renamed because it is in use, it tells you which program has it open and takes you there.
  In Settings → System you can have other programs open it too, while NovaShell is running. If it does not answer, Windows File Explorer opens, and after two failures in a minute folders go back to it.
- **Multiple screens**: each one has its own bar, frame, panels and workspaces.
- **Windows controls** (keyboard language, network, Bluetooth, volume, battery) in the bar, separate from the icons of background apps.
  Clicking one opens a small panel next to it: network address and speed, paired Bluetooth devices, volume of each app and audio outputs, battery charge. Right-click opens Windows settings. The keyboard volume keys show NovaShell's own panel.
- **Colours from the wallpaper**, for NovaShell and, if you want, for Windows too.
- **Settings** for colours, frame, animations, tiling, panels and shortcuts. Changes apply at once.
- **English and Italian**: it follows the language of Windows, or you choose in Settings → System.

## Shortcuts

| Keys | Action |
|---|---|
| `Win` or `Alt+Space` | Launcher |
| `Win+A` | Notifications and quick controls |
| `Win+Alt+C` | Dashboard |
| `Win+Alt+,` | NovaShell settings |
| `Win+E` | Files |
| `Win+T` | Terminal |
| `Win+B` | Default browser |
| `Win+arrows` | Move to the next window |
| `Win+Shift+arrows` | Swap with the next window, or send it to the next screen |
| `Win+Ctrl+Shift+arrows` | Resize |
| `Win+1…9` | Switch workspace |
| `Win+Shift+1…9` | Move the window to another workspace |
| `Win+Z` | Show or hide the scratchpad |
| `Win+Shift+Z` | Set the window aside, or bring it back to the current workspace |
| `Win+Tab` | Show all workspaces: arrows to choose, `Enter` to go there, `Esc` to close |
| `Win+Shift+F` | In game: all metrics, FPS only or hidden |
| `Win+Shift+S` | Capture the screen (`T`: copy the text) |
| `Win+V` | Paste something copied earlier |
| `Win+wheel` | Previous or next workspace, on the mouse's screen |
| `Win+Shift+wheel` | The same, bringing the window along |
| `Win`+middle button, dragging | The workspace follows the mouse: past a quarter of the screen, or with a quick flick, it switches |
| `Win+Alt+Enter` | Maximize or restore |
| `Win+Alt+V` | Float or tile the window |
| `Win+Alt+P` | Pause or resume tiling |
| `Win+Alt+O` | Change the layout of the current workspace |
| `Win+Q` | Close the window |
| `Ctrl+Alt+Shift+Q` | Exit NovaShell |
| `Ctrl+Alt+Shift+E` | Exit and reopen explorer |

All except the launcher, arrows, workspaces and the two exit shortcuts can be changed in Settings.
`Win` gestures with the mouse can be turned off in Settings → Windows, and are off while a full-screen game is running.

With the mouse: drag a window onto another to swap them, onto another screen to move it there, or drag an edge to resize.

## Known limits

- Windows of programs run as administrator can't be moved, and shortcuts don't respond while one is active.
- Windows are never made smaller than their app allows: they only overlap when the screen has no room left for all of them.
- If NovaShell closes unexpectedly, start it again or run `NovaShell.exe --restore` to bring back windows, taskbar, colours and the program that opens folders.
- For a folder in use, the file manager checks the files inside it, not who holds the folder itself (a terminal, for example).
- Programs that start `explorer.exe` directly, the Recycle Bin and Control Panel always open Windows File Explorer.
- With *Start with Windows → First* (Settings → System), NovaShell starts before explorer and loads it out of sight. If it ever
  gets stuck on an empty screen, press `Ctrl+Alt+Del`, sign out and back in: that time explorer starts in view.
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
