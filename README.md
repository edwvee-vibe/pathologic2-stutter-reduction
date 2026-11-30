# Stutter Reduction for Pathologic 2

A BepInEx mod about the short stutters (hitches) you get while walking or running through the Town. It does not remove
every stutter, but it removes most of them: with the two changes below, frames over 20 ms became about ten times rarer
in my recordings.

The stutters were noticeable on a Ryzen 7 9800X3D with a GeForce RTX 4080, at least with a mod that increases the draw
distance (more houses and districts loaded around the player), and they went down a lot with this mod. The difference
from the sounds is most noticeable in infected districts.

> **Caution:** the mod changes how the game loads its sounds, and it was not tested across the whole game. Sounds were
> only checked on a run through the Town on day 3. If a sound goes missing or starts late, set
> `ShortSoundsInMemory = false` in the config (see [Disable or uninstall](#disable-or-uninstall)) and please report it.
> The mod also writes to the game files at every game start (see below); Steam's "Verify integrity of game files"
> restores them.

## What it changes

### 1. Short sounds in memory instead of streaming from disk
The game streams almost all of its sounds from disk: 3537 of its 4498 audio clips, including about 2900 that are shorter
than 10 seconds (footsteps, flags, fires, screams, lines). The game's sound emitters start and stop them all the time,
and every scene preloads its sounds when it appears. In the recordings this was the most common cause of stutters:
about +10 ms on top of a normal frame, often several in a row, and more in infected districts.

The mod switches the streamed sounds up to 60 seconds long (3454 clips) to "Compressed In Memory" and lets their data
load in the background. Music and long ambiences (83 clips) stay streamed. Only the sounds in use are in memory, in
compressed form (all 3454 together would be 378 MB).

This is done in the game files: at every game start, before the game loads them, the mod's preloader patcher sets
2 bytes per sound in `Pathologic_Data\resources.assets` and 22 `sharedassets*.assets` files (file sizes stay the same).
Before writing, every sound's name is checked in the files, so after a game update the mod does nothing instead of
writing to the wrong place. With the setting off, it writes the original bytes back.

### 2. Birds' flock controller
The birds flying over the Town are run by **flock controllers** (`FlockController`): each one creates a flock of birds
and steers them around an area. District scenes also have **landing spot controllers** (`LandingSpotController`):
groups of points on roofs and wires where birds from a flock were meant to land. To know which flock to take birds from,
a landing spot controller has a field that points to a flock controller.

In Unity such a field is normally filled in when the scene is made, in the editor: the scene then stores a direct link
to the object. That is what "assigned" means. In Pathologic 2's district scenes the field is left empty. So every time a
district scene appears, its landing spot controller starts with nothing assigned and looks for a flock controller by
going through every object in memory (`Object.FindObjectOfType`), then writes
`... has no assigned FlockController, a random FlockController has been assigned` to the game's log. With the Town
loaded, that search took about 4 ms, in the very frame where a district appears, and it happens again on every load.

In this game version the landing itself is switched off (the landing spots' methods are empty), so the controller found
this way is not even used for anything you can see. The mod finds a flock controller once, remembers it and fills the
field in just before the game's own start-up code runs, so the game skips its search. The birds behave the same.

### 3. Short sounds decompressed once, in the main menu
Another 724 short sounds (footsteps, inventory and interface sounds, quest sounds) are "decompressed on load": when the
NPC or object that uses them loads, the game unpacks them into memory on the main thread, in that frame, and again
after each of the game's memory cleanups has thrown them out. The mod loads them in the main menu right after the game
starts (a little every frame, about 4 seconds) and keeps them in memory for the whole session, so the game finds them
ready. This costs about 100 MB of memory (measured: +106 MB for the whole game process after loading a save). The game
files are not changed for this.

## Measurements
Recorded with a frame-time recorder: about half of the walk through healthy districts, half through infected ones,
running at the same speed. Frames when the map, inventory or a dialog opens are left out.

| Per minute of walking | Before | With the mod |
|---|---|---|
| Stutters (a frame twice as long as usual and 8+ ms longer) | 25 | 3.5 |
| of them in the sound update | 16.5 | 1.2 |
| of them when a district appears | 5.6 | 0.7 |
| Frames over 20 ms | 8.2 | 0.7 |
| Frames over 33 ms | 2.8 | 0.2 |
| Frame when a district appears (typical / worst) | 28.6 / 50 ms | 12.4 / 23 ms |

A normal frame was about 6.5 ms (around 150 fps). The routes were similar but not identical; memory use was not
measured.

## Requirements
- Pathologic 2, game version 2.1.31648 (the current Steam version). For another version the sound part does nothing
  and says so in `BepInEx\LogOutput.log`.
- BepInEx 5 x64.

## Installation
1. Install BepInEx 5 x64 into the game folder and start the game once.
2. Extract the archive into the game folder. You get `BepInEx\plugins\pathologic2-stutter-reduction\` and
   `BepInEx\patchers\pathologic2-stutter-reduction\`.
3. Start the game. `BepInEx\LogOutput.log` shows a line like
   `Pathologic 2 Stutter Reduction 1.0.1: short sounds in memory on (up to 60 s); game files: on (3454 clips in memory, ...)`.
   After a save is loaded, `Sounds loaded now: ... streamed (0 of them up to 60 s)` shows that the change is in effect.

## Settings
`BepInEx\config\pathologic2.stutterreduction.cfg`:
- `[Sounds] ShortSoundsInMemory` (true) and `MaxSeconds` (60): applied to the game files at the next game start.
- `[Sounds] PreloadDecompressedSounds` (true): the sounds of part 3; takes effect at the next game start.
- `[Birds] RememberFlockController` (true).

## Disable or uninstall
1. Set `ShortSoundsInMemory = false` and start the game once: the original sound bytes are written back.
2. Delete both `pathologic2-stutter-reduction` folders (in `BepInEx\plugins` and `BepInEx\patchers`).

Steam's "Verify integrity of game files" also restores the original files.

## Building
`build.ps1` builds both DLLs and the release archive; the sound list (`data\streaming-clips.json`) comes from
`tools\build-audio-data.py` (Python with UnityPy, reads the original game files only). `install.ps1` copies the DLLs into
the game; `install.ps1 -Uninstall` writes the original sound bytes back first, then removes them.

## License
MIT
