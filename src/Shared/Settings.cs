// Settings shared by the preloader patcher and the plugin (compiled into both): one config file,
// BepInEx\config\pathologic2.stutterreduction.cfg. The plugin's GUID gives the same file name.
using BepInEx.Configuration;

namespace Pathologic2StutterReduction
{
    internal static class Settings
    {
        public const string Guid = "pathologic2.stutterreduction";
        public const string FileName = Guid + ".cfg";

        public static ConfigEntry<bool> BindReplaceMirroredColliders(ConfigFile cfg)
        {
            return cfg.Bind("Physics", "ReplaceMirroredColliders", true,
                "The locomotive at the military base by the railway station and the car coupled to it ('Coal-car' in the game files) " +
                "are mirrored (scale -1), and Unity prepares a mirrored copy of their collision meshes (40,000 and 14,000 vertices) " +
                "each time the base appears: about " +
                "110 ms in that frame. true: those 4 colliders (2 in each version of the base) are switched off in the scene files " +
                "and the mod adds the same colliders without the mirroring, prepared on a background thread. false: the original.\n" +
                "Applied to the game files at the next game start (Pathologic_Data\\level526 and level527, 1 byte per collider). " +
                "Set this to false and start the game once before removing the mod.");
        }

        public static ConfigEntry<bool> BindSoundsInMemory(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "ShortSoundsInMemory", true,
                "The game streams almost all of its sounds from disk, even half-second ones; starting and preparing those streams " +
                "made most of the short hitches while walking, especially in infected districts. true: sounds up to MaxSeconds are " +
                "kept in memory (compressed) and loaded in the background. false: the original game files.\n" +
                "Applied to the game files at the next game start (Pathologic_Data\\resources.assets and 22 sharedassets*.assets, " +
                "2 bytes per sound). Set this and LongSoundsInMemory to false and start the game once before removing the mod.");
        }

        public static ConfigEntry<float> BindMaxSeconds(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "MaxSeconds", 60f, new ConfigDescription(
                "Where ShortSoundsInMemory ends and LongSoundsInMemory begins. 60 s: 3454 short sounds, 378 MB compressed if all " +
                "were loaded at once (only the ones in use are). Applied at the next game start.",
                new AcceptableValueRange<float>(1f, 600f)));
        }

        public static ConfigEntry<bool> BindLongSoundsInMemory(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "LongSoundsInMemory", true,
                "Sounds longer than MaxSeconds: district music and long ambiences (83 sounds, 20 s to 7 min). Starting such a " +
                "streamed track took 3-15 ms on the main thread, often about 13 ms, each time the music of a district changed; " +
                "from memory, about 1 ms. true: kept in memory (compressed) and loaded in the background when their scene loads, " +
                "a few MB to 21 MB each (585 MB if all were loaded at once; only the ones in use are). false: streamed, as in the " +
                "game. Applied to the game files at the next game start. Set both this and ShortSoundsInMemory to false and " +
                "start the game once before removing the mod.");
        }

        public static ConfigEntry<bool> BindPreload(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "PreloadDecompressedSounds", true,
                "724 short sounds (footsteps, inventory and interface sounds, quest sounds) are decompressed on the main thread when " +
                "the object that uses them loads, and again after the game's memory cleanups. true: they are loaded and " +
                "decompressed once in the main menu and kept in memory for the whole session (about 120-170 MB). The game files " +
                "are not changed. Takes effect at the next game start.");
        }

        public static ConfigEntry<bool> BindFlockCache(ConfigFile cfg)
        {
            return cfg.Bind("Birds", "RememberFlockController", true,
                "Bird landing spots in district scenes look for their flock controller through every object in memory each time a " +
                "district appears (about 4 ms in that frame). Remember it instead; same result. false = as in the game.");
        }
    }
}
