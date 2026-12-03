using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The runtime part of Stutter Reduction (no window, settings in BepInEx\config\pathologic2.stutterreduction.cfg).
    /// The sound part is the preloader patcher (BepInEx\patchers\pathologic2-stutter-reduction): it changes the game files
    /// before the game loads them. The sound settings are bound here too so that the config file always lists them.
    /// </summary>
    [BepInPlugin(Settings.Guid, "Pathologic 2 Stutter Reduction", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Version = "1.1.0";

        private void Awake()
        {
            ConfigEntry<bool> sounds = Settings.BindSoundsInMemory(Config);
            ConfigEntry<float> maxSeconds = Settings.BindMaxSeconds(Config);
            ConfigEntry<bool> longSounds = Settings.BindLongSoundsInMemory(Config);
            ConfigEntry<bool> preload = Settings.BindPreload(Config);
            CityPreloader.Textures = CityPreloader.BindTextures(Config);
            CityPreloader.Sounds = CityPreloader.BindSounds(Config);
            CityPreloader.Shaders = CityPreloader.BindShaders(Config);
            CityPreloader.NpcTextures = CityPreloader.BindNpcTextures(Config);
            NpcRenderWarmup.Bind(Config);
            PreloadStatus.Show = PreloadStatus.Bind(Config);
            FlockCache.Enabled = Settings.BindFlockCache(Config);
            FlockCache.Enabled.SettingChanged += (s, e) => FlockCache.Refresh(Logger);
            FlockCache.Refresh(Logger);
            FlockSpawn.Bind(Config);
            FlockSpawn.Patch(this, Logger);
            UnloadMargin.Bind(Config);
            UnloadMargin.Patch(Logger);
            ScriptPrecompiler.Bind(Config);
            BehaviourPreloader.Bind(Config);
            ColliderBaker.Bind(Config);
            SpreadUnload.Bind(Config);
            SpreadUnload.Patch(this, Logger);
            GradualActivation.Init(Config, this, Logger);
            ActivationProbe.Init(Config, this, Logger);
            MirroredColliders.Init(Config, this, Logger);
            FramePacing.Bind(Config);
            FramePacing.Patch(Logger);
            StaggeredReveal.Init(Config, Logger);
            IndoorCleanup.Init(Config, Logger);
            Logger.LogInfo($"Pathologic 2 Stutter Reduction {Version}: birds' flock controller remembered: {FlockCache.Enabled.Value}; " +
                           $"short sounds in memory: {sounds.Value} (up to {maxSeconds.Value} s), long sounds in memory: {longSounds.Value} " +
                           "(set by the preloader at game start)");
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            bool city = CityPreloader.Textures.Value || CityPreloader.Sounds.Value || CityPreloader.Shaders.Value || CityPreloader.NpcTextures.Value ||
                        ColliderBaker.Enabled.Value;
            if (city)
            {
                CityPreloader.Patch(Logger);
            }
            StartCoroutine(Preload(preload.Value, city));
        }

        /// <summary>In the main menu: first the decompressed sounds, then the behaviour trees, then the city (one after the
        /// other: the sound preload ends with Resources.UnloadUnusedAssets, which would free what the city preload has loaded
        /// but not kept yet; the trees are kept by their templates).</summary>
        private System.Collections.IEnumerator Preload(bool sounds, bool city)
        {
            // Only once the main menu scene is there: the city preload pauses the game's own scene loading, and started
            // during the game's start-up it kept the main menu from ever loading (black screen).
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!UnityEngine.SceneManagement.SceneManager.GetSceneByName(MenuScene).isLoaded)
            {
                if (wait.Elapsed.TotalSeconds > 120)
                {
                    Logger.LogWarning($"Preload: the main menu scene ({MenuScene}) did not appear within 2 minutes; nothing preloaded");
                    yield break;
                }
                yield return null;
            }
            bool precompile = ScriptPrecompiler.Enabled.Value;
            bool behaviours = BehaviourPreloader.Enabled.Value;
            if (!sounds && !city && !precompile && !behaviours) yield break;
            PreloadStatus.Set("starting the preload");
            try
            {
                for (int i = 0; i < 30; i++) yield return null; // let the menu settle
                ScriptPrecompiler.Start(Logger); // a background thread, alongside the rest
                if (sounds) yield return SoundPreloader.Run(Logger);
                if (behaviours) yield return BehaviourPreloader.Run(Logger);
                if (city) yield return CityPreloader.Run(Logger);
                while (ScriptPrecompiler.Running)
                {
                    PreloadStatus.Set("compiling the game's code", ScriptPrecompiler.Done, ScriptPrecompiler.Total);
                    yield return null;
                }
            }
            finally
            {
                PreloadStatus.Finish();
            }
        }

        private void Update()
        {
            StaggeredReveal.Tick();
            FramePacing.Tick();
        }

        private void OnGUI()
        {
            PreloadStatus.Draw();
        }

        private const string MenuScene = "Main";

        /// <summary>
        /// Once, when the game world first loads: how the loaded sounds are actually loaded in this game session (to see in
        /// LogOutput.log that the preloader's change is in effect).
        /// </summary>
        private void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (CityPreloader.Running || scene.path.IndexOf("/Scenes/Pathologic/", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            try
            {
                if (SoundPreloader.Done)
                {
                    SoundPreloader.Pin(); // also the ones that came with the first world scene
                }
                int streamed = 0, inMemory = 0, decompressed = 0, shortStreamed = 0, decompressedBackground = 0;
                foreach (AudioClip c in Resources.FindObjectsOfTypeAll<AudioClip>())
                {
                    switch (c.loadType)
                    {
                        case AudioClipLoadType.Streaming:
                            streamed++;
                            if (c.length <= 60f) shortStreamed++;
                            break;
                        case AudioClipLoadType.CompressedInMemory: inMemory++; break;
                        default:
                            decompressed++;
                            if (c.loadInBackground) decompressedBackground++;
                            break;
                    }
                }
                Logger.LogInfo($"Sounds loaded now: {inMemory} compressed in memory, {streamed} streamed ({shortStreamed} of them up to 60 s), " +
                               $"{decompressed} decompressed on load ({decompressedBackground} of them in the background)");
            }
            catch (Exception e)
            {
                Logger.LogWarning("Counting the loaded sounds failed: " + e.Message);
            }
        }
    }

    /// <summary>
    /// Birds: district scenes have bird landing spot controllers (LandingSpotController) whose flock controller is not set in
    /// the scene. Every time a district scene appears, each of them looks for one with Object.FindObjectOfType, which walks
    /// through every object in memory (3.8 ms per call on average in a recording, 36 calls in 5 minutes of walking, most of it
    /// in the frames where a district appears), and writes a line to Player.log. This remembers the controller found the first
    /// time and gives it to the others; if it is gone (destroyed), it is looked up again. Same result, no search.
    /// </summary>
    internal static class FlockCache
    {
        internal static ConfigEntry<bool> Enabled;

        private static Harmony harmony;
        private static bool patched;
        private static FlockController cached;

        internal static void Refresh(BepInEx.Logging.ManualLogSource log)
        {
            try
            {
                harmony = harmony ?? new Harmony(Settings.Guid + ".flock");
                if (Enabled.Value && !patched)
                {
                    harmony.PatchAll(typeof(FlockPatches));
                    patched = true;
                }
                else if (!Enabled.Value && patched)
                {
                    harmony.UnpatchSelf();
                    patched = false;
                    cached = null;
                }
            }
            catch (Exception e)
            {
                log.LogError("Birds' flock controller cache failed, the game's own search is used: " + e);
            }
        }

        [HarmonyPatch(typeof(LandingSpotController), nameof(LandingSpotController.Start))]
        private static class FlockPatches
        {
            private static void Prefix(LandingSpotController __instance)
            {
                if (__instance._flock != null)
                {
                    return; // set in the scene: the game does not search
                }
                if (cached == null) // also true when the remembered one was destroyed
                {
                    cached = UnityEngine.Object.FindObjectOfType<FlockController>();
                }
                if (cached != null)
                {
                    __instance._flock = cached; // the game's Start then skips its own search and log line
                }
            }
        }
    }
}
