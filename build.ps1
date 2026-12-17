# Baut RobocopyGui.exe mit dem Compiler aus Visual Studio. -Test baut zusaetzlich die Testfassung.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$csc = & $vswhere -latest -products * -find '**\Roslyn\csc.exe' | Select-Object -First 1
if (-not $csc) { throw 'Kein C#-Compiler gefunden (Visual Studio oder Build Tools noetig).' }
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force "$root\dist" | Out-Null

# Symbol: zwei Ordnerflaechen mit Pfeil, einmalig erzeugt
$ico = "$root\src\app.ico"
if (-not (Test-Path $ico)) {
  Add-Type -AssemblyName System.Drawing
  $bmp = New-Object Drawing.Bitmap 256, 256; $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
  $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(157, 200, 247))), 16, 24, 136, 136)
  $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(35, 112, 205))), 88, 88, 152, 144)
  $pen = New-Object Drawing.Pen ([Drawing.Color]::White), 22; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
  $g.DrawLine($pen, 120, 160, 204, 160)
  $g.DrawLines($pen, [Drawing.Point[]]@((New-Object Drawing.Point 170, 124), (New-Object Drawing.Point 206, 160), (New-Object Drawing.Point 170, 196)))
  $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
  $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
  $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1); $w.Write([byte[]](0, 0, 0, 0)); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write($png); $w.Close()
}

$common = @('/nologo', '/noconfig', '/nostdlib+', '/optimize+', '/platform:anycpu', '/langversion:7.3', '/codepage:65001',
  "/win32manifest:$root\src\app.manifest", "/win32icon:$ico", "/resource:$root\src\MainWindow.xaml,MainWindow.xaml")
$common += 'mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xaml.dll' | ForEach-Object { "/reference:$fw\$_" }
$common += 'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll' | ForEach-Object { "/reference:$fw\WPF\$_" }
$src = "$root\src\Engine.cs", "$root\src\App.cs"

& $csc @common /target:winexe "/out:$root\dist\RobocopyGui.exe" @src
if ($LASTEXITCODE) { throw 'Bauen fehlgeschlagen.' }
Copy-Item "$root\src\app.config" "$root\dist\RobocopyGui.exe.config"
if ($Test) {
  New-Item -ItemType Directory -Force "$root\tests\bin" | Out-Null
  & $csc @common /target:exe /define:TEST "/out:$root\tests\bin\RobocopyGui.Test.exe" @src "$root\tests\TestHook.cs"
  if ($LASTEXITCODE) { throw 'Bauen der Testfassung fehlgeschlagen.' }
}
Get-Item "$root\dist\RobocopyGui.exe" | Select-Object FullName, Length
