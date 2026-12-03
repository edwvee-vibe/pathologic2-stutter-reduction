using System;
using System.Collections;
using BepInEx.Configuration;
using BepInEx.Logging;
using Engine.Source.Blueprints;
using Engine.Source.Otimizations;
using FlowCanvas;
using HarmonyLib;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Entering a house: the door's blueprint (EnterToIndoor_Blueprint) has a CheckMemoryNode with the context EntryToIndoor,
    /// and the game's memory strategy (NoGCMemoryStrategy: the garbage collector is kept off) answers it with
    /// Resources.UnloadUnusedAssets (~180 ms: Unity marks every loaded object, 265-435 thousand) and a full garbage collection
    /// (~310 ms), two long frames during the door animation, on every entry. Leaving a house does nothing of the kind. This
    /// skips that one context: the clean-ups on loading a save and the game's timer (every 1000 s of play) stay, and so does
    /// everything else the blueprint does. Without it the C# garbage piles up until the next such clean-up: about 140 MB a
    /// minute in test runs at three times the walking speed, roughly a third of that in normal play.
    /// </summary>
    internal static class IndoorCleanup
    {
        internal static ConfigEntry<bool> Skip;

        private static Harmony harmony;
        private static ManualLogSource log;
        private static AccessTools.FieldRef<CheckMemoryNode, ValueInput<MemoryStrategyContextEnum>> contextField;
        private static int skipped;

        internal static void Init(ConfigFile cfg, ManualLogSource logger)
        {
            log = logger;
            Skip = cfg.Bind("Memory", "SkipCleanupOnEnteringHouses", true,
                "Entering a house, the game unloads unused assets and collects the garbage: two long frames (about 0.2 and " +
                "0.3 s) during the door animation, every time. True = skip that clean-up (the ones on loading a save and the " +
                "game's timer every 1000 s of play stay). The C# garbage then piles up until the next of those (in normal " +
                "play roughly 50 MB a minute of walking). False = as in the game.");
            try
            {
                contextField = AccessTools.FieldRefAccess<CheckMemoryNode, ValueInput<MemoryStrategyContextEnum>>("contextInput");
                harmony = new Harmony(Settings.Guid + ".indoorcleanup");
                harmony.Patch(AccessTools.Method(typeof(CheckMemoryNode), "Compute"),
                    prefix: new HarmonyMethod(typeof(IndoorCleanup), nameof(Prefix)));
            }
            catch (Exception e)
            {
                log.LogError("Indoor clean-up: patching failed, the game's clean-up stays: " + e);
                harmony?.UnpatchSelf();
            }
        }

        private static bool Prefix(CheckMemoryNode __instance, FlowOutput output, ref IEnumerator __result)
        {
            if (!Skip.Value) return true;
            try
            {
                if (contextField(__instance).value != MemoryStrategyContextEnum.EntryToIndoor) return true;
            }
            catch (Exception)
            {
                return true;
            }
            skipped++;
            log.LogInfo($"Indoor clean-up skipped (entering a house; {skipped} this session)");
            __result = Continue(output);
            return false;
        }

        // As the original after the clean-up: the blueprint goes on.
        private static IEnumerator Continue(FlowOutput output)
        {
            output.Call();
            yield break;
        }
    }
}
