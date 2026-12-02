using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using Engine.Source.Commons;
using Engine.Source.Components;
using HarmonyLib;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The first time an instance of a character's skinned mesh is drawn costs a lot on the main thread, and a quest scene
    /// can switch a dozen characters (hundreds of skinned parts) on at once: the children of the Doghead game on the Bridge,
    /// ~580 parts, made 2-4 frames of 15-21 ms the moment they came into view. When the game switches a dynamic model on
    /// (DynamicModelComponent.UpdateEnabled → SetActive(true)), this switches its skinned mesh renderers off and back on,
    /// PartsPerFrame per frame over all characters waiting, each with updateWhenOffscreen for 2 frames so that Unity prepares
    /// the instance then and not when it first comes into view. Not the player.
    /// </summary>
    internal static class StaggeredReveal
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> PartsPerFrame;
        internal static ConfigEntry<bool> LogReveals;
        internal static ConfigEntry<bool> PrepareOffscreen;

        private static Harmony harmony;
        private static ManualLogSource log;
        private static readonly Dictionary<int, bool> wasActive = new Dictionary<int, bool>();
        private static readonly Queue<SkinnedMeshRenderer> queue = new Queue<SkinnedMeshRenderer>();
        private static readonly List<SkinnedMeshRenderer> buffer = new List<SkinnedMeshRenderer>();
        private static readonly Queue<KeyValuePair<SkinnedMeshRenderer, int>> restore = new Queue<KeyValuePair<SkinnedMeshRenderer, int>>();
        private static int queuedTotal, characters, maxQueue;

        internal static void Init(ConfigFile cfg, ManualLogSource logger)
        {
            log = logger;
            Enabled = cfg.Bind("Characters", "StaggeredReveal", true,
                "When the game switches characters on, prepare their skinned parts PartsPerFrame per frame instead of all at " +
                "once (a group of a dozen characters: about 12 frames at 50). false = as in the game. Takes effect at the next " +
                "game start.");
            PartsPerFrame = cfg.Bind("Characters", "PartsPerFrame", 50, new ConfigDescription(
                "Skinned parts switched on per frame (over all characters waiting), counted in frames at [LowFpsCompensation] " +
                "ReferenceFps: when frames are longer, proportionally more per frame.", new AcceptableValueRange<int>(1, 1000)));
            LogReveals = cfg.Bind("Characters", "LogReveals", false, "Write a line to LogOutput.log once a second while parts wait.");
            PrepareOffscreen = cfg.Bind("Characters", "PrepareOffscreen", true,
                "When a part is switched on, set its updateWhenOffscreen for 2 frames, so that Unity prepares it then and not " +
                "the first time it comes into view.");
            if (!Enabled.Value) return;
            try
            {
                harmony = new Harmony(Settings.Guid + ".staggeredreveal");
                harmony.Patch(AccessTools.Method(typeof(DynamicModelComponent), "UpdateEnabled"),
                    postfix: new HarmonyMethod(typeof(StaggeredReveal), nameof(Postfix)));
            }
            catch (Exception e)
            {
                logger.LogError("Staggered reveal: patching failed: " + e);
            }
        }

        private static void Postfix(DynamicModelComponent __instance)
        {
            try
            {
                if (!(__instance.Owner is IEntityView view) || !view.IsAttached) return;
                if (__instance.Owner is Entity e && e.IsPlayer) return;
                GameObject go = view.GameObject;
                if (go == null) return;
                int id = go.GetInstanceID();
                bool active = go.activeSelf;
                wasActive.TryGetValue(id, out bool before);
                wasActive[id] = active;
                if (!active || before) return; // only "switched on now"
                buffer.Clear();
                go.GetComponentsInChildren(false, buffer);
                int n = 0;
                foreach (SkinnedMeshRenderer r in buffer)
                {
                    if (r == null || !r.enabled) continue;
                    r.enabled = false;
                    queue.Enqueue(r);
                    n++;
                }
                if (n > 0)
                {
                    characters++;
                    queuedTotal += n;
                    maxQueue = Math.Max(maxQueue, queue.Count);
                }
            }
            catch (Exception)
            {
            }
        }

        private static float nextLog;

        /// <summary>Every frame, from the plugin's Update.</summary>
        internal static void Tick()
        {
            int frame = Time.frameCount;
            while (restore.Count > 0 && restore.Peek().Value <= frame)
            {
                SkinnedMeshRenderer done = restore.Dequeue().Key;
                if (done != null) done.updateWhenOffscreen = false;
            }
            if (queue.Count == 0) return;
            int budget = Math.Max(1, Mathf.RoundToInt(PartsPerFrame.Value * FramePacing.Scale)); // per reference frame
            while (budget > 0 && queue.Count > 0)
            {
                SkinnedMeshRenderer r = queue.Dequeue();
                if (r == null) continue;
                r.enabled = true;
                if (PrepareOffscreen.Value && !r.updateWhenOffscreen)
                {
                    r.updateWhenOffscreen = true;
                    restore.Enqueue(new KeyValuePair<SkinnedMeshRenderer, int>(r, frame + 2));
                }
                budget--;
            }
            if (LogReveals.Value && Time.unscaledTime >= nextLog)
            {
                nextLog = Time.unscaledTime + 1f;
                log.LogInfo($"Staggered reveal: {queue.Count} parts waiting (max {maxQueue}); {queuedTotal} parts of {characters} characters so far (frame {Time.frameCount})");
            }
        }
    }
}
