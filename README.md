# RoboGUI

A Windows GUI for Robocopy: pick source and target, set options, start, and watch the progress live.

The user interface is German on a German Windows and English on every other Windows. `RoboGUI.exe --lang=en` or `--lang=de` overrides this.

![Setup page with source, target and options](docs/setup.png)

<details>
<summary>More screenshots</summary>

**While copying:** progress, speed and every single file

![Status page while mirroring](docs/progress.png)

**Finished:** summary of what was copied, skipped and deleted

![Status page after a finished run](docs/finished.png)

</details>

- Download: `RoboGUI.exe` from the [latest release](https://github.com/nyze87/RoboGUI/releases/latest). A single file, no installation. Requires .NET Framework 4.8 (included in Windows 10 1903 and later, Windows 11 and Server 2022; may need to be installed on Server 2016/2019).
- Build: `.\build.ps1` (needs the C# compiler from Visual Studio), output in `dist\`.
- Test: `.\build.ps1 -Test`, then `.\tests\scenarios.ps1 -WorkDir C:\Temp\rc`. Only copies inside test folders.

## Structure
- `src\Engine.cs`: builds the command, runs Robocopy, parses its output
- `src\App.cs` and `src\MainWindow.xaml`: user interface
- `src\Lang.cs` and `src\de.txt`: language selection and German translation (English texts are the keys)
- `docs\`: screenshots (sample data only)
- `tests\`: test hook and scenarios

## Good to know
- Before copying, Robocopy runs once with `/L`. That provides the percentage, the remaining time and the deletion warning when mirroring.
- With `/MT`, Robocopy reports no per-file progress. The GUI then uses the number of bytes the process has written.
- Labels such as "New File" or "Older" are read from `robocopy.exe` itself, so parsing should also work on non-German Windows (only tested on German Windows so far).
- Log files must end in `.log` or `.txt`. In "More switches", only values may be quoted, not the switches themselves. Both rules keep a manipulated job file from deleting files without a warning or starting programs.
- Last job: `%APPDATA%\RoboGUI\letzter-auftrag.xml`.
