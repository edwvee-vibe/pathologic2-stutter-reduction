// Settings shared by the preloader patcher and the plugin (compiled into both): one config file,
// BepInEx\config\pathologic2.stutterreduction.cfg. The plugin's GUID gives the same file name.
using BepInEx.Configuration;

namespace Pathologic2StutterReduction
{
    internal static class Settings
    {
        public const string Guid = "pathologic2.stutterreduction";
        public const string FileName = Guid + ".cfg";

        public static ConfigEntry<bool> BindSoundsInMemory(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "ShortSoundsInMemory", true,
                "The game streams almost all of its sounds from disk, even half-second ones; starting and preparing those streams " +
                "made most of the short hitches while walking, especially in infected districts. true: sounds up to MaxSeconds are " +
                "kept in memory (compressed) and loaded in the background. false: the original game files.\n" +
                "Applied to the game files at the next game start (Pathologic_Data\\resources.assets and 22 sharedassets*.assets, " +
                "2 bytes per sound). Set to false and start the game once before removing the mod.");
        }

        public static ConfigEntry<float> BindMaxSeconds(ConfigFile cfg)
        {
            return cfg.Bind("Sounds", "MaxSeconds", 60f, new ConfigDescription(
                "Sounds up to this long are kept in memory; longer ones (music, long ambiences) stay streamed. 60 s: 3454 sounds, " +
                "378 MB compressed if all were loaded at once (only the ones in use are). Applied at the next game start.",
                new AcceptableValueRange<float>(1f, 600f)));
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
