# Runs real copy jobs in a test folder. First run: build.ps1 -Test
param([Parameter(Mandatory)][string]$WorkDir, [string[]]$Only, [string]$Lang = 'de')
$ErrorActionPreference = 'Stop'
$exe = "$PSScriptRoot\bin\RoboGUI.Test.exe"
$w = Join-Path $WorkDir (Get-Date -Format 'HHmmss'); New-Item -ItemType Directory -Force $w | Out-Null
$uml = [string][char]0xE4 + [char]0xF6 + [char]0xFC; $euro = [string][char]0x20AC
function New-Src($n) {
  $s = "$w\$n\Source $uml"; $d = "$w\$n\Target"; New-Item -ItemType Directory -Force "$s\sub folder", "$s\empty", "$d\old" | Out-Null
  $b = New-Object byte[] 30MB; (New-Object Random).NextBytes($b); [IO.File]::WriteAllBytes("$s\big.bin", $b)
  'hello' | Out-File "$s\sub folder\a $euro.txt"; 'x' | Out-File "$s\same.txt"; 'new' | Out-File "$s\newer.txt"; 'a' | Out-File "$s\older.txt"; 't' | Out-File "$s\gone.tmp"; [IO.File]::WriteAllBytes("$s\null.dat", [byte[]]@())
  Copy-Item "$s\same.txt" $d; 'old version' | Out-File "$d\newer.txt"; (Get-Item "$d\newer.txt").LastWriteTime = (Get-Date).AddDays(-3); 'target is newer' | Out-File "$d\older.txt"; (Get-Item "$s\older.txt").LastWriteTime = (Get-Date).AddDays(-3)
  'gone' | Out-File "$d\old\gone.txt"; 'gone' | Out-File "$d\solo.txt"; return $s, $d }
function Go($n, $s, $d, $x, $a) {
  "`n######## $n"
  $j = "$w\$n.rcjob"; [IO.File]::WriteAllText($j, "<?xml version=""1.0""?><Job><Source>$s</Source><Target>$d</Target>$x</Job>", [Text.Encoding]::UTF8)
  $sw = [Diagnostics.Stopwatch]::StartNew(); & $exe $j "$w\$n-" @a "--lang=$Lang"; Get-Content "$w\$n-out.txt" -Encoding UTF8; "END $n, Code $LASTEXITCODE, $([math]::Round($sw.Elapsed.TotalSeconds,1)) s" }
function Want($n) { -not $Only -or $Only -contains $n }
function Show-Target($d) { 'IN TARGET: ' + ((Get-ChildItem $d -Recurse | ForEach-Object { $_.FullName.Substring($d.Length) }) -join '  ') }
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$r = '<Retries>1</Retries><Wait>1</Wait>'
foreach ($mt in 1, 8) { $n = "mirror$mt"; if (Want $n) {
  $s, $d = New-Src $n; $l = [IO.File]::Open("$s\sub folder\locked.txt", 'OpenOrCreate', 'ReadWrite', 'None'); $l.WriteByte(1); $l.Flush()
  Go $n $s $d "<Mode>Mirror</Mode><Threads>$mt</Threads>$r<LogEnabled>true</LogEnabled><LogFile>$w\$n.log</LogFile>" @('yes'); $l.Close(); Show-Target $d; 'LOG:'; Get-Content "$w\$n.log" -Encoding UTF8 | Select-Object -Last 34 } }
if (Want 'retry') { foreach ($mt in 1, 8) { $n = "retry$mt"; $s, $d = New-Src $n; $f = "$s\briefly locked.txt"; 'abc' | Out-File $f
    $job = Start-Job { $l = [IO.File]::Open($args[0], 'Open', 'ReadWrite', 'None'); Start-Sleep 5; $l.Close() } -ArgumentList $f; Start-Sleep 2
    Go $n $s $d "<Threads>$mt</Threads><Retries>9</Retries><Wait>1</Wait>" @(); Remove-Job $job -Force } }
