using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using BepInEx;
using HarmonyLib;

namespace SailwindModProfiler.Runtime
{
    // Timing hooks exist only between Arm and Disarm, so an idle profiler costs the game nothing.
    internal static class Instrumentation
    {
        private sealed class TargetAssembly
        {
            internal Assembly Assembly;
            internal string Guid;
            internal string Name;
            internal int PluginId;
            internal int Patched;
            internal int Skipped;
            internal readonly List<string> Methods = new List<string>();
        }

        // Unity calls these by name on MonoBehaviours. Together with coroutine steps and Harmony callbacks
        // they are where a mod's main-thread work begins.
        private static readonly HashSet<string> UnityMessages = new HashSet<string>
        {
            "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy", "Update", "LateUpdate", "FixedUpdate", "OnGUI",
            "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnCollisionEnter", "OnCollisionStay",
            "OnCollisionExit", "OnPreCull", "OnPreRender", "OnPostRender", "OnRenderObject", "OnWillRenderObject",
            "OnRenderImage", "OnBecameVisible", "OnBecameInvisible", "OnAnimatorMove", "OnAnimatorIK",
            "OnAudioFilterRead", "OnApplicationFocus", "OnApplicationPause", "OnApplicationQuit",
            "OnTransformChildrenChanged", "OnTransformParentChanged", "OnMouseDown", "OnMouseUp", "OnMouseEnter",
            "OnMouseExit", "OnMouseOver", "OnMouseDrag", "OnMouseUpAsButton", "OnParticleCollision",
            "OnJointBreak", "OnControllerColliderHit", "OnLevelWasLoaded"
        };

        private static readonly MethodInfo EnterHook = Hook(nameof(Enter));
        private static readonly MethodInfo ExitHook = Hook(nameof(Exit));
        private static readonly object Gate = new object();
        private static readonly Dictionary<Assembly, TargetAssembly> Targets = new Dictionary<Assembly, TargetAssembly>();
        // Read lock-free by every timed call, including audio and worker threads.
        private static readonly ConcurrentDictionary<MethodBase, int> Methods = new ConcurrentDictionary<MethodBase, int>();
        private static Harmony harmony;
        private static bool subscribed;
        private static volatile bool armed;
        private static bool deep;
        private static string[] selection = Array.Empty<string>();
        [ThreadStatic] private static bool installing;

        internal static bool Deep => deep;

        // Each Harmony patch rebuilds a method and can take several milliseconds, so installing or removing
        // hundreds of hooks at once stalls the game. Hook changes wait here and Step runs them a few per frame.
        private static readonly Queue<Action> Work = new Queue<Action>();
        private static long workStarted;

        internal static int Pending
        {
            get { lock (Gate) return Work.Count; }
        }

        internal static bool Removing => !armed && Pending > 0;

        // mods is a comma-separated list of plugin GUIDs or names; empty selects every loaded mod. Only the
        // Harmony observer is installed here; the timing hooks are queued for Step.
        internal static void Arm(bool methodDetail, string mods)
        {
            if (armed) return;
            deep = methodDetail;
            selection = (mods ?? "").Split(',').Select(value => value.Trim()).Where(value => value.Length != 0).ToArray();
            if (harmony == null) harmony = new Harmony(EarlyProfiler.PluginGuid + ".runtime");
            workStarted = Stopwatch.GetTimestamp();
            InstallHarmonyObserver();
            if (!subscribed)
            {
                AppDomain.CurrentDomain.AssemblyLoad += AssemblyLoaded;
                subscribed = true;
            }
            armed = true;
            QueueCalibrationHook();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) Inspect(assembly);
            HookExistingHarmonyCallbacks(null);
        }

        // An empty method hooked exactly like a mod's, and an unhooked twin. Its recorded time per call is the
        // hook's share inside every timed call; the loop difference is what a hook adds to each call. The
        // calibration plugin is not a Target, so it never appears in coverage, and its counters are reset
        // before the capture begins.
        private const string CalibrationName = "Profiler calibration";
        private static TargetAssembly calibration;
        private static MethodInfo calibrationMethod;

        [MethodImpl(MethodImplOptions.NoInlining)] private static void CalibrationTarget() { }
        [MethodImpl(MethodImplOptions.NoInlining)] private static void CalibrationTwin() { }

        private static void QueueCalibrationHook()
        {
            calibrationMethod = Hook(nameof(CalibrationTarget));
            const string guid = EarlyProfiler.PluginGuid + ".calibration";
            int plugin = RuntimeBridge.Store.RegisterPlugin(guid, CalibrationName);
            if (plugin < 0) return;
            calibration = new TargetAssembly { Name = CalibrationName, Guid = guid, PluginId = plugin };
            TargetAssembly target = calibration;
            Enqueue(() => EnsureInstrumented(calibrationMethod, target));
        }

