using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The first time a character model is drawn, Unity sends its meshes to the graphics card and sets up its skinning
    /// on the main thread; a group of new characters appearing at once (the children of the Doghead game on the Bridge:
    /// 12 in a few frames) made 2-4 frames of 15-21 ms a moment later. This draws every street NPC once in the main menu:
    /// a copy of each prefab, with every script, physics, sound and LOD switch removed before it is switched on (so none
    /// of the game's code runs), is rendered by a hidden camera into a small texture far away from everything, then
    /// destroyed. The meshes and materials are kept for the session so that the game's memory cleanups do not free what
    /// was sent to the graphics card.
    /// </summary>
    internal static class NpcRenderWarmup
    {
        internal static ConfigEntry<bool> Enabled;

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("City", "WarmUpNpcRendering", false,
                "With PreloadNpcTextures: draw every street NPC once in the main menu (a copy without its scripts, by a hidden " +
                "camera) so that their meshes are on the graphics card before they first appear, and keep their meshes and " +
                "materials for the session. Off by default: it did not help in test walks (Unity prepares skinning per character " +
                "instance, not per model). Takes effect at the next game start.");
        }

        /// <summary>Returns a short report for the log.</summary>
        internal static string Run(List<GameObject> prefabs, Func<UnityEngine.Object, bool> hold)
        {
            var watch = Stopwatch.StartNew();
            var holder = new GameObject("StutterReduction.NpcWarmup");
            holder.SetActive(false);
            holder.transform.position = new Vector3(0f, -20000f, 0f);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            RenderTexture rt = null;
            GameObject camObject = null;
            int copies = 0, renderers = 0, meshes = 0, materials = 0, failed = 0;
            try
            {
                const int perRow = 14;
                foreach (GameObject prefab in prefabs)
                {
                    if (prefab == null) continue;
                    GameObject copy;
                    try
                    {
                        copy = UnityEngine.Object.Instantiate(prefab, holder.transform, false); // inactive parent: no Awake
                        Strip(copy);
                    }
                    catch (Exception)
                    {
                        failed++;
                        continue;
                    }
                    int i = copies++;
                    copy.transform.localPosition = new Vector3((i % perRow - perRow / 2f) * 1.2f, -(i / perRow) * 2.2f, 30f);
                    copy.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                    foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
                    {
                        renderers++;
                        r.enabled = true;
                        r.gameObject.SetActive(true);
                        if (r is SkinnedMeshRenderer smr)
                        {
                            smr.updateWhenOffscreen = true;
                            if (smr.sharedMesh != null && hold(smr.sharedMesh)) meshes++;
                        }
                        else
                        {
                            MeshFilter mf = r.GetComponent<MeshFilter>();
                            if (mf != null && mf.sharedMesh != null && hold(mf.sharedMesh)) meshes++;
                        }
                        foreach (Material m in r.sharedMaterials)
                        {
                            if (m != null && hold(m)) materials++;
                        }
                    }
                }
                camObject = new GameObject("StutterReduction.NpcWarmupCamera");
                camObject.SetActive(false);
                camObject.transform.SetParent(holder.transform, false);
                Camera cam = camObject.AddComponent<Camera>();
                cam.enabled = false;
                rt = new RenderTexture(512, 512, 24);
                cam.targetTexture = rt;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.cullingMask = ~0;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 200f;
                cam.fieldOfView = 90f;
                camObject.transform.localPosition = new Vector3(0f, -((copies / perRow) * 2.2f) / 2f, 0f);
                holder.SetActive(true);
                camObject.SetActive(true);
                cam.Render();
            }
            finally
            {
                holder.SetActive(false);
                UnityEngine.Object.Destroy(holder);
                if (rt != null)
                {
                    rt.Release();
                    UnityEngine.Object.Destroy(rt);
                }
            }
            return $"{copies} NPCs drawn once ({renderers} renderers; {meshes} meshes and {materials} materials kept; " +
                   $"{failed} failed) in {watch.Elapsed.TotalMilliseconds:0} ms";
        }

        /// <summary>Leaves only what draws: transforms, renderers, mesh filters (models are drawn in their bind pose).</summary>
        private static void Strip(GameObject copy)
        {
            // Several passes: a component cannot go while another one requires it (joints before bodies and so on).
            for (int pass = 0; pass < 4; pass++)
            {
                bool left = false;
                foreach (Component c in copy.GetComponentsInChildren<Component>(true))
                {
                    if (c == null || c is Transform || c is Renderer || c is MeshFilter) continue;
                    try
                    {
                        UnityEngine.Object.DestroyImmediate(c);
                    }
                    catch (Exception)
                    {
                        left = true;
                    }
                }
                if (!left) break;
            }
        }
    }
}
