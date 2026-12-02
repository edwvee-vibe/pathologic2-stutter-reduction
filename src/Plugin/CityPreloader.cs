using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using AssetDatabases;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The first minutes of a session hitch more: textures, sounds and shaders the session has not used yet arrive with
    /// every new district (about 1.7 GB of new textures in the first 4 minutes of a walk, almost none later). This loads
    /// them all up front, in the main menu, and keeps references so they stay in memory for the whole session (the game's
    /// memory cleanups unload only what nothing references). When the game later loads a district, Unity finds its textures
    /// and sounds already loaded.
    ///
    /// How: every city scene of the build (districts, their add-ons, house outsides, rocks, sound scenes; not interiors) is
    /// loaded additively, one after another at high priority. In the scene's sceneLoaded callback, before any of its scripts
    /// get Start or Update, all its root objects are deactivated, then the scene is unloaded. The game's scene controller does
    /// not see these scenes (it would otherwise keep them in its list of loaded scenes), and the game's own scene loading
    /// waits until the preload is over. What the scene brought stays in memory until the end: textures and sounds are kept,
    /// the rest (meshes, materials) is freed with Resources.UnloadUnusedAssets.
    ///
    /// Textures: streamed mipmaps are switched off while this is on (QualitySettings.streamingMipmapsActive, also after the
    /// game applies its graphics settings), so textures are loaded and kept at full resolution instead of only the mip
    /// levels the camera needed so far.
    /// </summary>
    internal static class CityPreloader
    {
        internal static ConfigEntry<bool> Textures, Sounds, Shaders, NpcTextures;
        internal static bool Running;

        // Scene loads in flight: 4 at about 120 fps, more when frames are long (Unity finishes loaded scenes a part per frame),
        // so the preload takes about as long in seconds at any frame rate.
        private static int InFlight => Mathf.Clamp(Mathf.RoundToInt(4f * Time.unscaledDeltaTime / 0.0083f), 4, 24);
        private static readonly HashSet<string> ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<UnityEngine.Object> held = new List<UnityEngine.Object>();
        private static readonly HashSet<int> heldIds = new HashSet<int>();
        private static int errors, scenesDone;
        private static readonly List<AsyncOperation> unloads = new List<AsyncOperation>();
        private static Harmony harmony;

        internal static ConfigEntry<bool> BindTextures(ConfigFile cfg)
        {
            return cfg.Bind("City", "PreloadCityTextures", false,
                "Load every texture of the city (all outdoor scenes, not interiors) in the main menu and keep it in memory at full " +
                "resolution for the whole session; streamed mipmaps are switched off while this is on. The first minutes of a " +
                "session hitch more because every new district brings textures the session has not used yet. Needs several GB of " +
                "video and system memory. Off by default: in test walks it made no measurable difference (the render hitches of the " +
                "first minutes came from a hardware monitor polling the graphics card). Takes effect at the next game start.");
        }

        internal static ConfigEntry<bool> BindShaders(ConfigFile cfg)
        {
            return cfg.Bind("City", "WarmUpShaders", true,
                "While the city scenes are loaded in the main menu, prepare every variant of their shaders for the graphics card " +
                "(Shader.WarmupAllShaders) and keep the shaders loaded for the whole session. Unity does this work again in every " +
                "session the first time a shader variant is drawn, which the graphics driver's shader cache does not cover; in a " +
                "walk the render hitches of the first minutes came with the first appearances of new shader variants. The city " +
                "scenes are loaded for this even if PreloadCityTextures and PreloadAllSounds are off. Takes effect at the next game start.");
        }

        internal static ConfigEntry<bool> BindNpcTextures(ConfigFile cfg)
        {
            return cfg.Bind("City", "PreloadNpcTextures", false,
                "Load the street NPCs (city people, children, soldiers, animals, the plague cloud: about 200 prefabs of the game's " +
                "resources, listed when the mod was built) in the main menu, keep their textures for the whole session and ask for " +
                "them at full resolution, then let the prefabs go. Their shaders are warmed up too when WarmUpShaders is on. In " +
                "walks, some render hitches came right after new people appeared. About 1 GB of video memory. Off by default: it " +
                "made no difference to hitches in test walks, and the textures it keeps count against the game's texture streaming " +
                "budget (3200 MB), so the Town's textures get blurrier when the budget is full. Takes effect at the next game start.");
        }

        internal static ConfigEntry<bool> BindSounds(ConfigFile cfg)
        {
            return cfg.Bind("City", "PreloadAllSounds", true,
                "Load every sound of the game (resources and all city scenes) in the main menu and keep it in memory for the " +
                "whole session. Sounds still streamed from disk (see [Sounds]) are only referenced. Takes effect at the next game start.");
        }

        internal static void Patch(ManualLogSource log)
        {
            try
            {
                harmony = harmony ?? new Harmony(Settings.Guid + ".city");
                harmony.Patch(AccessTools.Method(typeof(SceneController), "OnSceneLoaded"),
                    prefix: new HarmonyMethod(typeof(CityPreloader), nameof(SceneControllerPrefix)));
                if (Textures.Value)
                {
                    harmony.Patch(AccessTools.Method(typeof(GraphicsSettingsApplier), "ApplyQualitySettings"),
                        postfix: new HarmonyMethod(typeof(CityPreloader), nameof(QualityPostfix)));
                }
            }
            catch (Exception e)
            {
                log.LogError("City preload: patching failed: " + e);
                throw;
            }
        }

        // The game's scene controller keeps every loaded scene in a list until one of its own requests asks for it; ours
        // must not get there.
        private static bool SceneControllerPrefix(Scene scene)
        {
            return !ours.Contains(scene.path);
        }

        private static void QualityPostfix()
        {
            if (Textures.Value) QualitySettings.streamingMipmapsActive = false;
        }

        internal static IEnumerator Run(ManualLogSource log)
        {
            bool colliders = ColliderBaker.Enabled.Value;
            if (!Textures.Value && !Sounds.Value && !Shaders.Value && !NpcTextures.Value && !colliders) yield break;
            bool scenes = Textures.Value || Sounds.Value || Shaders.Value || colliders;
            List<string> paths = scenes ? CityScenes() : new List<string>();
            Running = true;
            var total = Stopwatch.StartNew();
            ThreadPriority priority = Application.backgroundLoadingPriority;
            bool controllerWasDisabled = SceneController.Disabled;
            long memBefore = Profiler.GetTotalAllocatedMemoryLong();
            ulong texBefore = Texture.currentTextureMemory;
            int objectsBefore = UnityEngine.Object.FindObjectsOfType<GameObject>(true).Length;
            Application.logMessageReceived += OnLog;
            SceneManager.sceneLoaded += OnSceneLoaded;
            int resourcesSounds = 0;
            try
            {
                SceneController.Disabled = true; // the game's own scene loads wait (it checks CanLoad)
                Application.backgroundLoadingPriority = ThreadPriority.High;
                if (Textures.Value) QualitySettings.streamingMipmapsActive = false;
                log.LogInfo($"City preload: {paths.Count} city scenes, textures {Textures.Value}, sounds {Sounds.Value}, shaders {Shaders.Value}...");

                if (Sounds.Value)
                {
                    PreloadStatus.Set("sounds of the game's resources");
                    yield return null; // show it before the load blocks the frame
                    UnityEngine.Object[] clips = null;
                    try
                    {
                        clips = Resources.LoadAll("", typeof(AudioClip));
                    }
                    catch (Exception e)
                    {
                        log.LogWarning("City preload: loading the sounds of the resources failed: " + e.Message);
                    }
                    resourcesSounds = clips?.Length ?? 0;
                }

                var kept = new List<string>();
                if (Textures.Value) kept.Add("textures");
                if (Sounds.Value) kept.Add("sounds");
                if (Shaders.Value) kept.Add("shaders");
                if (paths.Count > 0) PreloadStatus.Set($"city scenes ({string.Join(", ", kept.ToArray())})", 0, paths.Count);
                var pending = new Queue<string>(paths);
                var loads = new List<AsyncOperation>();
                while (pending.Count > 0 || loads.Count > 0)
                {
                    PreloadStatus.Progress(scenesDone);
                    loads.RemoveAll(op => op == null || op.isDone);
                    while (pending.Count > 0 && loads.Count < InFlight)
                    {
                        string path = pending.Dequeue();
                        ours.Add(path);
                        AsyncOperation op = null;
                        try
                        {
                            op = SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);
                        }
                        catch (Exception e)
                        {
                            log.LogWarning("City preload: " + path + ": " + e.Message);
                        }
                        if (op != null) loads.Add(op);
                    }
                    yield return null;
                }
                PreloadStatus.Progress(scenesDone);
                while (unloads.Exists(op => op != null && !op.isDone)) yield return null;
                unloads.Clear();
            }
            finally
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                Application.backgroundLoadingPriority = priority;
                SceneController.Disabled = controllerWasDisabled;
                Running = false;
            }
            double loadSeconds = total.Elapsed.TotalSeconds;
            if (colliders) yield return ColliderBaker.Run(log);

            // Street NPCs, before the shader warm-up so that their shaders are warmed up too.
            int npcPrefabs = 0, npcMissing = 0, npcTextures = 0;
            var npcRequested = new List<Texture2D>();
            double npcSeconds = 0;
            if (NpcTextures.Value)
            {
                PreloadStatus.Set("street NPCs");
                yield return null; // show it before the loads block the frame
                var npcWatch = Stopwatch.StartNew();
                var before = new HashSet<int>();
                foreach (Texture t in Resources.FindObjectsOfTypeAll<Texture>()) before.Add(t.GetInstanceID());
                var found = new List<Texture>();
                var loadedPrefabs = new List<GameObject>();
                foreach (string path in NpcPaths(log))
                {
                    GameObject prefab = null;
                    try
                    {
                        prefab = Resources.Load<GameObject>(path);
                    }
                    catch (Exception e)
                    {
                        log.LogWarning("City preload: NPC " + path + ": " + e.Message);
                    }
                    if (prefab == null)
                    {
                        npcMissing++;
                        continue;
                    }
                    npcPrefabs++;
                    loadedPrefabs.Add(prefab);
                    // The textures of their materials (also the ones already in memory, e.g. shared with the city scenes).
                    foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true))
                    {
                        foreach (Material m in r.sharedMaterials)
                        {
                            if (m == null) continue;
                            foreach (int id in m.GetTexturePropertyNameIDs())
                            {
                                Texture t = m.GetTexture(id);
                                if (t != null) found.Add(t);
                            }
                        }
                    }
                }
                // And whatever else the prefabs brought (textures referenced by their scripts: appearance variants...).
                foreach (Texture t in Resources.FindObjectsOfTypeAll<Texture>())
                {
                    if (!before.Contains(t.GetInstanceID())) found.Add(t);
                }
                foreach (Texture t in found)
                {
                    if (t == null || t is RenderTexture || (t.hideFlags & HideFlags.DontSave) != 0 || !Hold(t)) continue;
                    npcTextures++;
                    if (t is Texture2D t2 && t2.streamingMipmaps)
                    {
                        t2.requestedMipmapLevel = 0; // full resolution, kept while requested
                        npcRequested.Add(t2);
                    }
                }
                npcSeconds = npcWatch.Elapsed.TotalSeconds;
                if (NpcRenderWarmup.Enabled.Value)
                {
                    PreloadStatus.Set("drawing the street NPCs once");
                    yield return null;
                    string report;
                    try
                    {
                        report = NpcRenderWarmup.Run(loadedPrefabs, Hold);
                    }
                    catch (Exception e)
                    {
                        report = "failed: " + e.Message;
                    }
                    log.LogInfo("City preload: street NPCs: " + report);
                }
            }

            // Keep what was asked for; everything else the scenes brought (meshes, materials...) is freed below.
            int textures = 0, sounds = 0, streamed = 0, shaders = 0;
            double warmMs = 0;
            if (Shaders.Value)
            {
                // Kept so that the prepared variants are not freed with the shader by a memory cleanup.
                foreach (Shader sh in Resources.FindObjectsOfTypeAll<Shader>())
                {
                    if (sh != null && Hold(sh)) shaders++;
                }
                PreloadStatus.Set("warming up shaders");
                yield return null; // show it before the warm-up blocks the frame (about a second)
                var warm = Stopwatch.StartNew();
                try
                {
                    Shader.WarmupAllShaders();
                }
                catch (Exception e)
                {
                    log.LogWarning("City preload: warming up the shaders failed: " + e.Message);
                }
                warmMs = warm.Elapsed.TotalMilliseconds;
            }
            if (Textures.Value)
            {
                foreach (Texture t in Resources.FindObjectsOfTypeAll<Texture>())
                {
                    if (t == null || t is RenderTexture || (t.hideFlags & HideFlags.DontSave) != 0) continue;
                    if (Hold(t)) textures++;
                }
            }
            if (Sounds.Value)
            {
                foreach (AudioClip c in Resources.FindObjectsOfTypeAll<AudioClip>())
                {
                    if (c == null) continue;
                    if (c.loadType == AudioClipLoadType.Streaming) streamed++;
                    else if (c.loadState == AudioDataLoadState.Unloaded) c.LoadAudioData();
                    if (Hold(c)) sounds++;
                }
            }
            PreloadStatus.Set("freeing what the city scenes brought");
            yield return Resources.UnloadUnusedAssets();
            if (npcRequested.Count > 0)
            {
                // Let the texture streaming load the requested full mip levels (in the background), up to 10 s.
                var wait = Stopwatch.StartNew();
                PreloadStatus.Set("street NPC textures at full resolution", 0, npcRequested.Count);
                while (wait.Elapsed.TotalSeconds < 10)
                {
                    int ready = npcRequested.FindAll(t => t == null || t.loadedMipmapLevel == 0).Count;
                    PreloadStatus.Progress(ready);
                    if (ready == npcRequested.Count) break;
                    yield return null;
                }
                int full = npcRequested.FindAll(t => t != null && t.loadedMipmapLevel == 0).Count;
                log.LogInfo($"City preload: street NPCs: {npcPrefabs} prefabs loaded ({npcMissing} not found) in {npcSeconds:0.0} s, " +
                            $"{npcTextures} textures kept, {full} of {npcRequested.Count} streamed ones at full resolution after " +
                            $"{wait.Elapsed.TotalSeconds:0.0} s; texture memory now {Texture.currentTextureMemory / 1048576} MB " +
                            $"(streaming budget {QualitySettings.streamingMipmapsMemoryBudget:0} MB)");
            }
            else if (NpcTextures.Value)
            {
                log.LogInfo($"City preload: street NPCs: {npcPrefabs} prefabs loaded ({npcMissing} not found) in {npcSeconds:0.0} s, " +
                            $"{npcTextures} textures kept");
            }
            Application.logMessageReceived -= OnLog;
            ours.Clear();
            int objectsLeft = UnityEngine.Object.FindObjectsOfType<GameObject>(true).Length - objectsBefore;
            long memAfter = Profiler.GetTotalAllocatedMemoryLong();
            log.LogInfo($"City preload: {scenesDone} of {paths.Count} scenes loaded and unloaded in {loadSeconds:0.0} s; kept " +
                        $"{textures} textures (texture memory {texBefore / 1048576} -> {Texture.currentTextureMemory / 1048576} MB) and {sounds} sounds ({resourcesSounds} loaded from the " +
                        $"resources, {streamed} still streamed from disk), {shaders} shaders kept" + (Shaders.Value ? $" and warmed up in {warmMs:0} ms" : "") + $"; Unity memory {memBefore / 1048576} -> {memAfter / 1048576} MB; " +
                        $"{errors} errors or exceptions logged by the scenes meanwhile; {objectsLeft} game objects more than before");
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!ours.Contains(scene.path)) return;
            try
            {
                if (ColliderBaker.Enabled.Value) ColliderBaker.Collect(scene);
                // Before Start/Update of anything in it: switch it all off, then unload.
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    root.SetActive(false);
                }
            }
            catch (Exception)
            {
                errors++;
            }
            scenesDone++;
            AsyncOperation op = SceneManager.UnloadSceneAsync(scene);
            if (op != null) unloads.Add(op);
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++;
        }

        private static bool Hold(UnityEngine.Object o)
        {
            if (!heldIds.Add(o.GetInstanceID())) return false;
            held.Add(o);
            return true;
        }

        /// <summary>The street NPC prefabs listed in the embedded preload.txt ("N" lines, made by build.ps1).</summary>
        private static List<string> NpcPaths(ManualLogSource log)
        {
            var list = new List<string>();
            try
            {
                using (System.IO.Stream res = typeof(CityPreloader).Assembly.GetManifestResourceStream("preload.txt"))
                using (var r = new System.IO.StreamReader(res, System.Text.Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        if (line.Length > 2 && line[0] == 'N' && line[1] == '\t') list.Add(line.Substring(2));
                    }
                }
            }
            catch (Exception e)
            {
                log.LogError("City preload: cannot read the NPC list: " + e.Message);
            }
            return list;
        }

        /// <summary>The outdoor scenes of the city and the steppe in the build (not interiors, not the game's own scenes).</summary>
        private static List<string> CityScenes()
        {
            var list = new List<string>();
            int n = SceneManager.sceneCountInBuildSettings;
            for (int i = 0; i < n; i++)
            {
                string path = SceneUtility.GetScenePathByBuildIndex(i);
                if (string.IsNullOrEmpty(path)) continue;
                if (path.IndexOf("/Scenes/Pathologic/", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string name = System.IO.Path.GetFileNameWithoutExtension(path);
                if (path.IndexOf("/Indoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Indoor", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                list.Add(path);
            }
            return list;
        }
    }
}
