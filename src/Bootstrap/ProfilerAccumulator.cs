using System;
using System.Collections.Generic;
using System.Threading;

namespace SailwindModProfiler.Runtime
{
    internal readonly struct ScopeToken
    {
        internal ScopeToken(bool active, int method, int plugin, long started, bool pluginOutermost,
            bool ownedOutermost, bool mainThread, int generation)
        {
            Active = active;
            MainThread = mainThread;
            Generation = generation;
            Method = method;
            Plugin = plugin;
            Started = started;
            PluginOutermost = pluginOutermost;
            OwnedOutermost = ownedOutermost;
        }

        internal bool Active { get; }
        internal int Method { get; }
        internal int Plugin { get; }
        internal long Started { get; }
        internal bool PluginOutermost { get; }
        internal bool OwnedOutermost { get; }
        internal bool MainThread { get; }
        internal int Generation { get; }
    }

    internal readonly struct MetricSnapshot
    {
        internal MetricSnapshot(long calls, long ticks, long maximum)
        {
            Calls = calls;
            Ticks = ticks;
            Maximum = maximum;
        }

        internal long Calls { get; }
        internal long Ticks { get; }
        internal long Maximum { get; }
    }

    internal sealed class FrameCapture
    {
        internal FrameCapture(int frame, MetricSnapshot[] methods, MetricSnapshot[] plugins,
            int[] methodPlugins, string[] methodNames, string[] pluginGuids, string[] pluginNames,
            long ownedTicks, bool[] unhooked = null)
        {
            Unhooked = unhooked ?? new bool[methods.Length];
            Frame = frame;
            Methods = methods;
            Plugins = plugins;
            MethodPlugins = methodPlugins;
            MethodNames = methodNames;
            PluginGuids = pluginGuids;
            PluginNames = pluginNames;
            OwnedTicks = ownedTicks;
        }

        internal int Frame { get; }
        internal MetricSnapshot[] Methods { get; }
        internal MetricSnapshot[] Plugins { get; }
        internal int[] MethodPlugins { get; }
        internal string[] MethodNames { get; }
        internal string[] PluginGuids { get; }
        internal string[] PluginNames { get; }
        internal long OwnedTicks { get; }
        internal bool[] Unhooked { get; }
    }

    internal sealed class ProfilerAccumulator
    {
        private struct Counter
        {
            internal long Calls;
            internal long Ticks;
            internal long Maximum;
        }

        private sealed class ThreadState
        {
            internal ProfilerAccumulator Owner;
            internal int[] PluginDepth;
            internal int OwnedDepth;
            internal int Generation;
        }

        [ThreadStatic] private static ThreadState threadState;

        private readonly object registrationGate = new object();
        private readonly int[] methodPlugins;
        private readonly string[] methodNames;
        private readonly string[] pluginGuids;
        private readonly string[] pluginNames;
        private readonly Counter[] frameMethods;
        private readonly Counter[] framePlugins;
        private readonly Counter[] sessionMethods;
        private readonly Counter[] sessionPlugins;
        private readonly Counter[] backgroundMethods;
        private readonly Counter[] backgroundPlugins;
        private readonly bool[] unhooked;
        private readonly long[] rateBaseline;
        private long rateCheckedAt;
        private int methodCount;
        private int pluginCount;
        private long frameOwnedTicks;
        private long sessionOwnedTicks;
        private long backgroundOwnedTicks;
        private volatile bool capturing;
        // A call still running when a new capture starts belongs to the old one: its exit is ignored and
        // each thread's nesting depth starts fresh.
        private volatile int generation;

        internal ProfilerAccumulator(int methodCapacity = 16384, int pluginCapacity = 64)
        {
            if (methodCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(methodCapacity));
            if (pluginCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(pluginCapacity));
            methodPlugins = new int[methodCapacity];
            methodNames = new string[methodCapacity];
            pluginGuids = new string[pluginCapacity];
            pluginNames = new string[pluginCapacity];
            frameMethods = new Counter[methodCapacity];
            framePlugins = new Counter[pluginCapacity];
            sessionMethods = new Counter[methodCapacity];
            sessionPlugins = new Counter[pluginCapacity];
            backgroundMethods = new Counter[methodCapacity];
            backgroundPlugins = new Counter[pluginCapacity];
            unhooked = new bool[methodCapacity];
            rateBaseline = new long[methodCapacity];
        }

