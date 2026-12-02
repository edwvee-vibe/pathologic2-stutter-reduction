using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Experiment: what makes a scene expensive to switch on. A while after the named scene loads, switches each of its
    /// root objects off and on again (one per frame) and times the switching on; then the direct children of the largest
    /// roots, then, inside the first root with an Animator, each kind of component on its own. Writes the results to
    /// LogOutput.log. Switching on again is not the same as the first time (Awake does not run again), but it shows which
    /// parts are expensive. For test runs only: the objects blink for a frame.
    /// </summary>
    internal static class ActivationProbe
    {
        internal static ConfigEntry<string> SceneName;

        private static MonoBehaviour runner;
        private static ManualLogSource log;
        private static readonly double TickMs = 1000.0 / Stopwatch.Frequency;

        internal static void Init(ConfigFile cfg, MonoBehaviour owner, ManualLogSource logger)
        {
            runner = owner;
            log = logger;
            SceneName = cfg.Bind("Experimental", "ProbeActivationScene", "",
                "Experiment for test runs: the name of a scene (e.g. Military_Base) whose parts are switched off and on again " +
                "after it loads, timing each, written to LogOutput.log. Empty = off.");
            if (string.IsNullOrEmpty(SceneName.Value)) return;
            SceneManager.sceneLoaded += OnSceneLoaded;
            log.LogInfo("Activation probe (experiment): waiting for scene " + SceneName.Value);
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (CityPreloader.Running || scene.name != SceneName.Value) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            runner.StartCoroutine(Run(scene));
        }

        private static double Toggle(GameObject go)
        {
            go.SetActive(false);
            long t = Stopwatch.GetTimestamp();
            go.SetActive(true);
            return (Stopwatch.GetTimestamp() - t) * TickMs;
        }

        private static IEnumerator Run(Scene scene)
        {
            for (int i = 0; i < 120; i++) yield return null;
            if (!scene.isLoaded) yield break;
            var results = new List<KeyValuePair<string, double>>();
            GameObject[] roots = scene.GetRootGameObjects();
            double total = 0;
            foreach (GameObject r in roots)
            {
                if (r == null || !r.activeSelf) continue;
                double ms = Toggle(r);
                total += ms;
                int n = r.GetComponentsInChildren<Transform>(true).Length;
                log.LogInfo($"Probe {scene.name}: root '{r.name}' ({n} objects) on again {ms:0.00} ms");
                yield return null;
            }
            log.LogInfo($"Probe {scene.name}: all roots on again {total:0.0} ms");

            // down the tree: at each level the most expensive child, while it holds most of the cost
            GameObject top = roots.Where(x => x != null && x.activeSelf).OrderByDescending(x => Toggle(x)).FirstOrDefault();
            yield return null;
            if (top != null) yield return Drill(scene.name, top.transform, top.name, 0);
            log.LogInfo($"Probe {scene.name}: done");
        }

        private static IEnumerator Drill(string scene, Transform node, string path, int depth)
        {
            double nodeMs = Toggle(node.gameObject);
            yield return null;
            var results = new List<KeyValuePair<Transform, double>>();
            foreach (Transform c in node)
            {
                if (!c.gameObject.activeSelf) continue;
                results.Add(new KeyValuePair<Transform, double>(c, Toggle(c.gameObject)));
                yield return null;
            }
            log.LogInfo($"Probe {scene}: '{path}' {nodeMs:0.00} ms, {results.Count} children ({results.Sum(x => x.Value):0.00} ms); most: " +
                        string.Join(", ", results.OrderByDescending(x => x.Value).Take(6).Select(x => $"{x.Key.name} {x.Value:0.00}")));
            var best = results.OrderByDescending(x => x.Value).FirstOrDefault();
            if (best.Key != null && best.Value >= 0.5 * nodeMs && best.Key.childCount > 0 && depth < 10)
            {
                yield return Drill(scene, best.Key, path + "/" + best.Key.name, depth + 1);
                yield break;
            }
            Transform target = best.Key != null && best.Value >= 0.5 * nodeMs ? best.Key : node;
            log.LogInfo($"Probe {scene}: components in '{target.name}' by kind (switched off, then on again):");
            Component[] all = target.GetComponentsInChildren<Component>(false);
            foreach (var group in all.Where(c => c != null && !(c is Transform)).GroupBy(c => c.GetType().Name))
            {
                Component[] g = group.ToArray();
                string line;
                try
                {
                    foreach (Component c in g) SetEnabled(c, false);
                    long t0 = Stopwatch.GetTimestamp();
                    foreach (Component c in g) SetEnabled(c, true);
                    line = $"{(Stopwatch.GetTimestamp() - t0) * TickMs:0.00} ms";
                }
                catch (Exception e)
                {
                    line = "failed: " + e.Message;
                }
                log.LogInfo($"    {group.Key} x{g.Length}: {line}");
                yield return null;
            }
            MeshCollider mc = target.GetComponentInChildren<MeshCollider>(false);
            if (mc != null && mc.sharedMesh != null)
            {
                Mesh mesh = mc.sharedMesh;
                long b0 = Stopwatch.GetTimestamp();
                Physics.BakeMesh(mesh.GetInstanceID(), mc.convex, mc.cookingOptions);
                double bakeMs = (Stopwatch.GetTimestamp() - b0) * TickMs;
                mc.enabled = false;
                long b1 = Stopwatch.GetTimestamp();
                mc.enabled = true;
                double afterBake = (Stopwatch.GetTimestamp() - b1) * TickMs;
                yield return null;
                var holder = new GameObject("StutterReduction collider holder (probe)");
                holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(holder);
                holder.transform.position = new Vector3(0f, -10000f, 0f);
                MeshCollider hc = holder.AddComponent<MeshCollider>();
                hc.cookingOptions = mc.cookingOptions;
                hc.convex = mc.convex;
                hc.sharedMesh = mesh;
                long b2 = Stopwatch.GetTimestamp();
                holder.SetActive(true);
                double holderMs = (Stopwatch.GetTimestamp() - b2) * TickMs;
                yield return null;
                mc.enabled = false;
                long b3 = Stopwatch.GetTimestamp();
                mc.enabled = true;
                double withHolder = (Stopwatch.GetTimestamp() - b3) * TickMs;
                yield return null;
                target.gameObject.SetActive(false);
                long b4 = Stopwatch.GetTimestamp();
                target.gameObject.SetActive(true);
                double objWithHolder = (Stopwatch.GetTimestamp() - b4) * TickMs;
                log.LogInfo($"    MeshCollider '{mc.name}' ({mesh.name}, convex {mc.convex}, options {mc.cookingOptions}): BakeMesh {bakeMs:0.0} ms, " +
                            $"then on again {afterBake:0.0} ms; a second collider on the same mesh kept alive (created in {holderMs:0.0} ms): " +
                            $"collider on again {withHolder:0.0} ms, its object on again {objWithHolder:0.0} ms");
            }
            foreach (Component c in all.Where(c => c != null && !(c is Transform) && c.GetType().Name == "NavMeshObstacle").Take(1))
            {
                log.LogInfo($"    first NavMeshObstacle at {c.name}: carving {((NavMeshObstacle)c).carving}");
            }
        }

        private static void SetEnabled(Component c, bool on)
        {
            switch (c)
            {
                case Behaviour b: b.enabled = on; break;
                case Renderer r: r.enabled = on; break;
                case Collider col: col.enabled = on; break;
            }
        }
    }
}
