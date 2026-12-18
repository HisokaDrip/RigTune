<img src="assets/logo.svg" width="96" alt="RigTune logo">

# RigTune

**A PC optimizer for Windows that shows you every change first, and can undo the settings it changes.**

It scans your PC, tells you what it found, and changes nothing until you confirm. It's one small file: nothing to install, and it never goes online.

By [HisokaDrip](https://github.com/HisokaDrip), built with Claude. Several settings come from my other app, [OptiToggle](https://github.com/HisokaDrip/OptiToggle).

**[Download RigTune.exe](https://github.com/HisokaDrip/RigTune/releases/latest)**

## Screenshots

These show a made-up sample PC.

**Overview:** what needs attention, and what's already fine

![RigTune's overview page](assets/overview.png)

**Optimize now:** the full list of changes before anything happens

![The list of changes RigTune asks you to confirm](assets/confirm.png)

**Tweaks:** each setting says what it does and what it costs

![RigTune's tweaks page](assets/tweaks.png)

**Live boost:** temporary boosts that end when you close RigTune

![RigTune's Live boost page](assets/live-boost.png)

**Undo:** put back one setting, or all of them

![RigTune's undo page](assets/undo.png)

**Light theme**

![RigTune's overview page in the light theme](assets/overview-light.png)

## Features

| Page | What it does |
|---|---|
| Overview | Shows what's wrong, and what's already fine |
| Clean up | Deletes temporary files, crash reports, old driver installers, shader cache and browser caches |
| Startup apps | Switches off apps that open when you sign in |
| Tweaks | 46 settings for games, speed, network, background activity, storage and privacy, each with its trade-off. Search them, apply the **Recommended** or **Maximum** preset, or save which ones are on to a file and load it on another PC |
| Live boost | While RigTune is open: a 0.5 ms system timer, a standby memory purge, and pausing or trimming background apps. Closing RigTune ends all of it |
| Disk space | Shows which folders and files are biggest, and opens them in File Explorer. It never deletes anything itself |
| Security check | Checks Windows' own protections and fixes four of them |
| Undo | Puts settings back. Also makes a restore point and restarts File Explorer |
| Settings | Animations, accent colour and the Mica backdrop |

## Use it

Made for Windows 11 and Windows 10 (version 1903 or later). So far it has only been tested on Windows 11 25H2.

1. Download `RigTune.exe` and open it from File Explorer. The scan takes a few seconds.
2. **Optimize now…** lists every file group and setting it would touch. Read the list, then confirm.
3. For the steps marked "Needs administrator", choose **Restart as administrator**. Windows will say "Unknown publisher", because the file isn't signed.

**What can be undone**

- **Settings and startup apps:** yes, from the Undo page. RigTune saves the old value before each change.
- **Files deleted by Clean up:** no. They don't go to the Recycle Bin.

## What it won't do

- Turn off Defender, the firewall, Windows Update or the page file.
- Turn off memory integrity in a preset or from a file. Its own switch asks first and explains the risk.
- "Clean" the registry or memory. Neither makes a PC faster.
- Give a health score, or take credit for settings that were already right.
- Delete files that are in use, or follow links into other folders.
- Tick browser caches, the Recycle Bin or Windows.old for you.

## Problems faced and how they were fixed

1. **Windows' power mode quietly cancelled two tweaks.** On some laptops, the Best performance mode overrides the power plan, so "Unpark all CPU cores" looked on but did nothing. RigTune now shows a setting as on only when it really applies. Turning on one that's overridden also switches the plugged-in mode to Balanced, and Undo switches it back.
2. **One protected task broke a whole tweak.** Windows refuses changes to a task called `SdbinstMergeDbTask`, even for administrators. The tweak stopped halfway and left the other tasks half changed. RigTune now leaves that task alone, and only writes settings that really need to change.
3. **Changes that never reached Windows.** When another app opens RigTune, Windows may give it a private copy of your settings, so every change looks fine and does nothing. RigTune notices, blocks changes and offers **Reopen normally**.
4. **Reading 46 settings can freeze a window.** Some of them need slow Windows tools. RigTune reads them in the background, so the window keeps responding.
5. **Testing an optimizer without risking a real PC.** The 87 tests run against a made-up PC: scratch folders and a scratch registry key. They stop if anything would reach the real one.

## Good to know

- Saved settings and the log are in `%LOCALAPPDATA%\RigTune`. Deleting that folder means losing Undo.
- Windows makes at most one restore point a day. If one was made in the last 24 hours, Windows keeps that one instead.
- To save a scan without opening the window: `RigTune.exe --report C:\path\report.txt`
- From a terminal, with RigTune's window closed:
  - `RigTune.exe --status` lists every setting and whether it's on.
  - `RigTune.exe --apply recommended` (or `maximum`) turns on a preset. Add `--restore-point` to make one first.
  - `RigTune.exe --undo-all` puts back every setting RigTune changed.

## Build and test

Both use the C# compiler that comes with Windows, so there's nothing to install.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```