        internal int RegisterPlugin(string guid, string name)
        {
            lock (registrationGate)
            {
                for (int i = 0; i < pluginCount; i++)
                    if (string.Equals(pluginGuids[i], guid, StringComparison.OrdinalIgnoreCase)) return i;
                if (pluginCount >= pluginGuids.Length) throw new InvalidOperationException("Plugin capacity exceeded.");
                int id = pluginCount++;
                pluginGuids[id] = guid;
                pluginNames[id] = name;
                return id;
            }
        }

        internal int RegisterMethod(int plugin, string name)
        {
            lock (registrationGate)
            {
                if (plugin < 0 || plugin >= pluginCount) throw new ArgumentOutOfRangeException(nameof(plugin));
                for (int i = 0; i < methodCount; i++)
                    if (methodPlugins[i] == plugin && methodNames[i] == name) return i;
                if (methodCount >= methodNames.Length) throw new InvalidOperationException("Method capacity exceeded.");
                int id = methodCount++;
                methodPlugins[id] = plugin;
                methodNames[id] = name;
                return id;
            }
        }

        internal void SetCapturing(bool value) => capturing = value;

        internal void ResetSession()
        {
            capturing = false;
            Interlocked.Increment(ref generation);
            for (int i = 0; i < methodCount; i++)
            {
                Drain(ref frameMethods[i]);
                Drain(ref sessionMethods[i]);
                Drain(ref backgroundMethods[i]);
                rateBaseline[i] = 0;
            }
            for (int i = 0; i < pluginCount; i++)
            {
                Drain(ref framePlugins[i]);
                Drain(ref sessionPlugins[i]);
                Drain(ref backgroundPlugins[i]);
            }
            Interlocked.Exchange(ref frameOwnedTicks, 0);
            Interlocked.Exchange(ref sessionOwnedTicks, 0);
            Interlocked.Exchange(ref backgroundOwnedTicks, 0);
            rateCheckedAt = 0;
        }

        internal ScopeToken Enter(int method, long now, bool mainThread)
        {
            if (!capturing || method < 0 || method >= methodCount || unhooked[method]) return default;
            int plugin = methodPlugins[method];
            ThreadState state = State();
            bool pluginOutermost = state.PluginDepth[plugin]++ == 0;
            bool ownedOutermost = state.OwnedDepth++ == 0;
            return new ScopeToken(true, method, plugin, now, pluginOutermost, ownedOutermost, mainThread,
                state.Generation);
        }

        internal void Exit(ScopeToken token, long now, int frame)
        {
            if (!token.Active || token.Generation != generation) return;
            ThreadState state = State();
            if (state.PluginDepth[token.Plugin] > 0) state.PluginDepth[token.Plugin]--;
            if (state.OwnedDepth > 0) state.OwnedDepth--;
            if (!capturing) return;
            long elapsed = Math.Max(0, now - token.Started);
            if (!token.MainThread)
            {
                Add(ref backgroundMethods[token.Method], elapsed);
                if (token.PluginOutermost) Add(ref backgroundPlugins[token.Plugin], elapsed);
                if (token.OwnedOutermost) Interlocked.Add(ref backgroundOwnedTicks, elapsed);
                return;
            }
            Add(ref sessionMethods[token.Method], elapsed);
            if (frame >= 0) Add(ref frameMethods[token.Method], elapsed);
            if (token.PluginOutermost)
            {
                Add(ref sessionPlugins[token.Plugin], elapsed);
                if (frame >= 0) Add(ref framePlugins[token.Plugin], elapsed);
            }
            if (token.OwnedOutermost)
            {
                Interlocked.Add(ref sessionOwnedTicks, elapsed);
                if (frame >= 0) Interlocked.Add(ref frameOwnedTicks, elapsed);
            }
        }

        // Called once per frame on the main thread. A method called at per-sample rates costs more to time
        // than to run, so it is offered for unhooking and its callers absorb its time instead.
        internal int[] TakeHighFrequency(long now, long frequency, double callsPerSecond)
        {
            if (!capturing) return Array.Empty<int>();
            int count = methodCount;
            if (rateCheckedAt == 0)
            {
                for (int i = 0; i < count; i++) rateBaseline[i] = TotalCalls(i);
                rateCheckedAt = now;
                return Array.Empty<int>();
            }
            double seconds = (now - rateCheckedAt) / (double)frequency;
            if (seconds < 0.5) return Array.Empty<int>();
            var found = new List<int>();
            for (int i = 0; i < count; i++)
            {
                long calls = TotalCalls(i);
                if (!unhooked[i] && (calls - rateBaseline[i]) / seconds > callsPerSecond) found.Add(i);
                rateBaseline[i] = calls;
            }
            rateCheckedAt = now;
            return found.ToArray();
        }

