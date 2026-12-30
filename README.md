<div align="center">

<img src="docs/icon.png" width="88" alt="RoboGUI icon">

# RoboGUI

**Robocopy with a modern interface: pick two folders, press Start, watch every file arrive.**

![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2370cd)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-2370cd)
![English and German](https://img.shields.io/badge/Language-English%20%7C%20German-2370cd)
![No installation](https://img.shields.io/badge/Installation-none-2ea043)

**[Download](https://github.com/nyze87/RoboGUI/releases/latest)** · [Features](#features) · [Safety](#safety) · [Build](#build-from-source)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/progress-dark.png">
  <img src="docs/progress-light.png" width="860" alt="Status page while mirroring: progress ring, speed curve, counters and file list">
</picture>

</div>

## Why RoboGUI?

Robocopy ships with Windows and is fast and reliable, but it has dozens of switches and its output is hard to read. RoboGUI puts the important options on one page, shows the finished command, and turns the output into a live status view.

## Features

| Feature | What it does |
|---|---|
| **Copy, mirror, move** | Each mode explains in plain words what happens to your files |
| **Live status** | Percentage, speed curve, remaining time, current file, and counters for copied, skipped, deleted and failed files |
| **Clear errors** | Failed files are listed with the reason |
| **Hold to start** | An accidental click never starts a job: keep the mouse button, Space or Enter pressed for 1.5 seconds |
| **Dry run** | See what would happen without changing anything |
| **Pause and stop** | Interrupt a running job and start it again later |
| **Presets and jobs** | Start from a preset, or save your own setup as a file |
| **Command preview** | Copy the finished `robocopy` command for scripts |
| **Light and dark** | Follows the Windows setting |
| **English and German** | German on a German Windows, English everywhere else |

## Screenshots

**Set up a job**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/setup-dark.png">
  <img src="docs/setup-light.png" width="860" alt="Setup page with source, target and options">
</picture>

<details>
<summary><b>Finished job</b></summary>
<br>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/finished-dark.png">
  <img src="docs/finished-light.png" width="860" alt="Status page after a finished job">
</picture>
</details>

## Getting started

1. Download `RoboGUI.exe` from the [latest release](https://github.com/nyze87/RoboGUI/releases/latest). It is a single file, there is nothing to install.
2. Choose source and target, then pick **Copy**, **Mirror** or **Move**.
3. Click **Dry run** to check first, or hold down the **Hold to start** button until it is filled.

The file is not signed, so Windows may show a warning on first start.

**Requirements:** .NET Framework 4.8. It is included in Windows 10 1903 and later, Windows 11 and Windows Server 2022. On Server 2016 and 2019 you may need to install it.

**Language:** `RoboGUI.exe --lang=en` or `--lang=de` overrides the automatic choice.

## Safety

> [!IMPORTANT]
> **Mirror** deletes files that exist only in the target. **Move** deletes files from the source after copying. RoboGUI counts the affected files first and asks before it deletes anything.

- Switches that delete files are also recognized under "More switches" and in job files from others.
- Under "More switches", only values may be quoted, for example `/XD "My Folder"`.
- Log files must end in `.log` or `.txt`, so opening the log can never start a program.

**Not tested yet:** English Windows. Please do a dry run there first.

## Good to know

- Robocopy runs once with `/L` before copying. This provides the percentage, the remaining time and the deletion warning.
- With parallel copies (`/MT`), Robocopy reports no progress per file. RoboGUI then uses the number of bytes written.
- Messages from Robocopy and Windows itself appear in the Windows language.
- The last job is stored in `%APPDATA%\RoboGUI\lastjob.xml`.

## Build from source

You need the C# compiler from Visual Studio or the Visual Studio Build Tools.

```powershell
.\build.ps1          # creates dist\RoboGUI.exe
.\build.ps1 -Test    # also builds the test version
.\tests\scenarios.ps1 -WorkDir C:\Temp\rc    # copies only inside test folders
```

<details>
<summary><b>Project structure</b></summary>

| Path | Content |
|---|---|
| `src/Engine.cs` | Builds the command, runs Robocopy, parses its output |
| `src/App.cs`, `src/MainWindow.xaml` | User interface |
| `src/Lang.cs`, `src/de.txt` | Language selection and German translation |
| `tests/` | Test hook and scenarios |
| `docs/` | Icon and screenshots (sample data only) |

</details>

## License

[MIT](LICENSE)

---

RoboGUI is an independent project and not affiliated with Microsoft.
