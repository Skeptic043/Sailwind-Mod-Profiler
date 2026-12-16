using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindModProfiler.Runtime;
using UnityEngine;

namespace SailwindModProfiler
{
    internal sealed class SailCapture
    {
        private sealed class Provider
        {
            internal string Guid;
            internal string Name;
            internal FieldInfo AssetField;
            internal GameObject Prefab;
            internal string SailName;
            internal int Index;
            internal readonly HashSet<int> Fitted = new HashSet<int>();
            internal readonly HashSet<int> Active = new HashSet<int>();
            internal long FrameTicks;
            internal long Ticks;
            internal long FrameCalls;
            internal long Calls;
        }

        private static SailCapture current;
        private readonly Dictionary<int, Provider> providers = new Dictionary<int, Provider>();
        private readonly List<Provider> registrations = new List<Provider>();
        private readonly List<string> installed = new List<string>();
        private readonly SailWorkClock clock = new SailWorkClock();
        private PrefabsDirectory lastDirectory;
        private GameObject[] lastRegistry;
        private float nextRegistryCheck;

        internal static SailCapture Prepare()
        {
            var capture = new SailCapture();
            capture.FindRegistrations();
            if (capture.registrations.Count == 0) return capture;

            current = capture;
            capture.Queue(typeof(Sail), "Update", Type.EmptyTypes, nameof(BeginCallback), null, nameof(EndCallback));
            capture.Queue(typeof(Sail), "FixedUpdate", Type.EmptyTypes, nameof(BeginCallback), null, nameof(EndCallback));
            capture.Queue(typeof(Sail), nameof(Sail.SetInstalled), new[] { typeof(bool) }, null, nameof(ObserveFitting), null);
            return capture;
        }

        private void FindRegistrations()
        {
            MethodInfo start = AccessTools.DeclaredMethod(typeof(PrefabsDirectory), "Start", Type.EmptyTypes);
            FieldInfo registry = AccessTools.DeclaredField(typeof(PrefabsDirectory), nameof(PrefabsDirectory.sails));
            Patches patches = start == null ? null : Harmony.GetPatchInfo(start);
            if (patches == null || registry == null) return;
            var plugins = Chainloader.PluginInfos.Values.Where(plugin => plugin.Instance)
                .ToLookup(plugin => plugin.Instance.GetType().Assembly);

            foreach (Patch patch in patches.Prefixes.Concat(patches.Postfixes))
            {
                MethodInfo registrar = patch.PatchMethod;
                if (registrar?.DeclaringType == null) continue;
                var owners = plugins[registrar.DeclaringType.Assembly].ToArray();
                PluginInfo plugin = owners.FirstOrDefault(candidate => candidate.Metadata.GUID == patch.owner) ??
                    (owners.Length == 1 ? owners[0] : null);
                if (plugin == null || !Instrumentation.IsSelected(plugin.Metadata.GUID, plugin.Metadata.Name)) continue;
                try
                {
                    foreach (var registration in SailRegistration.DirectPrefabs(registrar, registry, typeof(GameObject)))
                        Add(plugin, registration.Key, registration.Value);
                    AddMoreSailsFactories(plugin, registrar);
                }
                catch (Exception error)
                {
                    EarlyProfiler.Log?.LogWarning("Could not inspect sail registration in " + plugin.Metadata.Name +
                        ": " + error.GetBaseException().Message);
                }
            }
        }

        private void Add(PluginInfo plugin, int index, FieldInfo field)
        {
            if (index < 0 || field?.FieldType != typeof(GameObject) || registrations.Any(item =>
                item.Index == index && item.AssetField.Equals(field) && item.Guid == plugin.Metadata.GUID)) return;
            registrations.Add(new Provider
            {
                Guid = plugin.Metadata.GUID, Name = plugin.Metadata.Name, AssetField = field, Index = index
            });
        }

