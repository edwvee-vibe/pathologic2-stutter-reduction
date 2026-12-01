using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// Experiment: parts of a scene that were switched off in the game files (tools/experiment-inactive-roots.py) are
    /// switched on over a few frames after the scene loads. The list (gradual-activation.txt next to the plugin) has one
    /// line per part: scene name, TAB, root name / child index / child index ... Does nothing without the list.
    /// </summary>
    internal static class GradualActivation
    {
        internal static ConfigEntry<int> Frames;

        private static readonly Dictionary<string, List<string>> parts = new Dictionary<string, List<string>>();
        private static MonoBehaviour runner;
        private static ManualLogSource log;

        internal static void Init(ConfigFile cfg, MonoBehaviour owner, ManualLogSource logger)
        {
            runner = owner;
            log = logger;
            Frames = cfg.Bind("Experimental", "GradualActivationFrames", 15, new ConfigDescription(
                "Experiment (only with gradual-activation.txt next to the plugin): over how many frames the switched-off parts " +
                "of a scene are switched on after it loads.", new AcceptableValueRange<int>(1, 300)));
            string file = Path.Combine(Path.GetDirectoryName(typeof(GradualActivation).Assembly.Location) ?? "", "gradual-activation.txt");
            if (!File.Exists(file)) return;
            foreach (string line in File.ReadAllLines(file))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string scene = line.Substring(0, tab);
                if (!parts.TryGetValue(scene, out List<string> list)) parts[scene] = list = new List<string>();
                list.Add(line.Substring(tab + 1));
            }
            SceneManager.sceneLoaded += OnSceneLoaded;
            log.LogInfo($"Gradual activation (experiment): {parts.Count} scenes listed");
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (CityPreloader.Running || !parts.TryGetValue(scene.name, out List<string> list)) return;
            var found = new List<GameObject>();
            var roots = new Dictionary<string, Transform>();
            foreach (GameObject r in scene.GetRootGameObjects()) roots[r.name] = r.transform;
            int missing = 0;
            foreach (string p in list)
            {
                string[] steps = p.Split('/');
                if (!roots.TryGetValue(steps[0], out Transform t)) { missing++; continue; }
                for (int i = 1; i < steps.Length && t != null; i++)
                {
                    int index = int.Parse(steps[i]);
                    t = index < t.childCount ? t.GetChild(index) : null;
                }
                if (t == null) { missing++; continue; }
                found.Add(t.gameObject);
            }
            runner.StartCoroutine(SwitchOn(scene.name, found, missing));
        }

        private static IEnumerator SwitchOn(string scene, List<GameObject> list, int missing)
        {
            int frames = Math.Max(1, Frames.Value);
            int perFrame = Math.Max(1, (list.Count + frames - 1) / frames);
            double maxMs = 0, totalMs = 0;
            int used = 0;
            yield return null; // not in the frame the scene appeared
            for (int i = 0; i < list.Count; i += perFrame)
            {
                var w = Stopwatch.StartNew();
                for (int j = i; j < Math.Min(list.Count, i + perFrame); j++)
                {
                    if (list[j] != null) list[j].SetActive(true);
                }
                double ms = w.Elapsed.TotalMilliseconds;
                maxMs = Math.Max(maxMs, ms);
                totalMs += ms;
                used++;
                yield return null;
            }
            log.LogInfo($"Gradual activation: {scene}: {list.Count} parts switched on over {used} frames ({missing} not found); " +
                        $"{totalMs:0.0} ms in all, at most {maxMs:0.0} ms in one frame (frame {Time.frameCount})");
        }
    }
}
