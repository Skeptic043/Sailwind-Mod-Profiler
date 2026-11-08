using System;
using System.Threading;

namespace SailwindModProfiler.Runtime
{
    internal readonly struct ScopeToken
    {
        internal ScopeToken(bool active, int method, int plugin, long started, bool pluginOutermost,
            bool ownedOutermost)
        {
            Active = active;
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
            string[] methodNames, string[] pluginGuids, string[] pluginNames, long ownedTicks)
        {
            Frame = frame;
            Methods = methods;
            Plugins = plugins;
            MethodNames = methodNames;
            PluginGuids = pluginGuids;
            PluginNames = pluginNames;
            OwnedTicks = ownedTicks;
        }

        internal int Frame { get; }
        internal MetricSnapshot[] Methods { get; }
        internal MetricSnapshot[] Plugins { get; }
        internal string[] MethodNames { get; }
        internal string[] PluginGuids { get; }
        internal string[] PluginNames { get; }
        internal long OwnedTicks { get; }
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
        private int methodCount;
        private int pluginCount;
        private long frameOwnedTicks;
        private long sessionOwnedTicks;
        private volatile bool capturing;

        internal ProfilerAccumulator(int methodCapacity = 4096, int pluginCapacity = 64)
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
            for (int i = 0; i < methodCount; i++)
            {
                Drain(ref frameMethods[i]);
                Drain(ref sessionMethods[i]);
            }
            for (int i = 0; i < pluginCount; i++)
            {
                Drain(ref framePlugins[i]);
                Drain(ref sessionPlugins[i]);
            }
            Interlocked.Exchange(ref frameOwnedTicks, 0);
            Interlocked.Exchange(ref sessionOwnedTicks, 0);
        }

        internal ScopeToken Enter(int method, long now, int threadId, int frame)
        {
            if (!capturing || method < 0 || method >= methodCount) return default;
            int plugin = methodPlugins[method];
            ThreadState state = State();
            bool pluginOutermost = state.PluginDepth[plugin]++ == 0;
            bool ownedOutermost = state.OwnedDepth++ == 0;
            return new ScopeToken(true, method, plugin, now, pluginOutermost, ownedOutermost);
        }

        internal void Exit(ScopeToken token, long now, int threadId, int frame)
        {
            if (!token.Active) return;
            ThreadState state = State();
            if (state.PluginDepth[token.Plugin] > 0) state.PluginDepth[token.Plugin]--;
            if (state.OwnedDepth > 0) state.OwnedDepth--;
            long elapsed = Math.Max(0, now - token.Started);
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

        internal FrameCapture DrainFrame(int frame)
        {
            var methods = new MetricSnapshot[methodCount];
            for (int i = 0; i < methods.Length; i++) methods[i] = Drain(ref frameMethods[i]);
            var plugins = new MetricSnapshot[pluginCount];
            for (int i = 0; i < plugins.Length; i++) plugins[i] = Drain(ref framePlugins[i]);
            var names = new string[methodCount];
            Array.Copy(methodNames, names, methodCount);
            var guids = new string[pluginCount];
            var display = new string[pluginCount];
            Array.Copy(pluginGuids, guids, pluginCount);
            Array.Copy(pluginNames, display, pluginCount);
            return new FrameCapture(frame, methods, plugins, names, guids, display,
                Interlocked.Exchange(ref frameOwnedTicks, 0));
        }

        internal FrameCapture SnapshotSession()
        {
            var methods = new MetricSnapshot[methodCount];
            for (int i = 0; i < methods.Length; i++) methods[i] = Read(ref sessionMethods[i]);
            var plugins = new MetricSnapshot[pluginCount];
            for (int i = 0; i < plugins.Length; i++) plugins[i] = Read(ref sessionPlugins[i]);
            var names = new string[methodCount];
            var guids = new string[pluginCount];
            var display = new string[pluginCount];
            Array.Copy(methodNames, names, methodCount);
            Array.Copy(pluginGuids, guids, pluginCount);
            Array.Copy(pluginNames, display, pluginCount);
            return new FrameCapture(-1, methods, plugins, names, guids, display,
                Interlocked.Read(ref sessionOwnedTicks));
        }

        private ThreadState State()
        {
            if (threadState == null || !ReferenceEquals(threadState.Owner, this))
                threadState = new ThreadState { Owner = this, PluginDepth = new int[pluginGuids.Length] };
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
