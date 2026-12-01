using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Houses, landmarks and districts are separate scenes, loaded when the player comes within a distance of them and
    /// unloaded only 5-10 m farther (LoadByDistance, LoadByDistanceFromSegment, LoadByDistanceFromShapeOfRegion,
    /// LoadByDistanceOfRegion). Walking back and forth near that line loads the same scene again, with the same hitch: in
    /// recorded walks a third to two thirds of all scene loads were such repeats, half of them within 92 m of where the
    /// scene had been unloaded. This adds Meters to the unload distance at the moment the game checks it
    /// (IsUnloadCondition), so the distances themselves (and other mods that change them) stay as they are; for districts
    /// it also widens the precomputed unload bounds. The load distance is unchanged. 0 = as in the game.
    /// </summary>
    internal static class UnloadMargin
    {
        internal static ConfigEntry<float> Meters;

        private static readonly Dictionary<Type, AccessTools.FieldRef<object, float>> unloadFields =
            new Dictionary<Type, AccessTools.FieldRef<object, float>>();
        private static Harmony harmony;
        private static readonly Type[] loaders =
        {
            typeof(LoadByDistance), typeof(LoadByDistanceFromSegment), typeof(LoadByDistanceFromShapeOfRegion), typeof(LoadByDistanceOfRegion)
        };

        internal static void Bind(ConfigFile cfg)
        {
            Meters = cfg.Bind("Streaming", "UnloadMargin", 50f, new ConfigDescription(
                "Meters added to the distance at which houses, landmarks and districts are unloaded (the distance at which they " +
                "load stays). The game unloads a scene only 5-10 m beyond where it loads it, so walking back and forth there loads " +
                "it again, with the same hitch. From recorded walks, 50 m keeps loaded a quarter to a third of the houses that would " +
                "be loaded again (fewer districts: they are large, so leaving one takes longer); a there-and-back route with 100 m " +
                "had 60 % fewer repeated loads and 15 % less time spent on loading, with about 30 more scenes loaded at once and " +
                "little extra memory. 0 = as in the game.",
                new AcceptableValueRange<float>(0f, 400f)));
            Meters.SettingChanged += (s, e) => ResetRegionBounds();
        }

        internal static void Patch(ManualLogSource log)
        {
            try
            {
                harmony = harmony ?? new Harmony(Settings.Guid + ".unloadmargin");
                var prefix = new HarmonyMethod(typeof(UnloadMargin), nameof(Prefix));
                var finalizer = new HarmonyMethod(typeof(UnloadMargin), nameof(Finalizer));
                foreach (Type t in loaders)
                {
                    unloadFields[t] = AccessTools.FieldRefAccess<object, float>(AccessTools.Field(t, "unloadDistance"));
                    harmony.Patch(AccessTools.Method(t, "IsUnloadCondition"), prefix: prefix, finalizer: finalizer);
                }
                harmony.Patch(AccessTools.Method(typeof(LoadByDistanceFromShapeOfRegion), "ComputeBounds"),
                    postfix: new HarmonyMethod(typeof(UnloadMargin), nameof(BoundsPostfix)));
            }
            catch (Exception e)
            {
                log.LogError("Unload margin: patching failed, the game's distances are used: " + e);
                harmony?.UnpatchSelf();
            }
        }

        // __state: the margin added for this call (restored by the finalizer, which also runs if the check throws).
        private static void Prefix(object __instance, out float __state)
        {
            __state = Meters.Value;
            if (__state <= 0f) return;
            unloadFields[__instance.GetType()](__instance) += __state;
        }

        private static Exception Finalizer(Exception __exception, object __instance, float __state)
        {
            if (__state > 0f) unloadFields[__instance.GetType()](__instance) -= __state;
            return __exception;
        }

        private static readonly AccessTools.FieldRef<LoadByDistanceFromShapeOfRegion, Bounds> unloadBounds =
            AccessTools.FieldRefAccess<LoadByDistanceFromShapeOfRegion, Bounds>("unloadBounds");
        private static readonly AccessTools.FieldRef<LoadByDistanceFromShapeOfRegion, bool> initialise =
            AccessTools.FieldRefAccess<LoadByDistanceFromShapeOfRegion, bool>("initialise");

        // A district checks its unload bounds (computed once from the unload distance) before the exact distance.
        private static void BoundsPostfix(LoadByDistanceFromShapeOfRegion __instance)
        {
            float m = Meters.Value;
            if (m > 0f) unloadBounds(__instance).Expand(new Vector3(2f * m, 0f, 2f * m));
        }

        private static void ResetRegionBounds()
        {
            try
            {
                foreach (LoadByDistanceFromShapeOfRegion r in UnityEngine.Object.FindObjectsOfType<LoadByDistanceFromShapeOfRegion>(true))
                {
                    initialise(r) = false; // recomputed (with the new margin) at its next Update
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
