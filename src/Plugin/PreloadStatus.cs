using System.Diagnostics;
using BepInEx.Configuration;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// One line at the bottom center of the screen while the mod preloads in the main menu: the current step, its progress
    /// and the time since the preload started. It disappears when the preload is over. Drawn with IMGUI from
    /// Plugin.OnGUI. Steps that are off in the config never show.
    /// </summary>
    internal static class PreloadStatus
    {
        internal static ConfigEntry<bool> Show;

        private const string Prefix = "Stutter Reduction: ";
        private static readonly Stopwatch since = new Stopwatch();
        private static string step;
        private static int current, total;
        private static GUIStyle style;
        private static readonly GUIContent content = new GUIContent();

        internal static ConfigEntry<bool> Bind(ConfigFile cfg)
        {
            return cfg.Bind("Interface", "ShowPreloadStatus", true,
                "While the mod preloads in the main menu, show a line at the bottom of the screen: what is being loaded, the " +
                "progress and the time so far. It disappears when the preload is over. If a save is loaded before that, the " +
                "game's own scene loading waits for the preload.");
        }

        /// <summary>Starts or changes the current step; of = 0: no counter.</summary>
        internal static void Set(string text, int done = 0, int of = 0)
        {
            if (!since.IsRunning) since.Start();
            step = text;
            current = done;
            total = of;
        }

        internal static void Progress(int done)
        {
            current = done;
        }

        internal static void Finish()
        {
            since.Stop();
            step = null;
        }

        internal static void Draw()
        {
            if (step == null || Show == null || !Show.Value) return;
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false, richText = false };
                style.normal.textColor = Color.white;
            }
            style.fontSize = Mathf.Max(14, Screen.height / 50);
            content.text = Prefix + step + (total > 0 ? $" {current} / {total}" : "") + $"  ({since.Elapsed.TotalSeconds:0} s)";
            Vector2 size = style.CalcSize(content);
            float pad = style.fontSize * 0.5f;
            var rect = new Rect((Screen.width - size.x) / 2f - pad, Screen.height - size.y - Screen.height * 0.03f - pad,
                size.x + 2 * pad, size.y + pad);

            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(rect, content, style);
            GUI.color = old;
        }
    }
}
