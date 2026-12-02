using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// A MeshCollider needs its mesh prepared ("cooked") for the physics engine; the game files carry that data for most
    /// of them. While the city preload has each city scene loaded, this notes the mesh, convexity and cooking options of
    /// every mesh collider; afterwards it bakes them on background threads (Physics.BakeMesh, which keeps the result with
    /// the mesh, so a collider created later with the same settings uses it: a second collider on a baked mesh was created
    /// in 0.0 ms in a test) and keeps the meshes whose baking took at least KeepMs, so that they and their baked data stay
    /// in memory for the session. The rest are let go. It does not help mirrored colliders (they are cooked again with their
    /// scale; see MirroredColliders), and whether it helps anywhere else was not measured.
    /// </summary>
    internal static class ColliderBaker
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> KeepMs;

        private struct Key : IEquatable<Key>
        {
            public int Mesh;
            public bool Convex;
            public MeshColliderCookingOptions Options;
            public bool Equals(Key o) => Mesh == o.Mesh && Convex == o.Convex && Options == o.Options;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode() => Mesh * 397 ^ (Convex ? 1 : 0) ^ ((int)Options << 1);
        }

        private static readonly Dictionary<Key, Mesh> found = new Dictionary<Key, Mesh>();
        private static readonly Dictionary<Key, string> where = new Dictionary<Key, string>();
        private static readonly List<Mesh> kept = new List<Mesh>();

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("Physics", "BakeMeshColliders", true,
                "While the city scenes are loaded in the main menu, prepare the physics data of their mesh colliders (about 950 " +
                "meshes, about 0.1 s on background threads) and keep the ones that took long to prepare, so that a collider made " +
                "later uses the prepared data. Does not help mirrored colliders (see ReplaceMirroredColliders); whether it helps " +
                "elsewhere was not measured, as most colliders have their data in the game files anyway. The city scenes are " +
                "loaded for this even if the other preloads are off. Takes effect at the next game start.");
            KeepMs = cfg.Bind("Physics", "BakeMeshCollidersKeepMs", 1f, new ConfigDescription(
                "With BakeMeshColliders: keep in memory (with their prepared data) the collider meshes whose preparation took at " +
                "least this many ms.", new AcceptableValueRange<float>(0f, 100f)));
        }

        /// <summary>From the city preload's sceneLoaded, while the scene is there.</summary>
        internal static void Collect(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (MeshCollider c in root.GetComponentsInChildren<MeshCollider>(true))
                {
                    Mesh m = c.sharedMesh;
                    if (m == null) continue;
                    var k = new Key { Mesh = m.GetInstanceID(), Convex = c.convex, Options = c.cookingOptions };
                    if (found.ContainsKey(k)) continue;
                    found[k] = m; // referenced, so it stays loaded until baked
                    where[k] = scene.name + ": " + c.name;
                }
            }
        }

        internal static IEnumerator Run(ManualLogSource log)
        {
            var keys = found.Keys.ToArray();
            if (keys.Length == 0) yield break;
            PreloadStatus.Set("mesh colliders", 0, keys.Length);
            var ms = new double[keys.Length];
            var failed = new bool[keys.Length];
            int next = -1, done = 0;
            int threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 2));
            var workers = new List<Thread>();
            var all = Stopwatch.StartNew();
            for (int w = 0; w < threads; w++)
            {
                var t = new Thread(() =>
                {
                    int i;
                    while ((i = Interlocked.Increment(ref next)) < keys.Length)
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        try
                        {
                            Physics.BakeMesh(keys[i].Mesh, keys[i].Convex, keys[i].Options);
                        }
                        catch (Exception)
                        {
                            failed[i] = true;
                        }
                        ms[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        Interlocked.Increment(ref done);
                    }
                }) { IsBackground = true, Name = "StutterReduction collider bake " + w };
                t.Start();
                workers.Add(t);
            }
            while (workers.Any(t => t.IsAlive))
            {
                PreloadStatus.Progress(done);
                yield return null;
            }
            double keepMs = KeepMs.Value;
            double keptMs = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (!failed[i] && ms[i] >= keepMs)
                {
                    kept.Add(found[keys[i]]);
                    keptMs += ms[i];
                }
            }
            string slowest = string.Join(", ", Enumerable.Range(0, keys.Length).OrderByDescending(i => ms[i]).Take(5)
                .Select(i => $"{where[keys[i]]} ({found[keys[i]].name}, {(keys[i].Convex ? "convex" : "mesh")}) {ms[i]:0.0} ms"));
            log.LogInfo($"Mesh colliders: {keys.Length} meshes baked on {threads} threads in {all.Elapsed.TotalMilliseconds:0} ms " +
                        $"({failed.Count(f => f)} failed); {kept.Count} kept with their baked data (at least {keepMs:0.#} ms each, " +
                        $"{keptMs:0} ms together); slowest: {slowest}");
            found.Clear();
            where.Clear();
        }
    }
}
