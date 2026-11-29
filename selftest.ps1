# Self-test of the sound part on a copy of the game files (the game itself is only read):
# copies the files that hold streamed sounds to a temporary folder, then with the preloader's AudioCore
#   1. off       -> no listed clip in memory
#   2. on (60 s) -> 3454 in memory; files identical to the game's if the game is patched the same way now
#   3. off again -> identical to step 1
#   4. a damaged name in one file -> "unknown", nothing written
# Example: powershell -NoProfile -ExecutionPolicy Bypass -File selftest.ps1 [-Temp D:\tmp\p2sr]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Pathologic",
    [string]$Temp = (Join-Path $env:TEMP 'p2sr-selftest')
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $root 'dist\Pathologic2StutterReduction.Preloader.dll')))
$core = $asm.GetType('Pathologic2StutterReduction.AudioCore')
$info = [Action[string]] { param($s) "    $s" | Write-Host }
$warn = [Action[string]] { param($s) "    WARNING: $s" | Write-Host }
function Invoke-Core($dir, [bool]$on, [double]$max) { $core.GetMethod('Run').Invoke($null, @([string]$dir, $on, $max, $info, $warn)) }
function Get-Hashes($dir) { Get-ChildItem $dir | Sort-Object Name | ForEach-Object { (Get-FileHash $_.FullName -Algorithm SHA256).Hash } }

$data = Get-Content (Join-Path $root 'data\streaming-clips.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$files = @($data.clips | ForEach-Object { $_.file } | Sort-Object -Unique)
$dir = Join-Path $Temp 'Pathologic_Data'
if (Test-Path $Temp) { Remove-Item -Recurse -Force $Temp -Confirm:$false }
New-Item -ItemType Directory -Force $dir | Out-Null
foreach ($f in $files) { Copy-Item (Join-Path $GameDir "Pathologic_Data\$f") $dir }
"Copied $($files.Count) files to $dir"
$game = Get-Hashes $dir
$fail = 0
function Check($what, $ok) { if ($ok) { "  OK   $what" } else { "  FAIL $what"; $script:fail++ } }

"1. off"
$r = Invoke-Core $dir $false 60
Check "state off, 0 in memory" ($r.State -eq 'off' -and $r.InMemory -eq 0 -and $r.Streaming -eq $data.clips.Count)
$off = Get-Hashes $dir

"2. on, up to 60 s"
$r = Invoke-Core $dir $true 60
$expected = @($data.clips | Where-Object { $_.seconds -le 60 }).Count
Check "state on, $expected in memory" ($r.State -eq 'on' -and $r.InMemory -eq $expected)
$on = Get-Hashes $dir
Check "second run changes nothing" ((Invoke-Core $dir $true 60).Changed -eq 0)
"  (files equal to the game's now: $((Compare-Object $on $game).Count -eq 0))"

"3. off again"
$r = Invoke-Core $dir $false 60
Check "identical to step 1" ((Compare-Object (Get-Hashes $dir) $off).Count -eq 0)

"4. damaged name"
$c = $data.clips[0]
$fs = [IO.File]::Open((Join-Path $dir $c.file), 'Open', 'ReadWrite')
$fs.Position = [int64]$c.nameOffset + 4; $b = $fs.ReadByte(); $fs.Position = [int64]$c.nameOffset + 4; $fs.WriteByte(($b + 1) % 256); $fs.Dispose()
$before = Get-Hashes $dir
$r = Invoke-Core $dir $true 60
Check "state unknown, nothing written" ($r.State -eq 'unknown' -and (Compare-Object (Get-Hashes $dir) $before).Count -eq 0)

Remove-Item -Recurse -Force $Temp -Confirm:$false
if ($fail -gt 0) { throw "$fail check(s) failed" }
"All checks passed."
