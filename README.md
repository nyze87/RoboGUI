# Robocopy Oberfläche

Fenster für Robocopy: Quelle und Ziel wählen, Optionen setzen, starten, Stand live sehen.

- Fertiges Programm: `dist\RobocopyGui.exe`. Eine Datei, keine Installation, braucht .NET Framework 4.8 (in Windows 10 ab 1903, Windows 11 und Server 2022 enthalten; auf Server 2016/2019 ggf. nachinstallieren).
- Bauen: `.\build.ps1` (braucht den C#-Compiler aus Visual Studio).
- Testen: `.\build.ps1 -Test`, dann `.\tests\szenarien.ps1 -Arbeitsordner C:\Temp\rc`. Kopiert nur in Testordnern.

## Aufbau
- `src\Engine.cs`: Befehl zusammenbauen, Robocopy starten, Ausgabe auswerten
- `src\App.cs` und `src\MainWindow.xaml`: Oberfläche
- `tests\`: Testfassung und Szenarien

## Gut zu wissen
- Vor dem Kopieren läuft Robocopy einmal mit `/L`, daher kommen Prozent, Restzeit und die Löschwarnung beim Spiegeln.
- Mit `/MT` meldet Robocopy keinen Zwischenstand je Datei. Dann zählt, was der Prozess schon geschrieben hat.
- Die Beschriftungen („Neue Datei“, „Älter“ …) liest das Programm aus `robocopy.exe` selbst, damit es auch auf englischem Windows geht (nur auf Deutsch getestet).
- Letzter Auftrag: `%APPDATA%\RobocopyGui\letzter-auftrag.xml`.
