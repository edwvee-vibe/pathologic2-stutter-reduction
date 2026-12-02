using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using BehaviorDesigner.Runtime;
using BepInEx.Configuration;
using BepInEx.Logging;
using Engine.Common.Commons;
using Engine.Common.Services;
using Engine.Source.Commons;
using UnityEngine;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The behaviour trees of characters (BehaviorObject templates, one per *_AI.asset) are loaded lazily: the first time a
    /// character needs one, BehaviorObject.ExternalBehaviorTree loads it with a blocking Resources.Load, and the first time
    /// the tree is deserialized its XML is parsed (XmlDeserializationCache). A blocking load waits for the scene loads
    /// running in the background: next to the railway station on day 10, IdlePreset_AI took 104 ms while Military_Base was
    /// loading (alone it takes 1.5-8 ms). This does in the main menu what the game's own PreloadBehaviors option
    /// (ExternalOptimizationSettings, off) does at start-up: load every tree and parse its XML. The trees stay referenced by
    /// their templates and the parsed XML by the game's cache, for the whole session.
    /// </summary>
    internal static class BehaviourPreloader
    {
        internal static ConfigEntry<bool> Enabled;

        private static double FrameBudgetMs => Math.Max(6.0, Math.Min(40.0, Time.unscaledDeltaTime * 1000.0 * 0.6));

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("Scripts", "PreloadBehaviourTrees", true,
                "Load the behaviour trees of characters (about 75) in the main menu and parse them once, as the game's own " +
                "PreloadBehaviors option does. Otherwise the game loads a tree with a blocking load the first time a character " +
                "needs it, and that load waits for the scenes loading in the background: up to about 100 ms in one frame. " +
                "Takes effect at the next game start.");
        }

        internal static IEnumerator Run(ManualLogSource log)
        {
            var all = Stopwatch.StartNew();
            var frame = Stopwatch.StartNew();
            var trees = new List<IBehaviorObject>();
            try
            {
                ITemplateService templates = ServiceLocator.GetService<ITemplateService>();
                if (templates != null) trees.AddRange(templates.GetTemplates<IBehaviorObject>());
            }
            catch (Exception e)
            {
                log.LogWarning("Behaviour trees: could not list the templates: " + e.Message);
                yield break;
            }
            int loaded = 0, parsed = 0, failed = 0;
            double slowest = 0;
            string slowestName = "";
            PreloadStatus.Set("behaviour trees", 0, trees.Count);
            for (int i = 0; i < trees.Count; i++)
            {
                var one = Stopwatch.StartNew();
                try
                {
                    ExternalBehaviorTree tree = (trees[i] as BehaviorObject)?.ExternalBehaviorTree; // loads and keeps it
                    if (tree != null)
                    {
                        loaded++;
                        if (Parse(tree)) parsed++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch (Exception)
                {
                    failed++;
                }
                double ms = one.Elapsed.TotalMilliseconds;
                if (ms > slowest)
                {
                    slowest = ms;
                    slowestName = trees[i].Name;
                }
                PreloadStatus.Progress(i + 1);
                if (frame.Elapsed.TotalMilliseconds >= FrameBudgetMs)
                {
                    yield return null;
                    frame.Restart();
                }
            }
            int extra = 0;
            try
            {
                ExternalBehaviorTree[] more = ScriptableObjectInstance<ResourceFromCodeData>.Instance?.AdditionalAIToPreload;
                if (more != null)
                {
                    foreach (ExternalBehaviorTree t in more)
                    {
                        if (t != null && Parse(t)) extra++;
                    }
                }
            }
            catch (Exception)
            {
            }
            log.LogInfo($"Behaviour trees: {loaded} of {trees.Count} loaded ({failed} without a tree), {parsed + extra} parsed " +
                        $"(+{extra} from the game's own preload list) in {all.Elapsed.TotalMilliseconds:0} ms; slowest {slowestName} " +
                        $"{slowest:0.0} ms");
        }

        private static bool Parse(ExternalBehaviorTree tree)
        {
            string xml = tree.BehaviorSource?.TaskData?.XmlData;
            if (string.IsNullOrEmpty(xml)) return false;
            XmlDeserializationCache.GetOrCreateData(xml);
            return true;
        }
    }
}
