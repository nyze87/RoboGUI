# RoboGUI

A Windows GUI for Robocopy: pick source and target, set options, start, and watch the progress live.

> The user interface is currently German only. An English version is planned.

- Download: `RoboGUI.exe` from the [latest release](https://github.com/nyze87/RoboGUI/releases/latest) (still named `RobocopyGui.exe` in version 1.1). A single file, no installation. Requires .NET Framework 4.8 (included in Windows 10 1903 and later, Windows 11 and Server 2022; may need to be installed on Server 2016/2019).
- Build: `.\build.ps1` (needs the C# compiler from Visual Studio), output in `dist\`.
- Test: `.\build.ps1 -Test`, then `.\tests\scenarios.ps1 -WorkDir C:\Temp\rc`. Only copies inside test folders.

## Structure
- `src\Engine.cs`: builds the command, runs Robocopy, parses its output
- `src\App.cs` and `src\MainWindow.xaml`: user interface
- `tests\`: test hook and scenarios

## Good to know
- Before copying, Robocopy runs once with `/L`. That provides the percentage, the remaining time and the deletion warning when mirroring.
- With `/MT`, Robocopy reports no per-file progress. The GUI then uses the number of bytes the process has written.
- Labels such as "New File" or "Older" are read from `robocopy.exe` itself, so parsing should also work on non-German Windows (only tested on German Windows so far).
- Last job: `%APPDATA%\RoboGUI\letzter-auftrag.xml`.
