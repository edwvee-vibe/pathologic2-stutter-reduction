# Install: copies dist\Pathologic2StutterReduction.dll to <Game>\BepInEx\plugins\pathologic2-stutter-reduction\ and
# dist\Pathologic2StutterReduction.Preloader.dll to <Game>\BepInEx\patchers\pathologic2-stutter-reduction\. The sound
# and collider changes themselves are made by the preloader at the next game start.
# -Uninstall first writes the original sound and collider bytes back into the game files, then removes both folders
# (the config BepInEx\config\pathologic2.stutterreduction.cfg stays).
# Example: powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 [-GameDir ...] [-Uninstall]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Pathologic",
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$pluginDir = Join-Path $GameDir 'BepInEx\plugins\pathologic2-stutter-reduction'
$patcherDir = Join-Path $GameDir 'BepInEx\patchers\pathologic2-stutter-reduction'
if (-not (Test-Path "$GameDir\BepInEx\core\BepInEx.dll")) { throw "BepInEx 5 not found in the game folder: $GameDir" }
if (Get-Process -Name 'Pathologic' -ErrorAction SilentlyContinue) { throw "Pathologic 2 is running. Close the game first." }

if ($Uninstall) {
    $dll = Join-Path $patcherDir 'Pathologic2StutterReduction.Preloader.dll'
    if (-not (Test-Path $dll)) { $dll = Join-Path $root 'dist\Pathologic2StutterReduction.Preloader.dll' }
    if (Test-Path $dll) {
        # Load from bytes: the file can then be deleted. Only AudioCore is used (no BepInEx types needed).
        $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
        $core = $asm.GetType('Pathologic2StutterReduction.AudioCore')
        $info = [Action[string]] { param($s) "  $s" | Write-Host }
        $warn = [Action[string]] { param($s) "  WARNING: $s" | Write-Host }
        $r = $core.GetMethod('Run').Invoke($null, @([string](Join-Path $GameDir 'Pathologic_Data'), $false, [double]0, $false, $info, $warn))
        if ($r.State -ne 'off') {
            throw "The original sound bytes could not be written back (state: $($r.State)). Nothing removed. Steam's 'Verify integrity of game files' restores them."
        }
        "Sounds: original game files ($($r.Changed) clips written back)."
        $cc = $asm.GetType('Pathologic2StutterReduction.ColliderCore')
        if ($cc) {
            $c = $cc.GetMethod('Run').Invoke($null, @([string](Join-Path $GameDir 'Pathologic_Data'), $false, $info, $warn))
            if ($c.State -ne 'original') {
                throw "The original collider bytes could not be written back (state: $($c.State)). Nothing removed. Steam's 'Verify integrity of game files' restores them."
            }
            "Mirrored colliders: original scene files ($($c.Changed) colliders written back)."
        }
    }
    foreach ($d in $pluginDir, $patcherDir) {
        if (Test-Path $d) { Remove-Item -Recurse -Force $d -Confirm:$false; "Removed: $d" }
    }
    return
}

foreach ($f in 'Pathologic2StutterReduction.dll', 'Pathologic2StutterReduction.Preloader.dll') {
    if (-not (Test-Path (Join-Path $root "dist\$f"))) { throw "dist\$f not found; run build.ps1 first" }
}
New-Item -ItemType Directory -Force $pluginDir, $patcherDir | Out-Null
Copy-Item (Join-Path $root 'dist\Pathologic2StutterReduction.dll') $pluginDir -Force
Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') $pluginDir -Force
Copy-Item (Join-Path $root 'dist\Pathologic2StutterReduction.Preloader.dll') $patcherDir -Force
"Installed: $pluginDir"
"Installed: $patcherDir (sounds are set at the next game start)"
