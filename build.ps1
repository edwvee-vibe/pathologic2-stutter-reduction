# Build Stutter Reduction:
#   data\streaming-clips.json (the game's streamed sounds, from tools\build-audio-data.py; -RefreshData runs it again,
#   which needs the original game files) -> obj\audio.data (embedded into the preloader patcher)
#   -> dist\Pathologic2StutterReduction.dll (plugin), dist\Pathologic2StutterReduction.Preloader.dll (patcher)
#   -> dist\Pathologic2StutterReduction-<version>.zip, extracted into the game folder.
# Example: powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 [-GameDir "D:\Games\Pathologic"] [-RefreshData]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Pathologic",
    [switch]$RefreshData
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$obj = Join-Path $root 'obj'
$json = Join-Path $root 'data\streaming-clips.json'

if (-not (Test-Path "$GameDir\Pathologic_Data\Managed\Assembly-CSharp.dll")) { throw "Game not found: $GameDir" }
if (-not (Test-Path "$GameDir\BepInEx\core\BepInEx.dll")) { throw "BepInEx not found in the game folder: $GameDir\BepInEx\core" }

if ($RefreshData -or -not (Test-Path $json)) {
    & python (Join-Path $root 'tools\build-audio-data.py') --game $GameDir --out $json
    if ($LASTEXITCODE -ne 0) { throw "tools\build-audio-data.py failed" }
}

# data -> obj\audio.data: gzip of "P2SR-AUDIO 2<TAB>version", then per clip
# kind (S streamed, D decompressed on load), file, nameOffset, loadTypeOffset, backgroundOffset, background, seconds, name
New-Item -ItemType Directory -Force $obj, $dist | Out-Null
$data = Get-Content $json -Raw -Encoding UTF8 | ConvertFrom-Json
$sb = New-Object System.Text.StringBuilder
[void]$sb.Append("P2SR-AUDIO 2`t$($data.gameVersion)`n")
$inv = [Globalization.CultureInfo]::InvariantCulture
foreach ($set in @(@('S', $data.clips), @('D', $data.decompress))) {
    foreach ($c in $set[1]) {
        if ($c.name -match "[`t`r`n]") { throw "Clip name with a tab or line break: $($c.name)" }
        [void]$sb.Append("$($set[0])`t$($c.file)`t$($c.nameOffset)`t$($c.loadTypeOffset)`t$($c.backgroundOffset)`t$($c.background)`t")
        [void]$sb.Append(([double]$c.seconds).ToString('0.###', $inv)).Append("`t").Append($c.name).Append("`n")
    }
}
$bytes = [Text.Encoding]::UTF8.GetBytes($sb.ToString())
$out = [IO.File]::Create((Join-Path $obj 'audio.data'))
try {
    $gz = New-Object IO.Compression.GZipStream($out, [IO.Compression.CompressionLevel]::Optimal)
    $gz.Write($bytes, 0, $bytes.Length)
    $gz.Dispose()
} finally {
    $out.Dispose()
}
"Sound data: $($data.clips.Count) streamed and $(@($data.decompress).Count) decompressed-on-load clips of game $($data.gameVersion)"

# Preload list for the plugin (tools\build-preload-data.py): "R<TAB>resource path" and "P<TAB>sound name to keep loaded".
if (-not $data.preload) { throw "No 'preload' section in $json; run tools\build-preload-data.py" }
$pl = New-Object System.Text.StringBuilder
foreach ($p in $data.preload.resources) { [void]$pl.Append("R`t$p`n") }
foreach ($n in $data.preload.pin) { [void]$pl.Append("P`t$n`n") }
foreach ($n in @($data.preload.npc)) { if ($n) { [void]$pl.Append("N`t$n`n") } }
[IO.File]::WriteAllText((Join-Path $obj 'preload.txt'), $pl.ToString(), (New-Object Text.UTF8Encoding($false)))
"Preload list: $(@($data.preload.resources).Count) resources, $(@($data.preload.pin).Count) sound names, $(@($data.preload.npc).Count) street NPC prefabs"

foreach ($proj in @('src\Plugin\Pathologic2StutterReduction.csproj', 'src\Preloader\Pathologic2StutterReduction.Preloader.csproj')) {
    & dotnet build (Join-Path $root $proj) -c Release -nologo "-p:GameDir=$GameDir" "-p:OutDir=$root\bin\Release\"
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $proj" }
}
$plugin = Join-Path $root 'bin\Release\Pathologic2StutterReduction.dll'
$patcher = Join-Path $root 'bin\Release\Pathologic2StutterReduction.Preloader.dll'
Copy-Item $plugin, $patcher $dist -Force
$version = (Get-Item $plugin).VersionInfo.ProductVersion -replace '\+.*$', ''
"Done: $dist (version $version)"

# Release archive, extracted into the game folder. ZipArchive instead of Compress-Archive: PS 5.1 writes entry names with
# backslashes, which some unpackers mishandle.
$zip = Join-Path $dist "Pathologic2StutterReduction-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force -Confirm:$false }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    $entries = @(
        @($plugin, 'BepInEx/plugins/pathologic2-stutter-reduction/'),
        @("$root\README.md", 'BepInEx/plugins/pathologic2-stutter-reduction/'),
        @("$root\LICENSE", 'BepInEx/plugins/pathologic2-stutter-reduction/'),
        @($patcher, 'BepInEx/patchers/pathologic2-stutter-reduction/')
    )
    foreach ($e in $entries) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $e[0], $e[1] + [IO.Path]::GetFileName($e[0])) | Out-Null
    }
} finally {
    $archive.Dispose()
}
"Release archive: $zip"
