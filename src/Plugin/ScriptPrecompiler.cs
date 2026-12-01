using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace Pathologic2StutterReduction
{
    /// <summary>
    /// The game runs on Mono, which turns each method of the game's code into machine code the first time it is called
    /// (JIT compilation). So the first time a piece of NPC behaviour, a quest or a window runs in a session, it is compiled
    /// first, on the main thread, in that frame. This compiles every method of the game's code (Assembly-CSharp) up front,
    /// on a background thread while the main menu is shown (MethodHandle.GetFunctionPointer). Generic methods cannot be
    /// compiled ahead like this (their machine code depends on the types they are used with) and are skipped.
    /// </summary>
    internal static class ScriptPrecompiler
    {
        internal static ConfigEntry<bool> Enabled;
        internal static volatile int Done, Total;
        internal static volatile bool Running;

        private static Thread thread;

        internal static void Bind(ConfigFile cfg)
        {
            Enabled = cfg.Bind("Scripts", "PrecompileGameCode", true,
                "The game's code is compiled to machine code method by method, the first time each one runs, on the main thread " +
                "(Mono JIT). This compiles all of it (except generic methods) in the background while the main menu is shown. " +
                "Takes effect at the next game start.");
        }

        internal static void Start(ManualLogSource log)
        {
            if (!Enabled.Value || thread != null) return;
            Running = true;
            thread = new Thread(() => Run(log)) { IsBackground = true, Name = "StutterReduction.Precompile", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        private static void Run(ManualLogSource log)
        {
            var watch = Stopwatch.StartNew();
            int failed = 0, skipped = 0;
            long memBefore = GC.GetTotalMemory(false);
            try
            {
                Type[] types;
                try
                {
                    types = typeof(FlockController).Assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = Array.FindAll(e.Types, t => t != null);
                }
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.DeclaredOnly;
                var methods = new System.Collections.Generic.List<MethodBase>(150000);
                foreach (Type t in types)
                {
                    if (t.ContainsGenericParameters) { skipped++; continue; }
                    try
                    {
                        foreach (MethodInfo m in t.GetMethods(all)) methods.Add(m);
                        foreach (ConstructorInfo c in t.GetConstructors(all)) methods.Add(c);
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                Total = methods.Count;
                foreach (MethodBase m in methods)
                {
                    Done++;
                    if (m.IsAbstract || m.ContainsGenericParameters) { skipped++; continue; }
                    MethodImplAttributes impl = m.GetMethodImplementationFlags();
                    if ((impl & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0 ||
                        (m.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    {
                        skipped++;
                        continue;
                    }
                    try
                    {
                        // In Mono, RuntimeHelpers.PrepareMethod does nothing; asking for the native code pointer makes the JIT
                        // compile the method (mono_compile_method).
                        m.MethodHandle.GetFunctionPointer();
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                log.LogInfo($"Game code precompiled: {Total - skipped - failed} methods in {watch.Elapsed.TotalSeconds:0.0} s " +
                            $"({skipped} skipped: generic, abstract or native; {failed} failed); managed memory " +
                            $"{memBefore / 1048576} -> {GC.GetTotalMemory(false) / 1048576} MB");
            }
            catch (Exception e)
            {
                log.LogWarning("Precompiling the game code stopped: " + e.Message);
            }
            finally
            {
                Running = false;
            }
        }
    }
}
