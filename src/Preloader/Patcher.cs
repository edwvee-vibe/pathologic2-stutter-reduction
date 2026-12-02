// BepInEx 5 preloader patcher: runs at every game start, before the first scene loads, and puts the game's sound files
// into the state set in the config (short and long sounds in memory, or the original). Patches no assemblies: TargetDLLs is empty.
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Mono.Cecil;

namespace Pathologic2StutterReduction
{
    public static class Patcher
    {
        static readonly string Version = typeof(Patcher).Assembly.GetName().Version.ToString(3);

        public static IEnumerable<string> TargetDLLs
        {
            get { return new string[0]; }
        }

        public static void Patch(AssemblyDefinition assembly) { }

        public static void Initialize()
        {
            ManualLogSource log = Logger.CreateLogSource("StutterReduction");
            try
            {
                ConfigFile cfg = new ConfigFile(Path.Combine(Paths.ConfigPath, Settings.FileName), true);
                ConfigEntry<bool> enabled = Settings.BindSoundsInMemory(cfg);
                ConfigEntry<float> maxSeconds = Settings.BindMaxSeconds(cfg);
                ConfigEntry<bool> longSounds = Settings.BindLongSoundsInMemory(cfg);
                string dataDir = Path.GetDirectoryName(Paths.ManagedPath); // Pathologic_Data
                // The decompressed-on-load sounds are always put back to the original (an option of a 1.1.0 test build moved
                // them to background loading); the plugin preloads them instead.
                AudioResult r = AudioCore.Run(dataDir, enabled.Value, maxSeconds.Value, longSounds.Value, s => log.LogInfo(s), s => log.LogWarning(s));
                log.LogMessage("Pathologic 2 Stutter Reduction " + Version + ": short sounds in memory " + (enabled.Value ? "on" : "off") +
                               " (up to " + maxSeconds.Value + " s), long sounds in memory " + (longSounds.Value ? "on" : "off") +
                               "; game files: " + r);
            }
            catch (Exception e)
            {
                log.LogError("Pathologic 2 Stutter Reduction " + Version + ": sounds in memory failed, nothing changed: " + e);
            }
            try
            {
                ConfigFile cfg = new ConfigFile(Path.Combine(Paths.ConfigPath, Settings.FileName), true);
                ConfigEntry<bool> colliders = Settings.BindReplaceMirroredColliders(cfg);
                ColliderResult c = ColliderCore.Run(Path.GetDirectoryName(Paths.ManagedPath), colliders.Value, s => log.LogInfo(s), s => log.LogWarning(s));
                log.LogMessage("Pathologic 2 Stutter Reduction " + Version + ": mirrored colliders " + (colliders.Value ? "replaced" : "original") +
                               "; game files: " + c);
            }
            catch (Exception e)
            {
                log.LogError("Pathologic 2 Stutter Reduction " + Version + ": mirrored colliders failed, nothing changed: " + e);
            }
            finally
            {
                Logger.Sources.Remove(log);
            }
        }
    }
}
