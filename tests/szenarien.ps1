# Spielt echte Kopiervorgaenge in einem Testordner durch. Vorher: build.ps1 -Test
param([Parameter(Mandatory)][string]$Arbeitsordner, [string[]]$Nur)
$ErrorActionPreference = 'Stop'
$exe = "$PSScriptRoot\bin\RobocopyGui.Test.exe"
$w = Join-Path $Arbeitsordner (Get-Date -Format 'HHmmss'); New-Item -ItemType Directory -Force $w | Out-Null
$uml = [string][char]0xE4 + [char]0xF6 + [char]0xFC; $euro = [string][char]0x20AC
function New-Src($n) {
  $s = "$w\$n\Quelle $uml"; $d = "$w\$n\Ziel"; New-Item -ItemType Directory -Force "$s\Unter ordner", "$s\leer", "$d\alt" | Out-Null
  $b = New-Object byte[] 30MB; (New-Object Random).NextBytes($b); [IO.File]::WriteAllBytes("$s\gross.bin", $b)
  'hallo' | Out-File "$s\Unter ordner\a $euro.txt"; 'x' | Out-File "$s\gleich.txt"; 'neu' | Out-File "$s\neuer.txt"; 'a' | Out-File "$s\aelter.txt"; 't' | Out-File "$s\weg.tmp"; [IO.File]::WriteAllBytes("$s\null.dat", [byte[]]@())
  Copy-Item "$s\gleich.txt" $d; 'alter Stand' | Out-File "$d\neuer.txt"; (Get-Item "$d\neuer.txt").LastWriteTime = (Get-Date).AddDays(-3); 'Ziel ist neuer' | Out-File "$d\aelter.txt"; (Get-Item "$s\aelter.txt").LastWriteTime = (Get-Date).AddDays(-3)
  'weg' | Out-File "$d\alt\weg.txt"; 'weg' | Out-File "$d\solo.txt"; return $s, $d }
function Go($n, $s, $d, $x, $a) {
  "`n######## $n"
  $j = "$w\$n.rcjob"; [IO.File]::WriteAllText($j, "<?xml version=""1.0""?><Job><Source>$s</Source><Target>$d</Target>$x</Job>", [Text.Encoding]::UTF8)
  $sw = [Diagnostics.Stopwatch]::StartNew(); & $exe $j "$w\$n-" @a; Get-Content "$w\$n-out.txt" -Encoding UTF8; "ENDE $n, Code $LASTEXITCODE, $([math]::Round($sw.Elapsed.TotalSeconds,1)) s" }
function Want($n) { -not $Nur -or $Nur -contains $n }
function Show-Ziel($d) { 'IM ZIEL: ' + ((Get-ChildItem $d -Recurse | ForEach-Object { $_.FullName.Substring($d.Length) }) -join '  ') }
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$r = '<Retries>1</Retries><Wait>1</Wait>'
foreach ($mt in 1, 8) { $n = "spiegeln$mt"; if (Want $n) {
  $s, $d = New-Src $n; $l = [IO.File]::Open("$s\Unter ordner\gesperrt.txt", 'OpenOrCreate', 'ReadWrite', 'None'); $l.WriteByte(1); $l.Flush()
  Go $n $s $d "<Mode>Mirror</Mode><Threads>$mt</Threads>$r<LogEnabled>true</LogEnabled><LogFile>$w\$n.log</LogFile>" @('ja'); $l.Close(); Show-Ziel $d; 'LOG:'; Get-Content "$w\$n.log" -Encoding UTF8 | Select-Object -Last 34 } }
if (Want 'wiederholung') { foreach ($mt in 1, 8) { $n = "wiederholung$mt"; $s, $d = New-Src $n; $f = "$s\kurz gesperrt.txt"; 'abc' | Out-File $f
    $job = Start-Job { $l = [IO.File]::Open($args[0], 'Open', 'ReadWrite', 'None'); Start-Sleep 5; $l.Close() } -ArgumentList $f; Start-Sleep 2
    Go $n $s $d "<Threads>$mt</Threads><Retries>9</Retries><Wait>1</Wait>" @(); Remove-Job $job -Force } }
if (Want 'nein') { $s, $d = New-Src 'nein'; Go 'nein' $s $d '<Mode>Mirror</Mode>' @('nein'); Show-Ziel $d }
if (Want 'probe') { $s, $d = New-Src 'probe'; Go 'probe' $s $d '<Mode>Mirror</Mode>' @('list'); Show-Ziel $d }
if (Want 'xo') { $s, $d = New-Src 'xo'; Go 'xo' $s $d '<SkipOlder>true</SkipOlder><ExcludeFiles>*.tmp; null.dat</ExcludeFiles><ExcludeDirs>leer</ExcludeDirs><Threads>1</Threads>' @(); Show-Ziel $d }
if (Want 'move') { $s, $d = New-Src 'move'; Go 'move' $s $d '<Mode>Move</Mode><Threads>4</Threads>' @('light'); 'REST IN QUELLE: ' + @(Get-ChildItem $s -Recurse -ErrorAction SilentlyContinue).Count }
if (Want 'fehler') { $s, $d = New-Src 'fehler'; Go 'fehler' $s $d '<Extra>/GIBTSNICHT</Extra>' @(); Go 'innen' $s "$s\Unter ordner" '' @(); Go 'gesperrterSchalter' $s $d '<Extra>/NFL</Extra>' @() }
if (Want 'rechte') { $s, $d = New-Src 'rechte'; Go 'rechte' $s $d '<CopyFlags>DATSOU</CopyFlags><Access>ZB</Access>' @() }
if (Want 'laufwerk') { $s, $d = New-Src 'laufwerk'; subst.exe X: $d; try { Go 'laufwerk' $s 'X:\' '' @() } finally { subst.exe X: /D }; Show-Ziel $d }
$g = "$Arbeitsordner\big"
if (Test-Path $g) {
  if (Want 'gross1') { Go 'gross1' $g "$w\g1" '<Threads>1</Threads><Unbuffered>true</Unbuffered>' @('pause=0.7') }
  if (Want 'gross8') { Go 'gross8' $g "$w\g8" '<Threads>8</Threads><Unbuffered>true</Unbuffered>' @('light') }
  if (Want 'stop') { Go 'stop' $g "$w\gs" '<Threads>1</Threads><Unbuffered>true</Unbuffered>' @('stop=1.0'); Go 'stopweiter' $g "$w\gs" '<Threads>1</Threads>' @()
    'GLEICH: ' + (-not (Compare-Object (Get-FileHash "$g\*").Hash (Get-FileHash "$w\gs\*").Hash)) } }
if (Want 'viele') { $s = "$w\viele"; 1..20 | ForEach-Object { $o = "$s\$_"; New-Item -ItemType Directory -Force $o | Out-Null; foreach ($i in 1..1000) { [IO.File]::WriteAllText("$o\$i.txt", 'x' * 3000) } }
  Go 'viele' $s "$w\vz" '<Threads>16</Threads>' @(); Go 'vielenochmal' $s "$w\vz" '<Threads>16</Threads>' @() }
if (Want 'riesig') { $s = "$w\riesig"; New-Item -ItemType Directory $s | Out-Null; foreach ($i in 1..2) { $f = "$s\$i.vhdx"; [IO.File]::Create($f).Close(); fsutil sparse setflag $f | Out-Null; $fs = [IO.File]::OpenWrite($f); $fs.SetLength(6TB); $fs.Close() }
  Go 'riesig' $s "$w\rz" '' @('list'); Go 'platz' $s "$w\rz" '' @('nein') }
"`nBilder: $w"