        private void AddMoreSailsFactories(PluginInfo plugin, MethodInfo registrar)
        {
            // These registrars delegate to factories that retain the object inserted into the native array.
            const string root = "MoreSailwindSails.Sails.";
            if (plugin.Metadata.GUID != "com.august.moresailwindsails") return;
            string patchType = registrar.DeclaringType.FullName;
            if (patchType != root + "LooseFootedSpritsail.Patches.SpritsailRegistrationPatch" &&
                patchType != root + "FishermansStaysail.Patches.FishermansStaysailRegistrationPatch" &&
                patchType != root + "FishermansFlyingSail.Patches.FishermansFlyingSailRegistrationPatch") return;
            Assembly assembly = registrar.DeclaringType.Assembly;
            foreach (CodeInstruction instruction in PatchProcessor.GetOriginalInstructions(registrar))
            {
                if (instruction.opcode != OpCodes.Call || !(instruction.operand is MethodInfo call) ||
                    call.Name != "Register" || call.DeclaringType?.Assembly != assembly) continue;
                Type factory = call.DeclaringType;
                FieldInfo index = AccessTools.DeclaredField(factory, "PrefabIndex");
                if (index?.IsLiteral == true && index.GetRawConstantValue() is int slot)
                    Add(plugin, slot, AccessTools.DeclaredField(factory, "prefab"));
            }
        }

        private void Queue(Type type, string name, Type[] args, string prefix, string postfix, string finalizer)
        {
            MethodInfo method = AccessTools.DeclaredMethod(type, name, args);
            if (method == null || method.IsStatic || method.ReturnType != typeof(void)) return;
            Instrumentation.QueueCapturePatch(method, Hook(prefix, Priority.First), Hook(postfix, Priority.Last),
                Hook(finalizer, Priority.Last), installed.Add);
        }

        private static HarmonyMethod Hook(string name, int priority) => name == null ? null :
            new HarmonyMethod(AccessTools.DeclaredMethod(typeof(SailCapture), name), priority);

        internal void ObserveExisting()
        {
            if (registrations.Count == 0 || Failure != null) return;
            try
            {
                PrefabsDirectory directory = PrefabsDirectory.instance;
                if (!directory || directory.sails == null) return;
                if (directory == lastDirectory && ReferenceEquals(directory.sails, lastRegistry) && providers.Count > 0)
                    return;
                lastDirectory = directory;
                lastRegistry = directory.sails;
                providers.Clear();
                var ambiguous = new HashSet<int>();
                foreach (Provider item in registrations)
                {
                    if (!(item.AssetField.GetValue(null) is GameObject prefab) || !prefab) continue;
                    Sail sail = prefab.GetComponent<Sail>();
                    if (!sail || sail.prefabIndex != item.Index || item.Index >= lastRegistry.Length ||
                        lastRegistry[item.Index] != prefab) continue;
                    item.Prefab = prefab;
                    item.SailName = sail.sailName;
                    if (ambiguous.Contains(item.Index)) continue;
                    if (!providers.TryGetValue(item.Index, out Provider existing)) providers.Add(item.Index, item);
                    else if (existing.Guid != item.Guid)
                    {
                        providers.Remove(item.Index);
                        ambiguous.Add(item.Index);
                    }
                }
                if (providers.Count > 0)
                    foreach (Sail sail in Resources.FindObjectsOfTypeAll<Sail>()) Observe(sail);
            }
            catch (Exception error) { StopObserving(error); }
        }

        private Provider Observe(Sail sail)
        {
            if (!providers.TryGetValue(sail.prefabIndex, out Provider provider) || !sail.shipRigidbody ||
                !sail.IsInstalled() || !sail.gameObject.scene.IsValid()) return null;
            PrefabsDirectory directory = PrefabsDirectory.instance;
            GameObject[] registry = directory ? directory.sails : null;
            if (registry == null || sail.prefabIndex >= registry.Length || registry[sail.prefabIndex] != provider.Prefab ||
                !string.Equals(provider.SailName, sail.sailName, StringComparison.Ordinal)) return null;
            int instance = sail.GetInstanceID();
            provider.Fitted.Add(instance);
            if (sail.isActiveAndEnabled) provider.Active.Add(instance);
            return provider;
        }

        private static void ObserveFitting(Sail __instance, bool __0)
        {
            if (__0 && RuntimeBridge.Capturing && Thread.CurrentThread.ManagedThreadId == RuntimeBridge.MainThreadId)
                current?.TryObserve(__instance);
        }

        private Provider TryObserve(Sail sail)
        {
            try { return Observe(sail); }
            catch (Exception error)
            {
                StopObserving(error);
                return null;
            }
        }

        private void StopObserving(Exception error)
        {
            Failure = error.GetBaseException().Message;
            Release();
        }

        internal string Failure { get; private set; }

