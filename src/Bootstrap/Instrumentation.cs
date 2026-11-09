using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using HarmonyLib;

namespace SailwindModProfiler.Runtime
{
    internal static class Instrumentation
    {
        private sealed class TargetAssembly
        {
            internal Assembly Assembly;
            internal PersonalMod Mod;
            internal int PluginId;
            internal int Patched;
            internal int Skipped;
            internal readonly List<string> Methods = new List<string>();
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<Assembly, TargetAssembly> Targets = new Dictionary<Assembly, TargetAssembly>();
        // Read lock-free by every timed call, including audio and worker threads.
        private static readonly ConcurrentDictionary<MethodBase, int> Methods = new ConcurrentDictionary<MethodBase, int>();
        private static readonly Dictionary<int, MethodBase> MethodsById = new Dictionary<int, MethodBase>();
        private static Harmony harmony;
        private static bool ready;
        [ThreadStatic] private static bool installing;

        internal static void Initialize()
        {
            if (ready) return;
            harmony = new Harmony(EarlyProfiler.PluginGuid + ".runtime");
            InstallHarmonyObserver();
            AppDomain.CurrentDomain.AssemblyLoad += AssemblyLoaded;
            ready = true;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) Inspect(assembly);
        }

        internal static IEnumerable<string> PluginNames()
        {
            lock (Gate) return Targets.Values.Select(value => value.Mod.Name).Distinct().OrderBy(name => name).ToArray();
        }

        internal static string CoverageJson()
        {
            TargetAssembly[] targets;
            lock (Gate) targets = Targets.Values.OrderBy(value => value.Mod.Name).ToArray();
            var text = new StringBuilder("{\"type\":\"coverage\",\"plugins\":[");
            for (int i = 0; i < targets.Length; i++)
            {
                if (i != 0) text.Append(',');
                TargetAssembly target = targets[i];
                text.Append("{\"guid\":\"").Append(Escape(target.Mod.Guid))
                    .Append("\",\"name\":\"").Append(Escape(target.Mod.Name))
                    .Append("\",\"deep\":true")
                    .Append(",\"patched\":").Append(target.Patched)
                    .Append(",\"skipped\":").Append(target.Skipped)
                    .Append(",\"methods\":[");
                for (int method = 0; method < target.Methods.Count; method++)
                {
                    if (method != 0) text.Append(',');
                    text.Append('\"').Append(Escape(target.Methods[method])).Append('\"');
                }
                text.Append("]}");
            }
            return text.Append("]}").ToString();
        }

        private static void AssemblyLoaded(object sender, AssemblyLoadEventArgs args) => Inspect(args.LoadedAssembly);

        private static void Inspect(Assembly assembly)
        {
            if (assembly == null || assembly.IsDynamic || assembly == typeof(Instrumentation).Assembly) return;
            Type[] types = Types(assembly);
            if (types.Length == 0) return;
            PersonalMod mod = default;
            bool selected = false;
            foreach (Type type in types)
            {
                if (type == null) continue;
                try
                {
                    var metadata = type.GetCustomAttributes(typeof(BepInPlugin), false).OfType<BepInPlugin>().FirstOrDefault();
                    if (metadata != null && PersonalModCatalog.TryGet(metadata.GUID, out mod))
                    {
                        selected = true;
                        break;
                    }
                }
                catch { }
            }
            if (!selected) return;

            TargetAssembly target;
            lock (Gate)
            {
                if (Targets.ContainsKey(assembly)) return;
                target = new TargetAssembly
                {
                    Assembly = assembly,
                    Mod = mod,
                    PluginId = RuntimeBridge.Store.RegisterPlugin(mod.Guid, mod.Name)
                };
                Targets.Add(assembly, target);
            }

            foreach (Type type in types)
            {
                if (type == null) continue;
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                }
                catch
                {
                    target.Skipped++;
                    continue;
                }
                foreach (MethodInfo method in methods)
                {
                    if (EnsureInstrumented(method, target)) target.Patched++;
                    else target.Skipped++;
                }
            }
            RefreshExistingHarmonyCallbacks(target);
            EarlyProfiler.Log?.LogInfo("Profiling " + mod.Name + " with " + target.Patched +
                " method hooks.");
        }

