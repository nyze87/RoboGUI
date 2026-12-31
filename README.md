<div align="center">

<h1>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/logo-dark.png">
  <img src="docs/logo-light.png" width="480" alt="RoboGUI">
</picture>
</h1>

**Robocopy with a modern interface: pick two folders, hold Start, watch every file arrive.**

![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2370cd)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-2370cd)
![English and German](https://img.shields.io/badge/Language-English%20%7C%20German-2370cd)
![No installation](https://img.shields.io/badge/Installation-none-2ea043)

**[Download](https://github.com/nyze87/RoboGUI/releases/latest)** · [Features](#features) · [Safety](#safety) · [Schedule](#scheduled-jobs) · [Build](#build-from-source)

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
| **Hold to start** | An accidental click never starts a job: keep the mouse button, Space or Enter pressed for one second |
| **Deletion brake** | Stops when a run would delete more than 25% of the files in the target, for example because the source is empty. You can change the limit |
| **History** | Every run with result, numbers and errors. One click brings its settings back |
| **Schedule** | Windows runs your job on the days and at the time you choose |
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

**Schedule a job**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/schedule-dark.png">
  <img src="docs/schedule-light.png" width="860" alt="Schedule page with two scheduled jobs">
</picture>

**Look back**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/history-dark.png">
  <img src="docs/history-light.png" width="860" alt="History page with finished runs, a run with errors and one stopped by the deletion brake">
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

- The **deletion brake** compares the files to be deleted with all files in the target. Above the limit you have to hold a second button to continue. A scheduled run stops and changes nothing.
- Switches that delete files are also recognized under "More switches" and in job files from others.
- Under "More switches", only values may be quoted, for example `/XD "My Folder"`.
- Log files must end in `.log` or `.txt`, so opening the log can never start a program.

**Not tested yet:** English Windows. Please do a dry run there first.

## Scheduled jobs

- Set up the job, open **Schedule**, choose a name, days and time. To change a schedule, save it again under the same name.
- Scheduled jobs run in the background while you are signed in. No password is stored. If the PC was off, the run is made up as soon as possible.
- They run without administrator rights, so jobs that need them cannot be scheduled.
- A scheduled mirror run with nothing in the source never deletes anything, even with the deletion brake turned off.
- If a scheduled run had a problem, RoboGUI tells you the next time you open it.
- The Windows task starts `RoboGUI.exe`. If you move the file, open it once from the new place and your schedules are updated.
- Exit codes in the Windows Task Scheduler: 0 finished, 1 finished with errors, 2 not run or failed, 3 stopped by the deletion brake.

## Good to know

- Robocopy runs once with `/L` before copying. This provides the percentage, the remaining time and the deletion warning.
- With parallel copies (`/MT`), Robocopy reports no progress per file. RoboGUI then uses the number of bytes written.
- Messages from Robocopy and Windows itself appear in the Windows language.
- The copied `robocopy` command does the same job, but without deletion brake and history.
- RoboGUI keeps its files in `%APPDATA%\RoboGUI`: the last job (`lastjob.xml`), the last 500 runs (`history`) and the scheduled jobs (`schedules`).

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
| `src/Jobs.cs` | Deletion brake, history, scheduled jobs |
| `src/App.cs`, `src/Pages.cs`, `src/MainWindow.xaml` | User interface |
| `src/Lang.cs`, `src/de.txt` | Language selection and German translation |
| `tests/` | Test hook and scenarios |
| `docs/` | Logo and screenshots (sample data only) |

</details>

## License

[MIT](LICENSE)

---

RoboGUI is an independent project and not affiliated with Microsoft.