        // Runs on the main thread with capturing on and nothing else in progress. Each figure is the best of
        // several rounds, so an interruption during one round does not inflate it.
        internal static HookCost Calibrate(ProfilerAccumulator store)
        {
            if (calibrationMethod == null || !Methods.TryGetValue(calibrationMethod, out int id)) return default;
            const int calls = 20_000;
            const int rounds = 5;
            double twin = double.MaxValue, timed = double.MaxValue, untimed = double.MaxValue, inner = double.MaxValue;
            for (int round = 0; round < rounds; round++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++) CalibrationTwin();
                twin = Math.Min(twin, (Stopwatch.GetTimestamp() - start) / (double)calls);

                store.SetSamplingMask(id, 0);
                long recorded = store.MainThreadTicks(id);
                start = Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++) CalibrationTarget();
                timed = Math.Min(timed, (Stopwatch.GetTimestamp() - start) / (double)calls);
                inner = Math.Min(inner, (store.MainThreadTicks(id) - recorded) / (double)calls);

                store.SetSamplingMask(id, (1 << 30) - 1);
                start = Stopwatch.GetTimestamp();
                for (int i = 0; i < calls; i++) CalibrationTarget();
                untimed = Math.Min(untimed, (Stopwatch.GetTimestamp() - start) / (double)calls);
            }
            store.SetSamplingMask(id, 0);
            return new HookCost(inner, timed - twin, untimed - twin);
        }

        // Runs queued hook changes until the budget is spent, always at least one. Returns how many remain.
        internal static int Step(long budgetTicks)
        {
            long started = Stopwatch.GetTimestamp();
            while (true)
            {
                Action next;
                lock (Gate)
                {
                    if (Work.Count == 0) break;
                    next = Work.Dequeue();
                }
                try { next(); }
                catch (Exception error)
                {
                    EarlyProfiler.Log?.LogWarning("Timing hook change failed: " + error.GetBaseException().Message);
                }
                if (Stopwatch.GetTimestamp() - started >= budgetTicks) break;
            }
            int left = Pending;
            if (left == 0 && workStarted != 0)
            {
                string seconds = ((Stopwatch.GetTimestamp() - workStarted) / (double)Stopwatch.Frequency)
                    .ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                workStarted = 0;
                if (armed)
                {
                    int hooks, targets;
                    lock (Gate)
                    {
                        hooks = Targets.Values.Sum(target => target.Patched);
                        targets = Targets.Count;
                    }
                    EarlyProfiler.Log?.LogInfo("Timing " + hooks + " methods in " + targets + " mod" +
                        (targets == 1 ? "" : "s") + " (" + (deep ? "deep" : "boundary") + " detail). Installing took " +
                        seconds + " s.");
                }
                else EarlyProfiler.Log?.LogInfo("Timing hooks removed over " + seconds + " s.");
            }
            return left;
        }

        // Stops hooking at once and queues removal of every hook for Step.
        internal static void Disarm()
        {
            if (!armed) return;
            armed = false;
            workStarted = Stopwatch.GetTimestamp();
            MethodBase[] patched;
            lock (Gate)
            {
                Work.Clear();
                Targets.Clear();
                Methods.Clear();
            }
            try { patched = harmony.GetPatchedMethods().ToArray(); }
            catch (Exception error)
            {
                EarlyProfiler.Log?.LogWarning("Could not list timing hooks to remove: " + error.GetBaseException().Message);
                return;
            }
            foreach (MethodBase method in patched)
            {
                // The observer goes first, so nothing new is hooked while the rest are removed.
                if (method.DeclaringType == typeof(Harmony)) Unpatch(method);
                else lock (Gate) Work.Enqueue(() => Unpatch(method));
            }
        }

        private static void Unpatch(MethodBase method)
        {
            installing = true;
            try { harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id); }
            finally { installing = false; }
        }

        private static void Enqueue(Action action)
        {
            lock (Gate) Work.Enqueue(action);
        }

        internal static void QueueCapturePatch(MethodInfo method, HarmonyMethod prefix, HarmonyMethod postfix,
            HarmonyMethod finalizer, Action<string> installed)
        {
            Enqueue(() =>
            {
                installing = true;
                try
                {
                    harmony.Patch(method, prefix: prefix, postfix: postfix, finalizer: finalizer);
                    installed(method.Name);
                }
                finally { installing = false; }
            });
        }

        internal static bool IsSelected(string guid, string name) =>
            selection.Length == 0 || selection.Any(wanted =>
                string.Equals(wanted, guid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(wanted, name, StringComparison.OrdinalIgnoreCase));

        private static string TimingStatus(TargetAssembly target) =>
            RuntimeBridge.Store.MainThreadCalls(target.PluginId) > 0 ? "timed" :
            target.Methods.Count == 0 ? "no timing hooks installed" : "no timed calls";

        internal static string[] UntimedPlugins()
        {
            lock (Gate)
                return Targets.Values.Where(target => RuntimeBridge.Store.MainThreadCalls(target.PluginId) == 0)
                    .Select(target => target.Name + ": " + TimingStatus(target))
                    .Distinct().OrderBy(row => row).ToArray();
        }

        internal static string[] PluginGuids()
        {
            lock (Gate) return Targets.Values.Select(value => value.Guid).Distinct().ToArray();
        }

        internal static IEnumerable<string> PluginNames()
        {
            lock (Gate) return Targets.Values.Select(value => value.Name).Distinct().OrderBy(name => name).ToArray();
        }

        internal static string CoverageJson()
        {
            var text = new StringBuilder("{\"type\":\"coverage\",\"plugins\":[");
            lock (Gate)
            {
                bool comma = false;
                foreach (TargetAssembly target in Targets.Values.OrderBy(value => value.Name))
                {
                    if (comma) text.Append(',');
                    comma = true;
                    text.Append("{\"guid\":\"").Append(Escape(target.Guid))
                        .Append("\",\"name\":\"").Append(Escape(target.Name))
                        .Append("\",\"deep\":").Append(deep ? "true" : "false")
                        .Append(",\"main_thread_status\":\"").Append(TimingStatus(target)).Append('"')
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
            }
            return text.Append("]}").ToString();
        }

        private static void AssemblyLoaded(object sender, AssemblyLoadEventArgs args) => Inspect(args.LoadedAssembly);

        private static void Inspect(Assembly assembly)
        {
            if (!armed || assembly == null || assembly.IsDynamic || assembly == typeof(Instrumentation).Assembly) return;
            if (!ReferencesBepInEx(assembly)) return;
            Type[] types = Types(assembly);
            BepInPlugin metadata = null;
            foreach (Type type in types)
            {
                try { metadata = type.GetCustomAttributes(typeof(BepInPlugin), false).OfType<BepInPlugin>().FirstOrDefault(); }
                catch { }
                if (metadata != null) break;
            }
            if (metadata == null || !Selected(metadata)) return;

            TargetAssembly target;
            lock (Gate)
            {
                if (Targets.ContainsKey(assembly)) return;
                int plugin = RuntimeBridge.Store.RegisterPlugin(metadata.GUID, metadata.Name ?? metadata.GUID);
                if (plugin < 0)
                {
                    EarlyProfiler.Log?.LogWarning("Too many mods to track; " + metadata.Name + " is not timed.");
                    return;
                }
                target = new TargetAssembly
                {
                    Assembly = assembly,
                    Guid = metadata.GUID,
                    Name = metadata.Name ?? metadata.GUID,
                    PluginId = plugin
                };
                Targets.Add(assembly, target);
            }

            foreach (Type type in types)
            {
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
                bool behaviour = IsBehaviour(type);
                bool steps = typeof(IEnumerator).IsAssignableFrom(type) ||
                    typeof(IAsyncStateMachine).IsAssignableFrom(type);
                bool patchClass = Defined(type, typeof(HarmonyPatch));
                foreach (MethodInfo method in methods)
                {
                    bool entry = IsEntryPoint(method, behaviour, steps, patchClass);
                    if (!deep && !entry) continue;
                    // Deep skips tiny helpers such as property accessors: Mono inlines them into their callers,
                    // which bypasses a hook anyway, and their time stays in the timed caller. This keeps an
                    // all-mod Deep capture to a fraction of the hooks without losing any expensive call site.
                    if (deep && !entry && ILSize(method) <= InlinableBytes &&
                        (method.MethodImplementationFlags & MethodImplAttributes.NoInlining) == 0) continue;
                    Enqueue(() =>
                    {
                        if (EnsureInstrumented(method, target)) target.Patched++;
                        else target.Skipped++;
                    });
                }
            }
        }

        private static bool Selected(BepInPlugin metadata) => IsSelected(metadata.GUID, metadata.Name);

        private static bool IsEntryPoint(MethodInfo method, bool behaviour, bool steps, bool patchClass)
        {
            if (steps && method.Name == "MoveNext") return true;
            if (behaviour && UnityMessages.Contains(method.Name)) return true;
            if (Defined(method, typeof(HarmonyPrefix)) || Defined(method, typeof(HarmonyPostfix)) ||
                Defined(method, typeof(HarmonyFinalizer))) return true;
            return (method.Name == "Prefix" || method.Name == "Postfix" || method.Name == "Finalizer") &&
                (patchClass || Defined(method, typeof(HarmonyPatch)));
        }

        private static bool IsBehaviour(Type type)
        {
            try
            {
                for (Type parent = type.BaseType; parent != null; parent = parent.BaseType)
                    if (parent.FullName == "UnityEngine.MonoBehaviour") return true;
            }
            catch { }
            return false;
        }

        private static bool Defined(MemberInfo member, Type attribute)
        {
            try { return member.IsDefined(attribute, false); }
            catch { return false; }
        }

        private static bool ReferencesBepInEx(Assembly assembly)
        {
            try
            {
                foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
                    if (reference.Name == "BepInEx") return true;
            }
            catch { }
            return false;
        }

        // Mono inlines callees of up to 20 IL bytes by default. Such a callback may be compiled into an existing
        // Harmony wrapper and bypass its hook, so that wrapper is rebuilt; any larger callback is reached by call.
        private const int InlinableBytes = 32;

        // Callbacks registered before their mod was hooked. Rebuilding a wrapper costs as much as a hook, so it
        // is done only when an owned callback is small enough to have been inlined.
        private static void HookExistingHarmonyCallbacks(TargetAssembly only)
        {
            MethodInfo refresh = Hook(nameof(RefreshMarker));
            MethodBase[] originals;
            try { originals = Harmony.GetAllPatchedMethods().ToArray(); }
            catch { return; }
            foreach (MethodBase original in originals)
            {
                Patches patches;
                try { patches = Harmony.GetPatchInfo(original); }
                catch { continue; }
                if (patches == null) continue;
                var owned = new List<KeyValuePair<MethodInfo, TargetAssembly>>();
                foreach (Patch patch in patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Finalizers))
                {
                    MethodInfo callback = patch.PatchMethod;
                    Assembly assembly = callback?.DeclaringType?.Assembly;
                    if (assembly == null) continue;
                    TargetAssembly target;
                    lock (Gate) Targets.TryGetValue(assembly, out target);
                    if (target == null || only != null && target != only) continue;
                    owned.Add(new KeyValuePair<MethodInfo, TargetAssembly>(callback, target));
                }
                if (owned.Count == 0) continue;
                Enqueue(() =>
                {
                    bool rebuild = false;
                    foreach (var callback in owned)
                    {
                        if (EnsureInstrumented(callback.Key, callback.Value)) callback.Value.Patched++;
                        rebuild |= ILSize(callback.Key) <= InlinableBytes;
                    }
                    if (!rebuild) return;
                    installing = true;
                    try { harmony.Patch(original, postfix: new HarmonyMethod(refresh)); }
                    catch (Exception error)
                    {
                        EarlyProfiler.Log?.LogWarning("Could not refresh existing Harmony wrapper for " + original +
                            ": " + error.GetBaseException().Message);
                    }
                    finally { installing = false; }
                });
            }
        }

        private static int ILSize(MethodInfo method)
        {
            try { return method.GetMethodBody()?.GetILAsByteArray()?.Length ?? int.MaxValue; }
            catch { return int.MaxValue; }
        }

        private static void RefreshMarker() { }

        private static void InstallHarmonyObserver()
        {
            MethodInfo observer = Hook(nameof(ObserveHarmonyPatch));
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
                if (id < 0) return false;
                Methods[method] = id;
            }

            installing = true;
            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(EnterHook), finalizer: new HarmonyMethod(ExitHook));
                lock (Gate) target.Methods.Add(signature);
                return true;
            }
            catch (Exception error)
            {
                lock (Gate) Methods.TryRemove(method, out _);
                EarlyProfiler.Log?.LogWarning("Could not profile " + signature + ": " +
                    error.GetBaseException().Message);
                return false;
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
            __state = RuntimeBridge.Store.Enter(id, main);
        }

        private static Exception Exit(ScopeToken __state, Exception __exception)
        {
            if (__state.Active) RuntimeBridge.Store.Exit(__state, Stopwatch.GetTimestamp());
            return __exception;
        }

        private static MethodInfo Hook(string name) =>
            typeof(Instrumentation).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);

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
