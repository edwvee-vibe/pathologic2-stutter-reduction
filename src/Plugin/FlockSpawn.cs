using System;
using System.Collections;
using System.Diagnostics;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Birds: a flock (FlockController: pigeons and crows of the districts, quest crows) creates all of its birds in its Start,
    /// in one frame (Object.Instantiate of each bird, up to a few hundred). This makes the flock's Start create only the
    /// first BirdsPerFrame birds and adds the rest the same way (the game's own AddChild) a batch per frame, so a flock of
    /// 100 birds appears within a few frames instead of in one long frame. 0 = as in the game.
    /// </summary>
    internal static class FlockSpawn
    {
        internal static ConfigEntry<int> BirdsPerFrame;
        internal static ConfigEntry<bool> LogFlocks;

        private static Harmony harmony;
        private static MonoBehaviour runner;
        private static ManualLogSource log;
        private static readonly AccessTools.FieldRef<FlockController, int> childAmount =
            AccessTools.FieldRefAccess<FlockController, int>("_childAmount");
        private static readonly AccessTools.FieldRef<FlockController, bool> slowSpawn =
            AccessTools.FieldRefAccess<FlockController, bool>("_slowSpawn");
        private static Action<FlockController, int> addChild;

        internal static void Bind(ConfigFile cfg)
        {
            BirdsPerFrame = cfg.Bind("Birds", "BirdsPerFrame", 16, new ConfigDescription(
                "A flock of birds creates all of its birds in one frame when it appears (crows of a quest, pigeons of a district: " +
                "up to a few hundred objects). With this, it creates this many per frame until it has all of them. 0 = as in the game.",
                new AcceptableValueRange<int>(0, 500)));
            LogFlocks = cfg.Bind("Birds", "LogFlocks", false,
                "Write each flock that appears to LogOutput.log: its birds, the frames it took and the longest time in one frame.");
        }

        internal static void Patch(MonoBehaviour owner, ManualLogSource logger)
        {
            runner = owner;
            log = logger;
            try
            {
                addChild = AccessTools.MethodDelegate<Action<FlockController, int>>(AccessTools.Method(typeof(FlockController), "AddChild"));
                harmony = harmony ?? new Harmony(Settings.Guid + ".flockspawn");
                harmony.Patch(AccessTools.Method(typeof(FlockController), "Start"),
                    prefix: new HarmonyMethod(typeof(FlockSpawn), nameof(StartPrefix)),
                    postfix: new HarmonyMethod(typeof(FlockSpawn), nameof(StartPostfix)));
            }
            catch (Exception e)
            {
                logger.LogError("Birds: spreading the flock spawn failed, the game's own is used: " + e);
            }
        }

        // __state: the number of birds to add later (-1: the game's own Start)
        private static void StartPrefix(FlockController __instance, out int __state)
        {
            __state = -1;
            int batch = BirdsPerFrame.Value;
            if (batch <= 0 || slowSpawn(__instance) || childAmount(__instance) <= batch) return;
            __state = childAmount(__instance);
            slowSpawn(__instance) = true; // the game's Start then adds none
        }

        private static void StartPostfix(FlockController __instance, int __state)
        {
            if (__state < 0) return;
            slowSpawn(__instance) = false;
            runner.StartCoroutine(Spawn(__instance));
        }

        private static IEnumerator Spawn(FlockController flock)
        {
            int frames = 0;
            double maxMs = 0;
            int target = 0;
            while (flock != null)
            {
                target = childAmount(flock);
                int missing = target - flock.childs.Count;
                if (missing <= 0) break;
                var w = Stopwatch.StartNew();
                try
                {
                    addChild(flock, Math.Min(missing, BirdsPerFrame.Value > 0 ? BirdsPerFrame.Value : missing));
                }
                catch (Exception e)
                {
                    log.LogWarning("Birds: adding birds failed: " + e.Message);
                    yield break;
                }
                maxMs = Math.Max(maxMs, w.Elapsed.TotalMilliseconds);
                frames++;
                yield return null;
            }
            if (LogFlocks.Value && flock != null)
            {
                log.LogInfo($"Birds: flock {flock.name} ({flock.gameObject.scene.name}): {flock.childs.Count} birds in {frames} frames, " +
                            $"longest {maxMs:0.0} ms in one frame (frame {Time.frameCount})");
            }
        }
    }
}