        internal void MarkUnhooked(int method) => unhooked[method] = true;

        private long TotalCalls(int method) =>
            Interlocked.Read(ref sessionMethods[method].Calls) + Interlocked.Read(ref backgroundMethods[method].Calls);

        internal FrameCapture DrainFrame(int frame)
        {
            var methods = new MetricSnapshot[methodCount];
            for (int i = 0; i < methods.Length; i++) methods[i] = Drain(ref frameMethods[i]);
            var plugins = new MetricSnapshot[pluginCount];
            for (int i = 0; i < plugins.Length; i++) plugins[i] = Drain(ref framePlugins[i]);
            var names = new string[methodCount];
            var owners = new int[methodCount];
            Array.Copy(methodPlugins, owners, methodCount);
            Array.Copy(methodNames, names, methodCount);
            var guids = new string[pluginCount];
            var display = new string[pluginCount];
            Array.Copy(pluginGuids, guids, pluginCount);
            Array.Copy(pluginNames, display, pluginCount);
            var removed = new bool[methodCount];
            Array.Copy(unhooked, removed, methodCount);
            return new FrameCapture(frame, methods, plugins, owners, names, guids, display,
                Interlocked.Exchange(ref frameOwnedTicks, 0), removed);
        }

        internal FrameCapture SnapshotSession() =>
            Snapshot(sessionMethods, sessionPlugins, Interlocked.Read(ref sessionOwnedTicks));

        internal FrameCapture SnapshotBackground() =>
            Snapshot(backgroundMethods, backgroundPlugins, Interlocked.Read(ref backgroundOwnedTicks));

        private FrameCapture Snapshot(Counter[] methodCounters, Counter[] pluginCounters, long ownedTicks)
        {
            var methods = new MetricSnapshot[methodCount];
            for (int i = 0; i < methods.Length; i++) methods[i] = Read(ref methodCounters[i]);
            var plugins = new MetricSnapshot[pluginCount];
            for (int i = 0; i < plugins.Length; i++) plugins[i] = Read(ref pluginCounters[i]);
            var names = new string[methodCount];
            var owners = new int[methodCount];
            var guids = new string[pluginCount];
            var display = new string[pluginCount];
            Array.Copy(methodPlugins, owners, methodCount);
            Array.Copy(methodNames, names, methodCount);
            Array.Copy(pluginGuids, guids, pluginCount);
            Array.Copy(pluginNames, display, pluginCount);
            var removed = new bool[methodCount];
            Array.Copy(unhooked, removed, methodCount);
            return new FrameCapture(-1, methods, plugins, owners, names, guids, display, ownedTicks, removed);
        }

        private ThreadState State()
        {
            int current = generation;
            if (threadState == null || !ReferenceEquals(threadState.Owner, this) || threadState.Generation != current)
                threadState = new ThreadState
                {
                    Owner = this,
                    PluginDepth = new int[pluginGuids.Length],
                    Generation = current
                };
            return threadState;
        }

        private static void Add(ref Counter counter, long elapsed)
        {
            Interlocked.Increment(ref counter.Calls);
            Interlocked.Add(ref counter.Ticks, elapsed);
            long seen;
            do
            {
                seen = Interlocked.Read(ref counter.Maximum);
                if (seen >= elapsed) break;
            } while (Interlocked.CompareExchange(ref counter.Maximum, elapsed, seen) != seen);
        }

        private static MetricSnapshot Drain(ref Counter counter) => new MetricSnapshot(
            Interlocked.Exchange(ref counter.Calls, 0),
            Interlocked.Exchange(ref counter.Ticks, 0),
            Interlocked.Exchange(ref counter.Maximum, 0));

        private static MetricSnapshot Read(ref Counter counter) => new MetricSnapshot(
            Interlocked.Read(ref counter.Calls), Interlocked.Read(ref counter.Ticks),
            Interlocked.Read(ref counter.Maximum));
    }
}
