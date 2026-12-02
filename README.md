# Stutter Reduction for Pathologic 2

A BepInEx mod about the short stutters (hitches) you get while walking or running through the Town. It does not remove
every stutter, but it removes most of them: in my recordings, frames over 20 ms became about ten times rarer, and frames
over 33 ms went away while walking. It costs memory: about 3 GB of RAM and 1 GB of video memory with the default
settings (see [Memory](#memory)).

The stutters were noticeable on a Ryzen 7 9800X3D with a GeForce RTX 4080, at least with a mod that increases the draw
distance (more houses and districts loaded around the player), and they went down a lot with this mod. The difference
from the sounds is most noticeable in infected districts.

> **Caution:** the mod changes how the game loads its sounds, and it was not tested across the whole game. Sounds were
> only checked on runs through the Town on day 3. If a sound goes missing or starts late, set
> `ShortSoundsInMemory = false` and `LongSoundsInMemory = false` in the config (see [Disable or uninstall](#disable-or-uninstall)) and please report it.
> The mod also writes to the game files at every game start (sounds, see below, and two colliders of one scene, part 6b);
> Steam's "Verify integrity of game files" restores them.

## What it changes

### 1. Short sounds in memory instead of streaming from disk
The game streams almost all of its sounds from disk: 3537 of its 4498 audio clips, including about 2900 that are shorter
than 10 seconds (footsteps, flags, fires, screams, lines). The game's sound emitters start and stop them all the time,
and every scene preloads its sounds when it appears. In the recordings this was the most common cause of stutters:
about +10 ms on top of a normal frame, often several in a row, and more in infected districts.

The mod switches the streamed sounds up to 60 seconds long (3454 clips) to "Compressed In Memory" and lets their data
load in the background. Only the sounds in use are in memory, in compressed form (all 3454 together would be 378 MB).

Music and long ambiences (83 clips, 20 s to 7 min) are a separate setting, also on by default. Starting a streamed music
track took 3 to 15 ms on the main thread (often about 13 ms) every time the music of a district changed; from memory it
takes about 1 ms. They are loaded in the background with the scene that uses them, a few MB to 21 MB each.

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

A flock also creates all of its birds in the frame it appears. With `BirdsPerFrame` (16 by default) a new flock
creates 16 birds per frame until it has all of them, using the game's own code for adding a bird.

In practice this matters mostly for one flock: the swarm of crows circling over the Cathedral
(`CrowsModel_BadOmen`), which the game creates when the Bridge district loads. It is 500 birds, and creating them took
one frame of about 30 ms, every time, in my day 3 walks. With the mod they take about 30 frames (a quarter of a second
at 120 fps), at most about 1 ms per frame. On day 8 the game does not create this swarm at all; other days were not
checked. The ordinary flocks seen around the Town are small, so for them the change makes little difference.

### 3. Short sounds decompressed once, in the main menu
Another 724 short sounds (footsteps, inventory and interface sounds, quest sounds) are "decompressed on load": when the
NPC or object that uses them loads, the game unpacks them into memory on the main thread, in that frame, and again
after each of the game's memory cleanups has thrown them out. The mod loads them in the main menu right after the game
starts (a little every frame, about 4 seconds) and keeps them in memory for the whole session, so the game finds them
ready. This costs about 200 MB of memory. The game files are not changed for this.

### 4. Preloading in the main menu
After the main menu appears, the mod loads things the game would otherwise load for the first time in the middle of a
walk, and keeps them for the whole session. The main menu is busy for about 10 to 20 seconds while this runs; loading a
save in the meantime simply waits for it. A line at the bottom of the screen shows the current step, its progress and
the time so far, and disappears when the preload is over. None of this changes the game files.
- **All sounds** (`PreloadAllSounds`): every sound of the game's resources and of all 503 outdoor scenes of the Town
  (districts, houses' outsides, rocks, sound scenes; not interiors). To get at a scene's sounds, the mod loads the scene,
  switches all of it off before any of its scripts run, and unloads it again; the game's own scene loading waits
  meanwhile and never sees these scenes.
- **Shader warm-up** (`WarmUpShaders`): while those scenes are loaded, every variant of their shaders is prepared for
  the graphics card, and the shaders are kept. Unity does this again in every session; the graphics driver's shader
  cache does not cover it.
- **Street NPC textures** (`PreloadNpcTextures`, **off by default**): about 200 prefabs of city people, children,
  soldiers, animals and the plague cloud are loaded from the game's resources, their textures are kept at full
  resolution, the prefabs themselves are let go. It made no difference to hitches in test walks, and those textures count
  against the game's texture streaming budget (3200 MB, reached on busy routes), so the Town's textures got blurrier.
- **City textures** (`PreloadCityTextures`, **off by default**): every texture of the Town at full resolution, with
  texture streaming switched off. About 7 GB of video memory, and in my recordings it made no measurable difference;
  left in for those who want to try it.

### 5. Houses and districts unloaded a little later
Houses, landmarks and whole districts are separate scenes: the game loads one when you come within a certain distance
and unloads it when you walk away, but only 5 to 10 m farther than where it loaded it. Walk back and forth near that
line and the same scene is loaded again, with the same hitch. In my recorded walks a third to two thirds of all scene
loads were such repeats, and in half of them the player was less than 92 m from where the scene had been unloaded.

`UnloadMarginHouses` (75 m by default, houses and special buildings) and `UnloadMarginDistricts` (50 m, whole
districts) add to the unload distance only, at the moment the game checks it; the distance at
which things load is unchanged, and so are the distances themselves (other mods that change them still work). On a
route walked there and back, 100 m cut the repeated loads from 77 to 30 and the time spent loading scenes by 15 %;
about 30 more scenes stayed loaded at once, with little extra memory (the textures stay within the game's streaming
budget either way). The defaults are lower: by the recorded walks, 75 m keeps about 40-50 % of the houses that would
be loaded again; districts are large and heavier to keep loaded, so they get less. 0 = as in the game.

When the game unloads a district, Unity destroys all of its objects (about 2,000 to 4,500) in the frame it unloads
it: 2 to 6 ms more in that frame. `SpreadUnload` destroys the objects of large city scenes itself first, spread over
100 frames (`UnloadFrames`; a district of 2,000 objects: 20 per frame), and unloads the scene when it is empty. The game has
already let go of the scene by then and does not wait for the unload. On the same 1-minute route (day 3), the unload
work in the worst frame of each district dropped from 1.5-5.8 ms to 0-2.4 ms with 400 objects per frame (4 to 14
frames); leaving Skladi went from 18.9 to 14.0 ms, Jilniki from 18.8 to 16.3 ms.

### 5a. Characters appearing in a group
The first time a character is drawn, Unity prepares each of its skinned parts on the main thread. A quest scene can switch
a dozen characters on at once: the children of the Doghead game on the Bridge (about 580 parts) made 2 to 4 frames of 15
to 21 ms the moment they came into view. `StaggeredReveal` lets the parts of characters the game switches on through 50
per frame (`[Characters] PartsPerFrame`) and has Unity prepare each one right then (`updateWhenOffscreen` for two
frames), instead of all of them in the frame they first come into view. A group of a dozen takes about 12 frames, before
they come into view. On the Bridge (day 3) the hitch was in 4 of 5 runs without it and in none of 6 with it. Not the player.

### 5b. Loading at the same pace at any frame rate
The game's loading queue (scenes and characters being loaded, bound to the game's logic and unloaded) does one step per
frame, and none in a frame that already had something heavy. At 50 fps the world therefore streams in 2.4 times slower
than at 120 fps, and things are seen appearing. `[LowFpsCompensation] LoadingQueue` gives the queue as many steps per frame as it
would get at `ReferenceFps` (120): at 50 fps, 2 to 3. At 50 fps on a route through the Bridge and Serdechnik, the time
from a scene loading to the game finishing with it (90th percentile) went from 78 to 22 ms (it was 30 ms at 142 fps
without it), with no more long frames. `StaggeredReveal` and `SpreadUnload` keep the same pace per second too.

If the game runs steadily above about 80 fps, `[LowFpsCompensation] LoadingQueue` is probably better switched off. There
it has little to make up for, and after a single long frame it still gives the queue extra steps in the next frame,
even though the game would skip a step right after a heavy frame.

Grass has a limit of the same kind: the game creates at most one new piece of grass per frame for all grass layers
together (pieces within 3 m always), so the grass around the player grows in visibly when running, the more so at a low
frame rate or a long grass distance. `[Grass] PiecesPerSecond` (120) lets it create that many per second at any frame
rate, more per frame when needed (up to `MaxPiecesPerFrame`, 8) and never fewer than the game's one. 120 keeps the
game's pace at 120 fps; at a higher frame rate it changes nothing unless raised. Not checked in the game yet.

### 6. The game's code compiled up front
The game runs on Mono, which turns each method of the game's code into machine code the first time it is called. So
the first time a piece of NPC behaviour or a quest runs in a session, it is compiled first, on the main thread, in that
very frame. `PrecompileGameCode` compiles all of the game's code (38,000 methods; generic ones cannot be done ahead and
are left as they are) on a background thread while the main menu is shown: about 1 second and 20 MB of memory. On a
1-minute route through the Bridge, Stvorki, Pochka, Serdechnik and Utroba, the script hitches of the first seconds
(+6 to +10 ms, 8 in 6 runs without it) were gone in all 3 runs with it; the one script hitch that stayed happens at the
same spot every time, so it is the game's own work there, not compilation.

### 6a. Behaviour trees of characters loaded up front
Each kind of character behaviour (75 trees: idling, patrolling, fighting, the plague cloud, ...) is loaded the first
time a character needs it, with a load that blocks the frame, and its XML is parsed then too. Alone such a load takes
1.5 to 8 ms, but while a scene is loading in the background it waits for it: next to the railway station on day 10 a
boy's `IdlePreset_AI` took 104 ms while the military base was loading, and in two other walks 46 and 52 ms.
`PreloadBehaviourTrees` loads and parses all of them in the main menu (a few tens of milliseconds), as the game's own
`PreloadBehaviors` option (off) would do at start-up. On the same 5-minute route from the station, the blocking loads
went from 1 (104 ms) to none. The military base itself still takes about 120 ms to appear; that is part 6b.

### 6b. The mirrored locomotive
Walking from the railway station towards the Bridge, the game froze for about an eighth of a second, every time, at the
same spot: the frame in which the military base next to the station appears took about 125 ms. Not the ten soldiers,
the five tents or the 5,200 objects of the base: together they cost about 5 ms. It was one locomotive.

The locomotive and the car coupled to it (called `Coal-car` in the game files, though it carries guns, and with a
Cyrillic "С" at the start of its name) stand under a parent object with scale (-1, 1, 1): someone mirrored the train,
probably to make it face the other way. Mirroring a model costs nothing to draw. But the locomotive's collider is a
*convex* mesh collider built on its full render mesh: 40,000 vertices, from which the physics engine makes a hull of
at most 255 faces, more or less a box. The game files carry that hull ready-made for normal colliders, but not for
mirrored ones: Unity has to mirror the mesh and compute the hull from scratch, on the main thread, each time the
collider is created. So each time the base appeared, the game spent 98 ms working out the box around a locomotive
(and 11 ms more for its car, 14,000 vertices). Preparing the data ahead of time does not help, nor does keeping a second
collider on the same mesh alive: as long as the collider is mirrored, it is cooked again.

`ReplaceMirroredColliders` switches these colliders off in the scene files (1 byte each, in the base and in its
"army leaving" version; the original bytes are written back when it is off) and adds the same colliders without the
mirroring: the mesh is copied with the train's position, rotation and mirroring applied, the hull is computed on a
background thread (about 130 ms, while the player is still far away) and the new collider takes 0.5 ms to add. The
copies are kept, so when the base appears again they are added at once. In 3 runs past the station the frame went from
about 125 ms to 19-21 ms. Of the 508 mirrored mesh colliders in the Town, all the others are small (doors of about 500
vertices), so this is the only one handled.

`BakeMeshColliders` is a broader attempt from the same search: while the city scenes are loaded in the main menu, it
prepares the physics data of all their mesh colliders (948 meshes, about 0.1 s on background threads) and keeps the 37
that took at least 1 ms. It did nothing for the locomotive (mirrored), and whether it helps anywhere else was not
measured: most colliders have their data ready in the game files anyway.

## What is not fixed
**The hitch when a district appears is not fixed, and may not be fixable.** When the game loads a district, Unity
creates and switches on the whole scene (2,000 to 4,500 objects) in one frame, on the main thread, and nothing can run
in between: the mod's code only gets the scene after it is all switched on. With everything above, that frame still
takes 14 to 20 ms (Serdechnik, Skladi, Utroba, Polyhedron), about half of it Unity's own work of setting up the
scene's objects. It cannot be spread over several frames from a mod. An experiment that saved most of a district
switched off in its scene file and let the mod switch it on piece by piece afterwards took only about 3 ms off
(Serdechnik: 16 to 13 ms), because Unity still has to read and create every object in that one frame; it is not part
of the mod.

What the mod does fix around districts is everything that is not Unity's own work: the sounds, the behaviour trees,
the mirrored locomotive, unloading spread over frames, scenes kept loaded a little longer so they are not loaded again.


## Measurements
Recorded with a frame-time recorder, running through the Town at the same speed (about 5 to 9 minutes each). Frames
when the map, inventory or a dialog opens are left out, and so are the first 5 seconds of each recording.

| Per minute of walking | Before | 1.0 (parts 1-3) | 1.1 (all default settings) |
|---|---|---|---|
| Stutters (a frame twice as long as usual and 8+ ms longer) | 25 | 3.5 | 2.5 |
| of them in the sound update | 16.9 | 1.3 | 0 |
| of them when a district appears | 5.5 | 0.7 | 0.9 |
| Frames over 20 ms | 8.2 | 0.7 | 0.9 |
| Frames over 33 ms | 2.9 | 0.2 | 0 |
| Worst frame | 50 ms | 46 ms | 24 ms |

A normal frame was about 6 to 7 ms (around 150 fps). The routes were similar but not identical: the 1.1 one went through
more crowded districts, which is why its frames over 20 ms are not lower than 1.0's; the worst frame and the frames over
33 ms are the clearer difference. What is left is mostly a district or a house appearing (Unity creating thousands of
objects) and an occasional heavy NPC spawn.

> **Hardware monitors:** MSI Afterburner's hardware polling (GPU temperature, clocks, power, once a second by default)
> caused its own hitch at the same moment of every second in my recordings: about half of the remaining frames over
> 20 ms. If you watch a frame-time graph, RivaTuner Statistics Server alone draws it without polling; in Afterburner
> you can raise the hardware polling period (Settings, Monitoring) to 5000 ms.

## Memory
Measured as the Task Manager shows it: "Memory" of the game process (private working set) and its dedicated GPU memory,
30 seconds after loading the same save (indoors, with four districts loaded around). Each line is the difference to the
mod switched off. The numbers are rounded: the same configuration measured twice differed by about 20 MB, but how long
the game stays in the main menu changes its own memory use a lot.

| Setting | RAM | Video memory |
|---|---|---|
| `ShortSoundsInMemory` | +20 MB (more in sound-rich places) | 0 |
| `LongSoundsInMemory` | +30 MB (the music of the districts around) | 0 |
| `PreloadDecompressedSounds` | +190 MB | 0 |
| `PreloadAllSounds` with the two sound settings above on | +1.7 GB | 0 |
| `WarmUpShaders` | up to +0.85 GB (mostly shared with `PreloadAllSounds`: going through the Town's scenes) | 0 |
| `PreloadNpcTextures` (off by default) | +0.2 GB | +1 GB |
| `RememberFlockController` | none | none |
| **All of the above (measured with `PreloadNpcTextures` on)** | **+3.1 GB** | **+1.1 GB** |
| `PreloadCityTextures` (off by default) | +0.3 GB | +7 GB |

For comparison, without the mod the game used about 1.8 GB of RAM and 1.7 GB of video memory at this point, and its own
use grows while you play (its memory cleanups run only now and then).

## Requirements
- Pathologic 2, game version 2.1.31648 (the current Steam version). For another version the sound part does nothing
  and says so in `BepInEx\LogOutput.log`.
- BepInEx 5 x64.

## Installation
1. Install BepInEx 5 x64 into the game folder and start the game once.
2. Extract the archive into the game folder. You get `BepInEx\plugins\pathologic2-stutter-reduction\` and
   `BepInEx\patchers\pathologic2-stutter-reduction\`.
3. Start the game. `BepInEx\LogOutput.log` shows a line like
   `Pathologic 2 Stutter Reduction 1.1.0: short sounds in memory on (up to 60 s), long sounds in memory on; game files: on (3537 clips in memory, ...)`.
   After the main menu appears, `City preload: ...` lines show what was preloaded; after a save is loaded,
   `Sounds loaded now: ... 0 streamed` shows that the sound change is in effect.

## Settings
`BepInEx\config\pathologic2.stutterreduction.cfg`:
- `[Sounds] ShortSoundsInMemory` (true), `LongSoundsInMemory` (true) and `MaxSeconds` (60, where short ends and long
  begins): applied to the game files at the next game start.
- `[Sounds] PreloadDecompressedSounds` (true): the sounds of part 3.
- `[City] PreloadAllSounds` (true), `WarmUpShaders` (true), `PreloadNpcTextures` (false), `PreloadCityTextures` (false):
  part 4.
- `[Birds] RememberFlockController` (true), `BirdsPerFrame` (16, 0 = all at once as in the game), `LogFlocks` (false:
  write each new flock, its birds and frames to `LogOutput.log`).
- `[Interface] ShowPreloadStatus` (true): the preload line at the bottom of the screen.
- `[Scripts] PrecompileGameCode` (true): part 6. `PreloadBehaviourTrees` (true): part 6a.
- `[Physics] ReplaceMirroredColliders` (true, applied to the game files at the next game start), `BakeMeshColliders`
  (true), `BakeMeshCollidersKeepMs` (1): part 6b.
- `[Characters] StaggeredReveal` (true), `PartsPerFrame` (50), `PrepareOffscreen` (true), `LogReveals` (false): part 5a.
- `[LowFpsCompensation] LoadingQueue` (true), `TextureUploads` (false), `ReferenceFps` (120): part 5b. Above about
  80 fps, `LoadingQueue` is probably better off.
  `[Characters] PartsPerFrame` and `[Streaming] UnloadFrames` are counted in frames at `ReferenceFps` too.
- `[Grass] PiecesPerSecond` (120, 0 = one per frame as in the game), `MaxPiecesPerFrame` (8): part 5b.
- `[Streaming] SpreadUnload` (true), `UnloadFrames` (100), `LogSpreadUnloads` (false): part 5.
- `[Streaming] UnloadMarginHouses` (75) and `UnloadMarginDistricts` (50), meters, 0 = as in the game: part 5.

Everything except the birds, the preload line and the unload margin takes effect at the next game start.

## Disable or uninstall
1. Set `ShortSoundsInMemory = false`, `LongSoundsInMemory = false` and `ReplaceMirroredColliders = false` and start the
   game once: the original sound and collider bytes are written back.
2. Delete both `pathologic2-stutter-reduction` folders (in `BepInEx\plugins` and `BepInEx\patchers`).

Steam's "Verify integrity of game files" also restores the original files.

## Building
`build.ps1` builds both DLLs and the release archive; the sound list (`data\streaming-clips.json`) comes from
`tools\build-audio-data.py`, the preload lists (sounds, street NPCs) from `tools\build-preload-data.py`, the mirrored
colliders (`data\mirrored-colliders.tsv`) from `tools\build-collider-data.py` (Python with UnityPy; all read the original
game files only). `install.ps1` copies the DLLs into the game; `install.ps1 -Uninstall` writes the original sound and
collider bytes back first, then removes them.

## License
MIT