        private static void BeginCallback(Sail __instance, out Provider __state)
        {
            __state = null;
            SailCapture capture = current;
            if (capture == null || !RuntimeBridge.Capturing ||
                Thread.CurrentThread.ManagedThreadId != RuntimeBridge.MainThreadId) return;
            Provider provider = capture.TryObserve(__instance);
            if (provider != null && capture.clock.Enter(RuntimeBridge.Store, Stopwatch.GetTimestamp())) __state = provider;
        }

        private static Exception EndCallback(Provider __state, Exception __exception)
        {
            if (__state != null && current != null)
            {
                __state.FrameTicks += current.clock.Exit(RuntimeBridge.Store, Stopwatch.GetTimestamp());
                __state.FrameCalls++;
            }
            return __exception;
        }

        internal void EndFrame()
        {
            foreach (Provider provider in registrations)
            {
                provider.Ticks += provider.FrameTicks;
                provider.Calls += provider.FrameCalls;
                provider.FrameTicks = 0;
                provider.FrameCalls = 0;
            }
            if (Time.unscaledTime < nextRegistryCheck) return;
            nextRegistryCheck = Time.unscaledTime + 1f;
            ObserveExisting();
        }

        internal static void Release() => current = null;

        internal string Text()
        {
            var text = new StringBuilder();
            text.AppendLine().AppendLine("FITTED MOD SAILS AND GAME-SIDE CALLBACK TIME");
            text.AppendLine("Only sails with a verified prefab registration are listed. Installed hooks: " +
                (installed.Count == 0 ? "none" : string.Join(", ", installed)));
            text.AppendLine("Times cover Sail.Update and Sail.FixedUpdate on identified sails, excluding separately timed mod calls.");
            text.AppendLine("Shared cloth simulation, rendering and other unassigned engine work remain in whole-frame time.");
            if (Failure != null) text.AppendLine("Sail coverage stopped early: " + Failure);
            Provider[] fitted = registrations.Where(item => item.Fitted.Count > 0).ToArray();
            if (fitted.Length == 0) text.AppendLine("No fitted sail with a verified provider was observed.");
            foreach (Provider provider in fitted)
            {
                text.AppendFormat(CultureInfo.InvariantCulture, "  {0} — {1} [{2}]: {3} fitted, {4} active during capture",
                    provider.Name, provider.SailName, provider.Index, provider.Fitted.Count, provider.Active.Count);
                if (provider.Calls > 0)
                    text.AppendFormat(CultureInfo.InvariantCulture, ", {0:0.000} ms/frame across {1} timed game calls",
                        MillisecondsPerFrame(provider), provider.Calls);
                else
                    text.Append(", no game-side timings");
                text.AppendLine();
            }
            return text.ToString();
        }

        internal string Json(Func<string, string> escape)
        {
            var json = new StringBuilder("{\"type\":\"sail_attribution\",\"hooks\":[");
            for (int i = 0; i < installed.Count; i++)
            {
                if (i > 0) json.Append(',');
                json.Append('"').Append(escape(installed[i])).Append('"');
            }
            json.Append("],\"error\":").Append(Failure == null ? "null" : "\"" + escape(Failure) + "\"")
                .Append(",\"sails\":[");
            bool comma = false;
            foreach (Provider provider in registrations.Where(item => item.Fitted.Count > 0))
            {
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"guid\":\"").Append(escape(provider.Guid))
                    .Append("\",\"name\":\"").Append(escape(provider.Name))
                    .Append("\",\"sail\":\"").Append(escape(provider.SailName))
                    .Append("\",\"prefab_index\":").Append(provider.Index)
                    .Append(",\"fitted_instances\":").Append(provider.Fitted.Count)
                    .Append(",\"active_instances\":").Append(provider.Active.Count)
                    .Append(",\"game_calls\":").Append(provider.Calls)
                    .Append(",\"game_ms_per_frame\":").Append(provider.Calls == 0 ? "null" :
                        MillisecondsPerFrame(provider).ToString("0.######", CultureInfo.InvariantCulture))
                    .Append('}');
            }
            return json.Append("]}").ToString();
        }

        private static double MillisecondsPerFrame(Provider provider) =>
            provider.Ticks * 1000d / Stopwatch.Frequency / Math.Max(1, RuntimeBridge.Store.CountedFrames);
    }
}
