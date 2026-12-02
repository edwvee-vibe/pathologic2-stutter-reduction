using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// When the game unloads a district (SceneAsset.Update → SceneManager.UnloadSceneAsync, the result is not waited for),
    /// Unity destroys all of its objects (about 2,500 for a district) in one frame: 4-6 ms more in that frame. This destroys
    /// the objects of large city scenes ourselves first, over UnloadFrames frames (big root objects are split into their
    /// children), and calls the real unload when the scene is nearly empty. The same objects are destroyed (OnDisable,
    /// OnDestroy run as in an unload); the scene just goes over a few frames. The game has already unbound its entities from
    /// the scene by then and never touches it again.
    /// </summary>
    internal static class SpreadUnload
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> Frames;
        internal static ConfigEntry<bool> LogScenes;

        private const int MinObjects = 500;
        private static Harmony harmony;
        private static MonoBehaviour runner;
        private static ManualLogSource log;
        private static bool bypass;
        private static readonly HashSet<int> inProgress = new HashSet<int>();

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("Streaming", "SpreadUnload", true,
                "When the game unloads a district, Unity destroys all of its objects (about 2,500) in one frame: a hitch of " +
                "4-6 ms more. With this, the objects of large city scenes are destroyed over UnloadFrames frames before the scene " +
                "is unloaded. false = as in the game.");
            Frames = cfg.Bind("Streaming", "UnloadFrames", 100, new ConfigDescription(
                "Over how many frames an unloading scene is taken apart when SpreadUnload is on (a district of 2,000 objects: " +
                "20 per frame at 100). Frames at [LowFpsCompensation] ReferenceFps: 100 is about 0.8 s at 120 fps and below. The scene " +
                "stays loaded (and visible) that much longer.",
                new AcceptableValueRange<int>(2, 1000)));
            LogScenes = cfg.Bind("Streaming", "LogSpreadUnloads", false,
                "Write each scene unloaded this way to LogOutput.log: its objects and the frames it took.");
        }

        internal static void Patch(MonoBehaviour owner, ManualLogSource logger)
        {
            runner = owner;
            log = logger;
            try
            {
                harmony = harmony ?? new Harmony(Settings.Guid + ".spreadunload");
                harmony.Patch(AccessTools.Method(typeof(SceneManager), nameof(SceneManager.UnloadSceneAsync), new[] { typeof(Scene) }),
                    prefix: new HarmonyMethod(typeof(SpreadUnload), nameof(Prefix)));
            }
            catch (Exception e)
            {
                logger.LogError("Spread unload: patching failed, the game's own unloading is used: " + e);
            }
        }

        private static bool Prefix(Scene scene, ref AsyncOperation __result)
        {
            if (bypass || !Enabled.Value || CityPreloader.Running || !scene.IsValid() || !scene.isLoaded) return true;
            if (scene.path.IndexOf("/Scenes/Pathologic/", StringComparison.OrdinalIgnoreCase) < 0) return true;
            if (inProgress.Contains(scene.handle)) return false; // already being taken apart; the real unload follows
            List<Unit> units;
            int objects, perFrame;
            try
            {
                units = Split(scene, Math.Max(2, Frames.Value), out objects, out perFrame);
            }
            catch (Exception)
            {
                return true;
            }
            if (objects < MinObjects) return true;
            inProgress.Add(scene.handle);
            runner.StartCoroutine(TakeApart(scene, units, objects, perFrame));
            __result = null; // the game does not use it
            return false;
        }

        private struct Unit
        {
            public GameObject Object;
            public int Cost; // objects destroyed with it (its subtree; 1 for a parent whose children are separate units)
        }

        /// <summary>Pieces of the scene to destroy, each at most about perFrame objects (or a single object); children of a
        /// split object come before it. (Transform.hierarchyCount is the size of the whole root hierarchy, not of a subtree,
        /// so subtree sizes are counted here.)</summary>
        private static List<Unit> Split(Scene scene, int frames, out int total, out int perFrame)
        {
            var units = new List<Unit>();
            var size = new Dictionary<Transform, int>();
            GameObject[] roots = scene.GetRootGameObjects();
            total = 0;
            foreach (GameObject root in roots) total += Count(root.transform, size);
            perFrame = Math.Max(1, (total + frames - 1) / frames);
            foreach (GameObject root in roots) AddUnits(root.transform, size, perFrame, units);
            return units;
        }

        private static int Count(Transform t, Dictionary<Transform, int> size)
        {
            int n = 1;
            for (int i = 0; i < t.childCount; i++) n += Count(t.GetChild(i), size);
            size[t] = n;
            return n;
        }

        private static void AddUnits(Transform t, Dictionary<Transform, int> size, int perFrame, List<Unit> units)
        {
            int n = size[t];
            if (n <= perFrame || t.childCount == 0)
            {
                units.Add(new Unit { Object = t.gameObject, Cost = n });
                return;
            }
            for (int i = 0; i < t.childCount; i++) AddUnits(t.GetChild(i), size, perFrame, units);
            units.Add(new Unit { Object = t.gameObject, Cost = 1 });
        }

        private static IEnumerator TakeApart(Scene scene, List<Unit> units, int objects, int perFrame)
        {
            int frames = 0, index = 0;
            while (index < units.Count)
            {
                if (!scene.IsValid() || !scene.isLoaded) break;
                int budget = Math.Max(1, Mathf.RoundToInt(perFrame * FramePacing.Scale)); // UnloadFrames are reference frames
                bool first = true;
                while (index < units.Count && budget > 0)
                {
                    Unit u = units[index++];
                    GameObject go = u.Object;
                    if (go == null) continue;
                    int n = u.Cost;
                    if (n > budget && !first) { index--; break; } // next frame (a piece bigger than the budget goes alone)
                    first = false;
                    budget -= n;
                    try
                    {
                        UnityEngine.Object.Destroy(go);
                    }
                    catch (Exception)
                    {
                    }
                }
                frames++;
                yield return null; // the destroyed objects go at the end of this frame
            }
            inProgress.Remove(scene.handle);
            if (scene.IsValid() && scene.isLoaded)
            {
                bypass = true;
                try
                {
                    SceneManager.UnloadSceneAsync(scene);
                }
                catch (Exception e)
                {
                    log.LogWarning("Spread unload: unloading " + scene.name + " failed: " + e.Message);
                }
                finally
                {
                    bypass = false;
                }
            }
            if (LogScenes.Value)
            {
                log.LogInfo($"Spread unload: {scene.name}: {objects} objects over {frames} frames (frame {Time.frameCount})");
            }
        }
    }
}
