using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The plugin half of ReplaceMirroredColliders (the patcher switches the colliders off in the scene files, see
    /// ColliderCore). When a listed scene loads, each listed collider is found switched off; its mesh is copied with the
    /// object's full transform applied (so the copy is in world space and no longer mirrored), the copy is baked on a
    /// background thread (Physics.BakeMesh keeps the result with the mesh), and an object with a MeshCollider on the copy,
    /// with no scale, is added to the scene. That collider uses the baked data and costs nothing to create. The copies are
    /// kept for the session, so the next time the scene loads the colliders are added in the same frame.
    /// </summary>
    internal static class MirroredColliders
    {
        internal static ConfigEntry<bool> Enabled;

        private static MonoBehaviour runner;
        private static ManualLogSource log;
        private static readonly Dictionary<string, Mesh> baked = new Dictionary<string, Mesh>();

        internal static void Init(ConfigFile cfg, MonoBehaviour owner, ManualLogSource logger)
        {
            runner = owner;
            log = logger;
            Enabled = Settings.BindReplaceMirroredColliders(cfg);
            if (!Enabled.Value) return;
            try
            {
                if (ColliderCore.Colliders.Count == 0) return;
            }
            catch (Exception e)
            {
                log.LogWarning("Mirrored colliders: no data: " + e.Message);
                return;
            }
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (CityPreloader.Running) return;
            List<MirroredCollider> mine = ColliderCore.Colliders.Where(c => c.Scene == scene.name).ToList();
            if (mine.Count == 0) return;
            runner.StartCoroutine(Replace(scene, mine));
        }

        private static IEnumerator Replace(Scene scene, List<MirroredCollider> mine)
        {
            var roots = new Dictionary<string, GameObject>();
            foreach (GameObject r in scene.GetRootGameObjects()) roots[r.name] = r;
            var todo = new List<KeyValuePair<string, MeshCollider>>();
            int notOff = 0, missing = 0;
            foreach (MirroredCollider c in mine)
            {
                int slash = c.Path.IndexOf('/');
                MeshCollider mc = null;
                if (slash > 0 && roots.TryGetValue(c.Path.Substring(0, slash), out GameObject root))
                {
                    Transform t = root.transform.Find(c.Path.Substring(slash + 1));
                    if (t != null) mc = t.GetComponent<MeshCollider>();
                }
                if (mc == null || mc.sharedMesh == null) { missing++; continue; }
                if (mc.enabled) { notOff++; continue; } // the scene file is the original one: nothing to do
                todo.Add(new KeyValuePair<string, MeshCollider>(scene.name + "/" + c.Path, mc));
            }
            if (todo.Count == 0)
            {
                if (missing + notOff > 0) log.LogInfo($"Mirrored colliders: {scene.name}: {missing} not found, {notOff} not switched off in the scene file; nothing added");
                yield break;
            }

            // Copies not made yet: build them here (a few ms), bake them on a background thread.
            var build = Stopwatch.StartNew();
            var fresh = new List<KeyValuePair<Mesh, MeshCollider>>();
            foreach (var kv in todo)
            {
                if (baked.ContainsKey(kv.Key)) continue;
                Mesh copy = WorldCopy(kv.Value);
                baked[kv.Key] = copy;
                fresh.Add(new KeyValuePair<Mesh, MeshCollider>(copy, kv.Value));
            }
            double buildMs = build.Elapsed.TotalMilliseconds;
            double bakeMs = 0;
            if (fresh.Count > 0)
            {
                var jobs = fresh.Select(f => new { Id = f.Key.GetInstanceID(), Options = f.Value.cookingOptions }).ToArray();
                var bake = Stopwatch.StartNew();
                Exception failure = null;
                var thread = new Thread(() =>
                {
                    try
                    {
                        foreach (var j in jobs) Physics.BakeMesh(j.Id, true, j.Options);
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                }) { IsBackground = true, Name = "StutterReduction mirrored colliders" };
                thread.Start();
                while (thread.IsAlive) yield return null;
                bakeMs = bake.Elapsed.TotalMilliseconds;
                if (failure != null) log.LogWarning("Mirrored colliders: baking failed (the colliders are added anyway): " + failure.Message);
            }
            if (!scene.isLoaded) yield break;

            var add = Stopwatch.StartNew();
            int added = 0;
            float worst = 0f;
            foreach (var kv in todo)
            {
                MeshCollider mc = kv.Value;
                if (mc == null) continue;
                var go = new GameObject(mc.name + " (collider without mirroring, Stutter Reduction)");
                go.SetActive(false);
                SceneManager.MoveGameObjectToScene(go, scene);
                go.layer = mc.gameObject.layer;
                try { go.tag = mc.gameObject.tag; } catch (Exception) { }
                MeshCollider n = go.AddComponent<MeshCollider>();
                n.cookingOptions = mc.cookingOptions;
                n.convex = mc.convex;
                n.isTrigger = mc.isTrigger;
                n.sharedMaterial = mc.sharedMaterial;
                n.sharedMesh = baked[kv.Key];
                go.SetActive(mc.gameObject.activeInHierarchy);
                added++;
                Renderer r = mc.GetComponent<Renderer>();
                if (r != null && go.activeInHierarchy)
                {
                    Bounds a = r.bounds, b = n.bounds;
                    worst = Mathf.Max(worst, Mathf.Max((a.center - b.center).magnitude, (a.size - b.size).magnitude));
                }
            }
            log.LogInfo($"Mirrored colliders: {scene.name}: {added} added without mirroring in {add.Elapsed.TotalMilliseconds:0.0} ms" +
                        (fresh.Count > 0 ? $" ({fresh.Count} copies built in {buildMs:0.0} ms and baked in {bakeMs:0} ms on a background thread)" : " (copies from before)") +
                        $"; bounds differ from the models' by at most {worst:0.00} m");
        }

        private static Mesh WorldCopy(MeshCollider mc)
        {
            Mesh src = mc.sharedMesh;
            Matrix4x4 m = mc.transform.localToWorldMatrix;
            Vector3[] v = src.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
            var copy = new Mesh { name = src.name + " (world, unmirrored)" };
            if (v.Length > 65535) copy.indexFormat = IndexFormat.UInt32;
            copy.vertices = v;
            int[] tris = src.triangles;
            for (int i = 0; i + 2 < tris.Length; i += 3) // mirrored: put the winding back
            {
                int t = tris[i + 1];
                tris[i + 1] = tris[i + 2];
                tris[i + 2] = t;
            }
            copy.triangles = tris;
            copy.RecalculateBounds();
            return copy;
        }
    }
}