        private static void RefreshExistingHarmonyCallbacks(TargetAssembly target)
        {
            MethodInfo refresh = typeof(Instrumentation).GetMethod(nameof(RefreshMarker),
                BindingFlags.Static | BindingFlags.NonPublic);
            MethodBase[] originals;
            try { originals = Harmony.GetAllPatchedMethods().ToArray(); }
            catch { return; }
            foreach (MethodBase original in originals)
            {
                Patches patches;
                try { patches = Harmony.GetPatchInfo(original); }
                catch { continue; }
                if (patches == null) continue;
                MethodInfo[] callbacks = patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Finalizers)
                    .Select(patch => patch.PatchMethod)
                    .Where(method => method?.DeclaringType?.Assembly == target.Assembly)
                    .ToArray();
                bool owned = callbacks.Length != 0;
                foreach (MethodInfo callback in callbacks) EnsureInstrumented(callback, target);
                if (!owned) continue;
                installing = true;
                try { harmony.Patch(original, postfix: new HarmonyMethod(refresh)); }
                catch (Exception error)
                {
                    EarlyProfiler.Log?.LogWarning("Could not refresh existing Harmony wrapper for " + original +
                        ": " + error.GetBaseException().Message);
                }
                finally { installing = false; }
            }
        }

        private static void RefreshMarker() { }

        private static void InstallHarmonyObserver()
        {
            MethodInfo observer = typeof(Instrumentation).GetMethod(nameof(ObserveHarmonyPatch),
                BindingFlags.Static | BindingFlags.NonPublic);
            installing = true;
            try
            {
                foreach (MethodInfo method in typeof(Harmony).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .Where(method => method.Name == nameof(Harmony.Patch)))
                    harmony.Patch(method, prefix: new HarmonyMethod(observer));
            }
            finally { installing = false; }
        }

        private static void ObserveHarmonyPatch(object[] __args)
        {
            if (installing || __args == null) return;
            foreach (object argument in __args)
            {
                if (!(argument is HarmonyMethod patch) || patch.method == null) continue;
                Assembly assembly = patch.method.DeclaringType?.Assembly;
                if (assembly == null) continue;
                TargetAssembly target;
                lock (Gate) Targets.TryGetValue(assembly, out target);
                if (target == null) continue;
                if (EnsureInstrumented(patch.method, target)) target.Patched++;
            }
        }

        private static bool EnsureInstrumented(MethodInfo method, TargetAssembly target)
        {
            if (method == null || method.IsAbstract || method.ContainsGenericParameters || method.ReturnType.IsByRef) return false;
            try { if (method.GetMethodBody() == null) return false; }
            catch { return false; }

            string signature = Signature(method);
            int id;
            lock (Gate)
            {
                if (Methods.ContainsKey(method)) return false;
                id = RuntimeBridge.Store.RegisterMethod(target.PluginId, signature);
                Methods[method] = id;
                MethodsById[id] = method;
            }

            MethodInfo enter = typeof(Instrumentation).GetMethod(nameof(Enter), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo exit = typeof(Instrumentation).GetMethod(nameof(Exit), BindingFlags.Static | BindingFlags.NonPublic);
            installing = true;
            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(enter), finalizer: new HarmonyMethod(exit));
                lock (Gate) target.Methods.Add(signature);
                return true;
            }
            catch (Exception error)
            {
                lock (Gate)
                {
                    Methods.TryRemove(method, out _);
                    MethodsById.Remove(id);
                }
                EarlyProfiler.Log?.LogWarning("Could not profile " + signature + ": " +
                    error.GetBaseException().Message);
                return false;
            }
            finally { installing = false; }
        }

        // Returns the signature when the timing hooks were removed, or null. A failure is logged once and not
        // retried; if only the Exit finalizer remains it receives inactive tokens and records nothing.
        internal static string Unhook(int id)
        {
            MethodBase method;
            lock (Gate)
            {
                MethodsById.TryGetValue(id, out method);
                MethodsById.Remove(id);
            }
            if (method == null) return null;
            string signature = Signature((MethodInfo)method);
            installing = true;
            try
            {
                harmony.Unpatch(method, typeof(Instrumentation).GetMethod(nameof(Enter), BindingFlags.Static | BindingFlags.NonPublic));
                harmony.Unpatch(method, typeof(Instrumentation).GetMethod(nameof(Exit), BindingFlags.Static | BindingFlags.NonPublic));
                return signature;
            }
            catch (Exception error)
            {
                EarlyProfiler.Log?.LogWarning("Could not unhook " + signature + ": " +
                    error.GetBaseException().Message);
                return null;
            }
            finally { installing = false; }
        }

        private static void Enter(MethodBase __originalMethod, out ScopeToken __state)
        {
            if (!RuntimeBridge.Capturing || !Methods.TryGetValue(__originalMethod, out int id))
            {
                __state = default;
                return;
            }
            bool main = Thread.CurrentThread.ManagedThreadId == RuntimeBridge.MainThreadId;
            __state = RuntimeBridge.Store.Enter(id, Stopwatch.GetTimestamp(), main);
        }

        private static Exception Exit(MethodBase __originalMethod, ScopeToken __state, Exception __exception)
        {
            if (!__state.Active) return __exception;
            int frame = __state.MainThread ? RuntimeBridge.CurrentFrame : -1;
            RuntimeBridge.Store.Exit(__state, Stopwatch.GetTimestamp(), frame);
            return __exception;
        }

        private static Type[] Types(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { return error.Types.Where(type => type != null).ToArray(); }
            catch { return Array.Empty<Type>(); }
        }

        private static string Signature(MethodInfo method)
        {
            string parameters;
            try { parameters = string.Join(",", method.GetParameters().Select(value => value.ParameterType.FullName)); }
            catch { parameters = "?"; }
            return (method.DeclaringType?.FullName ?? "?") + "." + method.Name + "(" + parameters + ")";
        }

        private static string Escape(string value)
        {
            var escaped = new StringBuilder();
            foreach (char character in value ?? "")
            {
                switch (character)
                {
                    case '\\': escaped.Append("\\\\"); break;
                    case '"': escaped.Append("\\\""); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\t': escaped.Append("\\t"); break;
                    default:
                        if (character < ' ') escaped.Append("\\u").Append(((int)character).ToString("x4"));
                        else escaped.Append(character);
                        break;
                }
            }
            return escaped.ToString();
        }
    }
}