if (Want 'no') { $s, $d = New-Src 'no'; Go 'no' $s $d '<Mode>Mirror</Mode>' @('no'); Show-Target $d }
if (Want 'dryrun') { $s, $d = New-Src 'dryrun'; Go 'dryrun' $s $d '<Mode>Mirror</Mode>' @('list'); Show-Target $d }
if (Want 'xo') { $s, $d = New-Src 'xo'; Go 'xo' $s $d '<SkipOlder>true</SkipOlder><ExcludeFiles>*.tmp; null.dat</ExcludeFiles><ExcludeDirs>empty</ExcludeDirs><Threads>1</Threads>' @(); Show-Target $d }
if (Want 'move') { $s, $d = New-Src 'move'; Go 'move' $s $d '<Mode>Move</Mode><Threads>4</Threads>' @('light'); 'LEFT IN SOURCE: ' + @(Get-ChildItem $s -Recurse -ErrorAction SilentlyContinue).Count }
if (Want 'error') { $s, $d = New-Src 'error'; Go 'error' $s $d '<Extra>/NOSUCHSWITCH</Extra>' @(); Go 'nested' $s "$s\sub folder" '' @(); Go 'blockedSwitch' $s $d '<Extra>/NFL</Extra>' @() }
if (Want 'injection') { # every prompt is declined, so nothing may ever be deleted
  $esc = { [Security.SecurityElement]::Escape($args[0]) }; $k = 0
  $cases = '<Extra>/PURGE</Extra>', '<Extra>-PURGE</Extra>', '<Extra>-mir</Extra>', "<Extra>$(& $esc '"/PURGE"')</Extra>", "<Extra>$(& $esc '/PU"RG"E')</Extra>", "<Extra>$(& $esc '"-PURGE"')</Extra>", "<Extra>$(& $esc '\" /PURGE \"')</Extra>", "<Extra>$(& $esc '/XD "a\" "/PURGE"')</Extra>",
    "<Extra>$(& $esc '/XF a"b /PURGE "c')</Extra>", "<Extra>$(& $esc '"/MOVE"')</Extra>", '<Extra>-MOV</Extra>', '<Access>Z /PURGE</Access>', '<CopyFlags>DAT /PURGE</CopyFlags>', '<Files>-PURGE</Files>', '<ExcludeFiles>-PURGE</ExcludeFiles>', '<ExcludeDirs>a; -PURGE</ExcludeDirs>',
    "<Files>$(& $esc '*.*" -PURGE "x')</Files>", "<LogEnabled>true</LogEnabled><LogFile>$w\report.cmd</LogFile>", "<LogEnabled>true</LogEnabled><LogFile>$w\x.cmd:a.log</LogFile>"
  foreach ($c in $cases) { $k++; $s, $d = New-Src "injection$k"; $before = @(Get-ChildItem $s, $d -Recurse).Count
    $o = Go "injection$k" $s $d $c @('no'); $lost = @('solo.txt', 'old\gone.txt' | Where-Object { -not (Test-Path "$d\$_") }).Count + (-not (Test-Path "$s\older.txt"))
    "$(if ($lost) { 'FAILED' } else { 'ok    ' }) $c  ->  $(@($o | Where-Object { $_ -match '^(DIALOG|State:)' })[0])" }
  "log written to a script: $(Test-Path "$w\report.cmd")" }
if (Want 'permissions') { $s, $d = New-Src 'permissions'; Go 'permissions' $s $d '<CopyFlags>DATSOU</CopyFlags><Access>ZB</Access>' @() }
if (Want 'drive') { $s, $d = New-Src 'drive'; subst.exe X: $d; try { Go 'drive' $s 'X:\' '' @() } finally { subst.exe X: /D }; Show-Target $d }
$g = "$WorkDir\big"
if (Test-Path $g) {
  if (Want 'big1') { Go 'big1' $g "$w\g1" '<Threads>1</Threads><Unbuffered>true</Unbuffered>' @('pause=0.7') }
  if (Want 'big8') { Go 'big8' $g "$w\g8" '<Threads>8</Threads><Unbuffered>true</Unbuffered>' @('light') }
  if (Want 'stop') { Go 'stop' $g "$w\gs" '<Threads>1</Threads><Unbuffered>true</Unbuffered>' @('stop=1.0'); Go 'stopresume' $g "$w\gs" '<Threads>1</Threads>' @()
    'EQUAL: ' + (-not (Compare-Object (Get-FileHash "$g\*").Hash (Get-FileHash "$w\gs\*").Hash)) } }
if (Want 'many') { $s = "$w\many"; 1..20 | ForEach-Object { $o = "$s\$_"; New-Item -ItemType Directory -Force $o | Out-Null; foreach ($i in 1..1000) { [IO.File]::WriteAllText("$o\$i.txt", 'x' * 3000) } }
  Go 'many' $s "$w\vz" '<Threads>16</Threads>' @(); Go 'manyagain' $s "$w\vz" '<Threads>16</Threads>' @() }
if (Want 'huge') { $s = "$w\huge"; New-Item -ItemType Directory $s | Out-Null; foreach ($i in 1..2) { $f = "$s\$i.vhdx"; [IO.File]::Create($f).Close(); fsutil sparse setflag $f | Out-Null; $fs = [IO.File]::OpenWrite($f); $fs.SetLength(6TB); $fs.Close() }
  Go 'huge' $s "$w\rz" '' @('list'); Go 'space' $s "$w\rz" '' @('no') }
"`nScreenshots: $w"
