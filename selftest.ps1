# Self-test of the sound part on a copy of the game files (the game itself is only read):
# copies the files that hold the listed sounds to a temporary folder, then with the preloader's AudioCore
#   1. all off                      -> no streamed clip in memory, no decompressed clip in the background
#   2. short sounds in memory (60 s) -> 3454 in memory; files equal to the game's if the game is patched the same way now
#   3. plus long sounds             -> all 3537 in memory; second run changes nothing
#   4. long sounds only             -> only the 83 long ones in memory
#   5. all off again                -> identical to step 1
#   6. a damaged name in one file   -> "unknown", nothing written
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
function Invoke-Core($dir, [bool]$short, [double]$max, [bool]$long) {
    $core.GetMethod('Run').Invoke($null, @([string]$dir, $short, $max, $long, $info, $warn))
}
function Get-Hashes($dir) { Get-ChildItem $dir | Sort-Object Name | ForEach-Object { (Get-FileHash $_.FullName -Algorithm SHA256).Hash } }

$data = Get-Content (Join-Path $root 'data\streaming-clips.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$all = @($data.clips) + @($data.decompress)
$files = @($all | ForEach-Object { $_.file } | Sort-Object -Unique)
$dir = Join-Path $Temp 'Pathologic_Data'
if (Test-Path $Temp) { Remove-Item -Recurse -Force $Temp -Confirm:$false }
New-Item -ItemType Directory -Force $dir | Out-Null
foreach ($f in $files) { Copy-Item (Join-Path $GameDir "Pathologic_Data\$f") $dir }
"Copied $($files.Count) files to $dir"
$fail = 0
function Check($what, $ok) { if ($ok) { "  OK   $what" } else { "  FAIL $what"; $script:fail++ } }
$expected = @($data.clips | Where-Object { $_.seconds -le 60 }).Count
$total = @($data.clips).Count
$longCount = $total - $expected

"1. all off"
$r = Invoke-Core $dir $false 60 $false
Check "state off" ($r.State -eq 'off' -and $r.InMemory -eq 0 -and $r.DecompressedInBackground -eq 0 -and $r.Streaming -eq $data.clips.Count)
$off = Get-Hashes $dir

"2. in memory, up to 60 s"
$r = Invoke-Core $dir $true 60 $false
Check "$expected in memory, none decompressed in background" ($r.State -eq 'on' -and $r.InMemory -eq $expected -and $r.DecompressedInBackground -eq 0)
$same = $true
foreach ($f in $files) {
    if ((Get-FileHash (Join-Path $dir $f)).Hash -ne (Get-FileHash (Join-Path $GameDir "Pathologic_Data\$f")).Hash) { $same = $false; break }
}
"  (files equal to the game's now: $same)"

"3. plus long sounds"
$r = Invoke-Core $dir $true 60 $true
Check "$total in memory ($longCount long), none decompressed in background" ($r.InMemory -eq $total -and $r.LongInMemory -eq $longCount -and $r.Streaming -eq 0 -and $r.DecompressedInBackground -eq 0)
Check "second run changes nothing" ((Invoke-Core $dir $true 60 $true).Changed -eq 0)

"4. long sounds only"
$r = Invoke-Core $dir $false 60 $true
Check "$longCount in memory, all long" ($r.State -eq 'on' -and $r.InMemory -eq $longCount -and $r.LongInMemory -eq $longCount -and $r.Streaming -eq $expected)

"5. all off again"
$r = Invoke-Core $dir $false 60 $false
Check "identical to step 1" ((Compare-Object (Get-Hashes $dir) $off).Count -eq 0)

"6. damaged name"
$c = $data.clips[0]
$fs = [IO.File]::Open((Join-Path $dir $c.file), 'Open', 'ReadWrite')
$fs.Position = [int64]$c.nameOffset + 4; $b = $fs.ReadByte(); $fs.Position = [int64]$c.nameOffset + 4; $fs.WriteByte(($b + 1) % 256); $fs.Dispose()
$before = Get-Hashes $dir
$r = Invoke-Core $dir $true 60 $true
Check "state unknown, nothing written" ($r.State -eq 'unknown' -and (Compare-Object (Get-Hashes $dir) $before).Count -eq 0)

Remove-Item -Recurse -Force $Temp -Confirm:$false
if ($fail -gt 0) { throw "$fail check(s) failed" }
"All checks passed."
