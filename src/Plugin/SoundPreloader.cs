using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Profiling;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// 724 short sounds of the game (footsteps, inventory and interface sounds, quest blueprint sounds...) are "decompressed
    /// on load": when the object that uses them loads, Unity decompresses them on the main thread, in that frame, and again
    /// after the game's memory cleanup has unloaded them. This loads them once in the main menu, a little every frame, and
    /// keeps references to them, so they stay decompressed in memory for the whole session (the game's cleanups unload only
    /// what nothing references). Costs about 120-170 MB of memory. Nothing in the game files is changed.
    ///
    /// The list (embedded resource preload.txt, made by build.ps1 from data/streaming-clips.json): resource paths to load
    /// ("R", the sounds of resources.assets or a sound group / blueprint / effect that uses them), and sound names to keep
    /// loaded ("P", also the ones loaded with the game's first scene).
    /// </summary>
    internal static class SoundPreloader
    {
        private const string ResourceName = "preload.txt";
        // Work per frame: about 6 ms at a high frame rate, more when frames are long anyway (a frame rate limiter only waits
        // less then), so the preload takes about as long in seconds at any frame rate.
        private static double FrameBudgetMs => Math.Max(6.0, Math.Min(40.0, Time.unscaledDeltaTime * 1000.0 * 0.6));
        private static readonly List<UnityEngine.Object> held = new List<UnityEngine.Object>();
        private static readonly HashSet<int> heldIds = new HashSet<int>();
        private static HashSet<string> pinNames;
        internal static bool Done;

        internal static IEnumerator Run(ManualLogSource log)
        {
            List<string> paths;
            try
            {
                paths = ReadList(out pinNames);
            }
            catch (Exception e)
            {
                log.LogError("Sound preload: cannot read the list: " + e.Message);
                yield break;
            }
            yield return null; // let the main menu appear first
            var total = Stopwatch.StartNew();
            var frame = Stopwatch.StartNew();
            int loaded = 0, missing = 0;
            PreloadStatus.Set("decompressed sounds", 0, paths.Count);
            foreach (string path in paths)
            {
                PreloadStatus.Progress(loaded + missing);
                UnityEngine.Object o = null;
                try
                {
                    o = Resources.Load(path);
                }
                catch (Exception e)
                {
                    log.LogWarning("Sound preload: " + path + ": " + e.Message);
                }
                if (o != null)
                {
                    if (o is AudioClip) Hold(o); // owners (sound groups, blueprints, effects) are not held: only their sounds
                    loaded++;
                }
                else
                {
                    missing++;
                }
                if (frame.Elapsed.TotalMilliseconds >= FrameBudgetMs)
                {
                    yield return null;
                    frame.Reset();
                    frame.Start();
                }
            }
            int pinned = Pin();
            Done = true;
            double loadSeconds = total.Elapsed.TotalSeconds;
            // The owners and everything they brought (textures, meshes) are not referenced: free them now, in the main menu.
            // The held sounds stay: unloading unused assets keeps what scripts reference.
            PreloadStatus.Set("freeing what the sounds' owners brought");
            yield return Resources.UnloadUnusedAssets();
            // Size of the held sounds as 16-bit PCM (what decompressed sounds take). The process memory measured in the game:
            // +106 MB after loading a save (2026-11-30); a difference of allocated memory here would also count whatever the
            // main menu itself is still loading.
            long pcm = 0;
            foreach (UnityEngine.Object o in held)
            {
                if (o is AudioClip c && c != null) pcm += (long)c.samples * c.channels * 2;
            }
            log.LogInfo($"Sound preload: {loaded} resources loaded ({missing} not found), {pinned} sounds kept decompressed in memory " +
                        $"(about {pcm / 1048576} MB of sound data); {loadSeconds:0.0} s spread over the main menu frames");
        }

        /// <summary>Keeps every loaded sound of the list decompressed and referenced. Returns how many are held.</summary>
        internal static int Pin()
        {
            if (pinNames == null) return 0;
            int count = 0;
            foreach (AudioClip c in Resources.FindObjectsOfTypeAll<AudioClip>())
            {
                if (c == null || c.loadType != AudioClipLoadType.DecompressOnLoad || !pinNames.Contains(c.name)) continue;
                if (c.loadState == AudioDataLoadState.Unloaded) c.LoadAudioData();
                Hold(c);
                count++;
            }
            return count;
        }

        private static void Hold(UnityEngine.Object o)
        {
            if (heldIds.Add(o.GetInstanceID())) held.Add(o);
        }

        private static List<string> ReadList(out HashSet<string> pins)
        {
            Stream res = typeof(SoundPreloader).Assembly.GetManifestResourceStream(ResourceName);
            if (res == null) throw new InvalidDataException("resource " + ResourceName + " is missing (built without build.ps1?)");
            var paths = new List<string>();
            pins = new HashSet<string>(StringComparer.Ordinal);
            using (var r = new StreamReader(res, Encoding.UTF8))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length < 3 || line[1] != '\t') continue;
                    if (line[0] == 'R') paths.Add(line.Substring(2));
                    else if (line[0] == 'P') pins.Add(line.Substring(2));
                }
            }
            return paths;
        }
    }
}
