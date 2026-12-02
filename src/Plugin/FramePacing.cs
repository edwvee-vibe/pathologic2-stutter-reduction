using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using Engine.Common.Services;
using Engine.Services.Engine.Assets;
using HarmonyLib;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Time instead of frames. The game's asset queue (AssetLoader.ComputeUpdate: scenes and characters being loaded,
    /// bound and unloaded) does one step per frame and none in a frame that already had something heavy
    /// (OptimizationService.FrameHasSpike). So at 50 fps the world streams in 2.4 times slower than at 120 fps, and things
    /// are seen appearing. This gives the queue as many steps per frame as it would get at ReferenceFps: at 50 fps, 2 to 3
    /// steps per frame. The mod's own per-frame work (StaggeredReveal, SpreadUnload) uses Scale too.
    /// </summary>
    internal static class FramePacing
    {
        internal static ConfigEntry<bool> TimeBasedQueue, TimeBasedUploads;
        internal static ConfigEntry<float> ReferenceFps, GrassPerSecond;
        internal static ConfigEntry<int> GrassMaxPerFrame;

        private static Harmony harmony;
        private static bool inExtra;
        private static float carry;
        internal static int ExtraSteps;

        /// <summary>How many reference frames the last frame was long (at least 1).</summary>
        internal static float Scale => Mathf.Clamp(Time.unscaledDeltaTime * Mathf.Max(30f, ReferenceFps.Value), 1f, 8f);

        internal static void Bind(ConfigFile cfg)
        {
            TimeBasedQueue = cfg.Bind("LowFpsCompensation", "LoadingQueue", true,
                "The game's loading queue (scenes and characters) does one step per frame, so at a low frame rate the world " +
                "appears more slowly, in front of the player. With this the queue gets as many steps per second as at " +
                "ReferenceFps (more steps per frame when frames are long). false = as in the game. Takes effect at the next game start.");
            TimeBasedUploads = cfg.Bind("LowFpsCompensation", "TextureUploads", false,
                "Unity sends loaded textures and meshes to the graphics card a few milliseconds per frame (asyncUploadTimeSlice), " +
                "so at a low frame rate textures stay blurry for longer. With this the time per frame grows with the frame " +
                "time (the same per second as at ReferenceFps). Off by default: at 50 fps it made no difference to the textures " +
                "waiting to load. false = as in the game.");
            ReferenceFps = cfg.Bind("LowFpsCompensation", "ReferenceFps", 120f, new ConfigDescription(
                "The frame rate whose pace is kept at lower frame rates: by the settings above, and by the per-frame amounts of " +
                "[Characters] PartsPerFrame and [Streaming] UnloadFrames, which are counted in frames at this rate. At or above " +
                "it, everything works per frame as in the game.",
                new AcceptableValueRange<float>(30f, 240f)));
            GrassPerSecond = cfg.Bind("Grass", "PiecesPerSecond", 120f, new ConfigDescription(
                "The game creates at most one new piece of grass per frame for all grass layers together (TerrainDetailLayer; " +
                "pieces within 3 m always), so the grass around the player grows in visibly when running, the more so at a low " +
                "frame rate or a long grass distance. With this it may create this many per second (more per frame when needed, " +
                "never fewer than the game's one). 120 = the game's pace at 120 fps, at any frame rate; at 140 fps it changes " +
                "nothing, raise it to have grass appear faster there too. 0 = as in the game.",
                new AcceptableValueRange<float>(0f, 2000f)));
            GrassMaxPerFrame = cfg.Bind("Grass", "MaxPiecesPerFrame", 8, new ConfigDescription(
                "Upper limit of new grass pieces in one frame with PiecesPerSecond, so that a long frame or a high rate does not " +
                "create a hitch of its own.",
                new AcceptableValueRange<int>(1, 64)));
        }

        private static int baseSlice = -1;
        private static float grassCarry;
        private static readonly AccessTools.FieldRef<int> grassFrame = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(TerrainDetailLayer), "frame"));
        private static readonly AccessTools.FieldRef<int> grassCreated =
            AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(TerrainDetailLayer), "chunksCreatedThisFrame"));

        /// <summary>Every frame, from the plugin's Update (before the cameras render, where grass pieces are created).</summary>
        internal static void Tick()
        {
            float grassRate = GrassPerSecond.Value;
            if (grassRate > 0f)
            {
                // The game resets its counter when the frame number changes and allows one new piece while it is below 1;
                // starting it at -extra in this frame allows 1 + extra. The pieces owed this frame carry fractions over
                // (120 per second at 50 fps: 2, 2, 3, ...), never fewer than the game's one.
                int max = Math.Max(1, GrassMaxPerFrame.Value);
                grassCarry = Mathf.Min(grassCarry + grassRate * Time.unscaledDeltaTime, max + 1f);
                int allowed = (int)grassCarry;
                grassCarry -= allowed;
                int extra = Mathf.Clamp(allowed, 1, max) - 1;
                try
                {
                    grassFrame() = Time.frameCount;
                    grassCreated() = -extra;
                }
                catch (Exception)
                {
                }
            }
            if (!TimeBasedUploads.Value) return;
            if (baseSlice < 0) baseSlice = Mathf.Max(1, QualitySettings.asyncUploadTimeSlice);
            int slice = Mathf.Clamp(Mathf.RoundToInt(baseSlice * Scale), baseSlice, 33);
            if (QualitySettings.asyncUploadTimeSlice != slice) QualitySettings.asyncUploadTimeSlice = slice;
        }

        internal static void Patch(ManualLogSource log)
        {
            if (!TimeBasedQueue.Value) return;
            try
            {
                harmony = new Harmony(Settings.Guid + ".framepacing");
                harmony.Patch(AccessTools.Method(typeof(AssetLoader), nameof(AssetLoader.ComputeUpdate)),
                    postfix: new HarmonyMethod(typeof(FramePacing), nameof(Postfix)));
            }
            catch (Exception e)
            {
                log.LogError("Time-based loading queue: patching failed, the game's own pace is used: " + e);
            }
        }

        private static void Postfix(AssetLoader __instance)
        {
            if (inExtra) return;
            // Steps owed this frame beyond the game's one, carrying fractions over (2.4 at 50 fps: 1, 2, 1, 2, ...).
            carry += Scale - 1f;
            int extra = Mathf.Min((int)carry, 7);
            if (extra <= 0) return;
            carry -= extra;
            inExtra = true;
            try
            {
                for (int i = 0; i < extra; i++)
                {
                    ServiceCache.OptimizationService.FrameHasSpike = false;
                    __instance.ComputeUpdate();
                    ExtraSteps++;
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                inExtra = false;
            }
        }
    }
}
