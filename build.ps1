# Builds RoboGUI.exe with the Visual Studio compiler. -Test also builds the test version.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$csc = & $vswhere -latest -products * -find '**\Roslyn\csc.exe' | Select-Object -First 1
if (-not $csc) { throw 'No C# compiler found (Visual Studio or Build Tools required).' }
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force "$root\dist" | Out-Null

$ico = "$root\src\app.ico"

$common = @('/nologo', '/noconfig', '/nostdlib+', '/optimize+', '/platform:anycpu', '/langversion:7.3', '/codepage:65001',
  "/win32manifest:$root\src\app.manifest", "/win32icon:$ico", "/resource:$root\src\MainWindow.xaml,MainWindow.xaml", "/resource:$root\src\de.txt,de.txt", "/resource:$root\src\icon.png,icon.png")
$common += 'mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xaml.dll', 'Microsoft.CSharp.dll' | ForEach-Object { "/reference:$fw\$_" }
$common += 'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll' | ForEach-Object { "/reference:$fw\WPF\$_" }
$src = "$root\src\Lang.cs", "$root\src\Engine.cs", "$root\src\Jobs.cs", "$root\src\App.cs", "$root\src\Pages.cs"

& $csc @common /target:winexe "/out:$root\dist\RoboGUI.exe" @src
if ($LASTEXITCODE) { throw 'Build failed.' }
Copy-Item "$root\src\app.config" "$root\dist\RoboGUI.exe.config"
if ($Test) {
  New-Item -ItemType Directory -Force "$root\tests\bin" | Out-Null
  & $csc @common /target:exe /define:TEST "/out:$root\tests\bin\RoboGUI.Test.exe" @src "$root\tests\TestHook.cs"
  if ($LASTEXITCODE) { throw 'Building the test version failed.' }
}
Get-Item "$root\dist\RoboGUI.exe" | Select-Object FullName, Length
