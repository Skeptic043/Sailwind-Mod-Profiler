using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SailwindModProfiler.Runtime
{
    internal readonly struct ScopeToken
    {
        internal ScopeToken(bool active, bool timed, int method, int plugin, long started, bool pluginOutermost,
            bool ownedOutermost, bool mainThread, int generation, int weight, long timedMark, long skippedMark)
        {
            Active = active;
            Timed = timed;
            MainThread = mainThread;
            Generation = generation;
            Method = method;
            Plugin = plugin;
            Started = started;
            PluginOutermost = pluginOutermost;
            OwnedOutermost = ownedOutermost;
            Weight = weight;
            TimedMark = timedMark;
            SkippedMark = skippedMark;
        }

        // Active calls hold their place in the nesting; only timed ones are recorded.
        internal bool Active { get; }
        internal bool Timed { get; }
        internal int Method { get; }
        internal int Plugin { get; }
        internal long Started { get; }
        internal bool PluginOutermost { get; }
        internal bool OwnedOutermost { get; }
        internal bool MainThread { get; }
        internal int Generation { get; }
        internal int Weight { get; }
        // The thread's hook counts when this call began, so its exit knows how many hooks ran inside it.
        internal long TimedMark { get; }
        internal long SkippedMark { get; }
    }

    // What one timing hook costs, measured in the game at the start of each capture. Inner is the part that
    // falls between a timed call's two clock reads and so inflates its recorded time. Timed and untimed are
    // everything the hook adds to a call that is timed or skipped by the sampler, which is what each hook
    // nested inside a timed call adds to it. All are in Stopwatch ticks.
    internal readonly struct HookCost
    {
        internal HookCost(double inner, double timed, double untimed)
        {
            Inner = Math.Max(0, inner);
            Timed = Math.Max(0, timed);
            Untimed = Math.Max(0, untimed);
        }

        internal double Inner { get; }
        internal double Timed { get; }
        internal double Untimed { get; }
        internal bool Measured => Timed > 0;

        // The hooks' share of one timed call's recorded time: its own and every hook that ran inside it.
        internal double Within(long nestedTimed, long nestedSkipped) =>
            Measured ? Inner + nestedTimed * Timed + nestedSkipped * Untimed : 0;
    }

    internal readonly struct MetricSnapshot
    {
        internal MetricSnapshot(long calls, long ticks, long maximum, long invocations, long sampledInvocations,
            long samples, long extraTicks, long extraCalls, double overhead)
        {
            Calls = calls;
            Ticks = ticks;
            Maximum = maximum;
            Invocations = invocations;
            SampledInvocations = sampledInvocations;
            Samples = samples;
            EstimatedTicks = ticks + extraTicks;
            EstimatedCalls = calls + extraCalls;
            Overhead = overhead;
        }

        internal long Calls { get; }
        internal long Ticks { get; }
        internal long Maximum { get; }
        internal long Invocations { get; }
        internal long SampledInvocations { get; }
        internal long Samples { get; }
        // Observed time plus the weighted share of calls the sampler skipped, and the calls that stands for.
        internal long EstimatedTicks { get; }
        internal long EstimatedCalls { get; }
        // The hooks' share of EstimatedTicks.
        internal double Overhead { get; }
        internal double NetTicks => Math.Max(0, EstimatedTicks - Overhead);
    }

    internal sealed class CaptureSnapshot
    {
        internal CaptureSnapshot(MetricSnapshot[] methods, MetricSnapshot[] plugins, int[] methodPlugins,
            string[] methodNames, string[] pluginGuids, string[] pluginNames, long ownedTicks, HookCost cost)
        {
            Methods = methods;
            Plugins = plugins;
            MethodPlugins = methodPlugins;
            MethodNames = methodNames;
            PluginGuids = pluginGuids;
            PluginNames = pluginNames;
            OwnedTicks = ownedTicks;
            Cost = cost;
            SampledMethodsByPlugin = new int[plugins.Length];
            for (int i = 0; i < methods.Length; i++)
                if (methods[i].SampledInvocations != 0) SampledMethodsByPlugin[methodPlugins[i]]++;
        }

        internal MetricSnapshot[] Methods { get; }
        internal MetricSnapshot[] Plugins { get; }
        internal int[] MethodPlugins { get; }
        internal string[] MethodNames { get; }
        internal string[] PluginGuids { get; }
        internal string[] PluginNames { get; }
        internal long OwnedTicks { get; }
        internal HookCost Cost { get; }
        internal int[] SampledMethodsByPlugin { get; }

        // A method's time with skipped calls estimated and the hooks' share removed.
        internal double NetTicks(int method) => Methods[method].NetTicks;
    }

    // A frame that took much longer than the capture's usual frame, with the measured mod work inside it.
    internal sealed class SlowFrame
    {
        internal int Frame;
        // When the frame started, counted from the start of the capture's first counted frame.
        internal long StartTicks;
        internal long Ticks;
        // The middle length of the frames just before and after this one, which a stutter is judged against.
        internal long UsualTicks;
        // Position among the capture's counted frames.
        internal int Index;
        // The frame's game phase, or zero when it was not recorded.
        internal long GamePhaseTicks;
        internal long OwnedTicks;
        internal int Collections;
        internal int[] Plugins;
        internal long[] PluginTicks;
        internal int[] Methods;
        internal long[] MethodTicks;
    }

    // Durations in quarter-millisecond buckets; the last bucket holds everything from 250 ms up.
    internal sealed class Durations
    {
        internal long Count;
        internal long TotalTicks;
        internal long MaximumTicks;
        internal long BucketTicks;
        internal int[] Histogram;

        internal Durations(long bucketTicks)
        {
            BucketTicks = bucketTicks;
            Histogram = new int[1001];
        }

        internal void Add(long ticks)
        {
            Count++;
            TotalTicks += ticks;
            if (ticks > MaximumTicks) MaximumTicks = ticks;
            Histogram[(int)Math.Min(Histogram.Length - 1, ticks / BucketTicks)]++;
        }

        internal void Clear()
        {
            Count = 0;
            TotalTicks = 0;
            MaximumTicks = 0;
            Array.Clear(Histogram, 0, Histogram.Length);
        }

        internal Durations Copy()
        {
            var copy = new Durations(BucketTicks)
            {
                Count = Count,
                TotalTicks = TotalTicks,
                MaximumTicks = MaximumTicks
            };
            Array.Copy(Histogram, copy.Histogram, Histogram.Length);
            return copy;
        }

        internal long Percentile(double fraction)
        {
            if (Count == 0) return 0;
            long target = Math.Max(1, (long)Math.Ceiling(fraction * Count));
            long seen = 0;
            for (int i = 0; i < Histogram.Length; i++)
            {
                seen += Histogram[i];
                if (seen >= target) return Math.Min(MaximumTicks, (i + 1) * BucketTicks);
            }
            return MaximumTicks;
        }
    }

    internal enum TimelineCause
    {
        None,
        GameOrRender,
        GarbageCollection,
        Mod
    }

    internal struct TimelineBucket
    {
        internal int StartFrame;
        internal int EndFrame;
        internal long StartTicks;
        internal long EndTicks;
        internal long AverageTicks;
        internal long PeakTicks;
        internal TimelineCause StutterCause;
        internal int CulpritPlugin;
        internal long StutterTicks;
    }

    internal sealed class FrameStats
    {
        internal long Frames;
        internal long TotalTicks;
        internal long MaximumTicks;
        internal long OwnedTicks;
        internal int Collections;
        internal Durations FrameTimes;
        // The main thread's physics, script and animation work in each frame, up to the end of LateUpdate.
        // Rendering and waiting for the graphics card come after it, so this follows CPU-side cost.
        internal Durations GamePhase;
        // For the owned and per-plugin totals: the estimated time of sampled calls not nested in other hooked
        // work, and the hooks' share of the total, which the net figures remove.
        internal long OwnedExtraTicks;
        internal double OwnedOverhead;
        // Indexed by plugin id: time inside counted frames, the worst single frame of timed calls, frames with
        // any call, and every call of the plugin's hooked methods, timed or not, nested or not.
        internal long[] PluginTicks;
        internal long[] PluginExtraTicks;
        internal double[] PluginOverhead;
        internal long[] PluginWorstTicks;
        internal int[] PluginFrames;
        internal long[] PluginInvocations;
        // Frames longer than StutterMultiplier times the frames around them, in the order they happened.
        internal SlowFrame[] Stutters;
        internal long MedianTicks;
        // The lowest and highest average frame among the capture's four quarters, by frame count; zero when the
        // capture is too short to split.
        internal long QuarterLowTicks;
        internal long QuarterHighTicks;
        internal double StutterMultiplier;
        // Stutters seen after the record limit was reached; they count in totals but have no details.
        internal int UnrecordedStutters;
        // Post-capture timeline buckets across the run, computed once when the capture ends.
        internal TimelineBucket[] Timeline = new TimelineBucket[0];

        internal long Percentile(double fraction) => FrameTimes.Percentile(fraction);

        internal double NetPluginTicks(int plugin) =>
            Math.Max(0, PluginTicks[plugin] + PluginExtraTicks[plugin] - PluginOverhead[plugin]);

        internal double NetOwnedTicks() => Math.Max(0, OwnedTicks + OwnedExtraTicks - OwnedOverhead);
    }

    internal sealed class ProfilerAccumulator
    {
        private const int SlowFrameMethods = 5;
        private const int SlowFramePlugins = 5;
        // A stutter is judged against the frames on both sides of it, so a lasting slowdown, such as moving
        // somewhere heavier, is not a run of stutters. The frames after it are only known later, so a frame is
        // kept when it is over the multiplier times the shortest of the frames before it. That never misses a
        // stutter: at most half of the frames it is judged against come after it, so the shortest frame before it
        // is never longer than their middle length. The first frames are all kept.
        private const int CandidateLimit = 5000;
        private const int Neighbours = 30;

        private struct Counter
        {
            internal long Calls;
            internal long Ticks;
            internal long Maximum;
            internal long Invocations;
            internal long SampledInvocations;
            internal long Samples;
            internal long ExtraTicks;
            internal long ExtraCalls;
            internal double Overhead;
        }

        private sealed class ThreadState
        {
            internal ProfilerAccumulator Owner;
            internal int[] PluginDepth;
            internal int OwnedDepth;
            internal int Generation;
            internal uint RandomState;
            internal long TimedHooks;
            internal long SkippedHooks;

            internal bool SelectSample(int mask)
            {
                uint state = RandomState;
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                RandomState = state;
                return (state & (uint)mask) == 0;
            }
        }

        [ThreadStatic] private static ThreadState threadState;

        private readonly object registrationGate = new object();
        private readonly Dictionary<string, int> methodIds = new Dictionary<string, int>();
        private readonly int[] methodPlugins;
        private readonly string[] methodNames;
        private readonly string[] pluginGuids;
        private readonly string[] pluginNames;
        // Main-thread counters are written and read only on the main thread, so they need no interlocking.
        private readonly Counter[] sessionMethods;
        private readonly Counter[] sessionPlugins;
        private readonly Counter[] backgroundMethods;
        private readonly Counter[] backgroundPlugins;
        private readonly int[] samplingMasks;
        private readonly long[] rateBaseline;
        // Work in the frame that is still running. Only touched entries are visited when it ends.
        private readonly long[] frameMethodTicks;
        private readonly long[] framePluginTicks;
        private readonly long[] framePluginExtraTicks;
        private readonly double[] framePluginOverhead;
        private readonly bool[] methodTouched;
        private readonly bool[] pluginTouched;
        private readonly int[] touchedMethods;
        private readonly int[] touchedPlugins;
        private int touchedMethodCount;
        private int touchedPluginCount;
        private long frameOwnedTicks;
        private long frameOwnedExtraTicks;
        private double frameOwnedOverhead;
        private long frameStart;
        private bool frameOpen;
        private long frameOwnedTotal;
        private long frameOwnedExtraTotal;
        private double frameOwnedOverheadTotal;
        private int collections;
        private readonly Durations frameTimes;
        private readonly Durations gamePhase;
        private readonly long[] pluginFrameTicks;
        private readonly long[] pluginFrameExtraTicks;
        private readonly double[] pluginFrameOverhead;
        private readonly long[] pluginFrameInvocations;
        private readonly long[] pluginWorstTicks;
        private readonly int[] pluginFrames;
        private readonly List<SlowFrame> candidates = new List<SlowFrame>();
        // Every counted frame's length, in order, for judging stutters against their neighbours.
        private readonly List<long> frameLengths = new List<long>();
        private readonly long[] window = new long[2 * Neighbours];
        // Stutters judged for the frames recorded so far; a stopped capture is snapshotted several times.
        private int judgedFrames = -1;
        private SlowFrame[] judgedStutters = new SlowFrame[0];
        private int judgedTotal;
        private double stutterMultiplier = 2;
        private long clockOpened;
        private long frameGamePhase;
        private long rateCheckedAt;
        private int methodCount;
        private int pluginCount;
        private long sessionOwnedTicks;
        private long backgroundOwnedTicks;
        private HookCost hookCost;
        private volatile bool capturing;
        // A call still running when a new capture starts belongs to the old one: its exit is ignored and
        // each thread's nesting depth starts fresh.
        private volatile int generation;

        internal ProfilerAccumulator(int methodCapacity = 65536, int pluginCapacity = 256, long frequency = 0)
        {
            if (methodCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(methodCapacity));
            if (pluginCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(pluginCapacity));
            if (frequency <= 0) frequency = System.Diagnostics.Stopwatch.Frequency;
            long bucketTicks = Math.Max(1, frequency / 4000);
            frameTimes = new Durations(bucketTicks);
            gamePhase = new Durations(bucketTicks);
            methodPlugins = new int[methodCapacity];
            methodNames = new string[methodCapacity];
            pluginGuids = new string[pluginCapacity];
            pluginNames = new string[pluginCapacity];
            sessionMethods = new Counter[methodCapacity];
            sessionPlugins = new Counter[pluginCapacity];
            backgroundMethods = new Counter[methodCapacity];
            backgroundPlugins = new Counter[pluginCapacity];
            samplingMasks = new int[methodCapacity];
            rateBaseline = new long[methodCapacity];
            frameMethodTicks = new long[methodCapacity];
            framePluginTicks = new long[pluginCapacity];
            framePluginExtraTicks = new long[pluginCapacity];
            framePluginOverhead = new double[pluginCapacity];
            methodTouched = new bool[methodCapacity];
            pluginTouched = new bool[pluginCapacity];
            touchedMethods = new int[methodCapacity];
            touchedPlugins = new int[pluginCapacity];
            pluginFrameTicks = new long[pluginCapacity];
            pluginFrameExtraTicks = new long[pluginCapacity];
            pluginFrameOverhead = new double[pluginCapacity];
            pluginFrameInvocations = new long[pluginCapacity];
            pluginWorstTicks = new long[pluginCapacity];
            pluginFrames = new int[pluginCapacity];
        }

        // Returns -1 when the plugin table is full.
        internal int RegisterPlugin(string guid, string name)
        {
            lock (registrationGate)
            {
                for (int i = 0; i < pluginCount; i++)
                    if (string.Equals(pluginGuids[i], guid, StringComparison.OrdinalIgnoreCase)) return i;
                if (pluginCount >= pluginGuids.Length) return -1;
                int id = pluginCount;
                pluginGuids[id] = guid;
                pluginNames[id] = name;
                pluginCount = id + 1;
                return id;
            }
        }

        // Returns -1 when the method table is full. Ids are stable for the whole run, across captures.
        internal int RegisterMethod(int plugin, string name)
        {
            lock (registrationGate)
            {
                if (plugin < 0 || plugin >= pluginCount) throw new ArgumentOutOfRangeException(nameof(plugin));
                string key = plugin + ":" + name;
                if (methodIds.TryGetValue(key, out int known)) return known;
                if (methodCount >= methodNames.Length) return -1;
                int id = methodCount;
                methodPlugins[id] = plugin;
                methodNames[id] = name;
                methodIds.Add(key, id);
                methodCount = id + 1;
                return id;
            }
        }

        internal void SetCapturing(bool value) => capturing = value;

        internal void ResetSession()
        {
            capturing = false;
            Interlocked.Increment(ref generation);
            Array.Clear(sessionMethods, 0, methodCount);
            Array.Clear(sessionPlugins, 0, pluginCount);
            for (int i = 0; i < methodCount; i++) Drain(ref backgroundMethods[i]);
            for (int i = 0; i < pluginCount; i++) Drain(ref backgroundPlugins[i]);
            Array.Clear(rateBaseline, 0, methodCount);
            Array.Clear(samplingMasks, 0, methodCount);
            sessionOwnedTicks = 0;
            Interlocked.Exchange(ref backgroundOwnedTicks, 0);
            rateCheckedAt = 0;
            ClearFrame();
            frameOpen = false;
            frameTimes.Clear();
            gamePhase.Clear();
            frameOwnedTotal = 0;
            frameOwnedExtraTotal = 0;
            frameOwnedOverheadTotal = 0;
            collections = 0;
            Array.Clear(pluginFrameTicks, 0, pluginCount);
            Array.Clear(pluginFrameExtraTicks, 0, pluginCount);
            Array.Clear(pluginFrameOverhead, 0, pluginCount);
            Array.Clear(pluginFrameInvocations, 0, pluginCount);
            Array.Clear(pluginWorstTicks, 0, pluginCount);
            Array.Clear(pluginFrames, 0, pluginCount);
            candidates.Clear();
            frameLengths.Clear();
            judgedFrames = -1;
            frameGamePhase = 0;
        }

        // A frame longer than this many times the frames around it counts as a stutter.
        internal void SetStutterMultiplier(double multiplier) => stutterMultiplier = Math.Max(1, multiplier);

        internal ScopeToken Enter(int method, long now, bool mainThread) => Enter(method, mainThread, now);

        internal ScopeToken Enter(int method, bool mainThread, long timestamp = -1)
        {
            if (!capturing || method < 0 || method >= methodCount) return default;
            int mask = Volatile.Read(ref samplingMasks[method]);
            int plugin = methodPlugins[method];
            if (mainThread)
            {
                sessionMethods[method].Invocations++;
                if (mask != 0) sessionMethods[method].SampledInvocations++;
                if (frameOpen) pluginFrameInvocations[plugin]++;
            }
            else
            {
                Interlocked.Increment(ref backgroundMethods[method].Invocations);
                if (mask != 0) Interlocked.Increment(ref backgroundMethods[method].SampledInvocations);
            }
            ThreadState state = State();
            // A skipped call still holds its place in the nesting: the samples that stand for it include
            // whatever runs inside it, so nothing inside it may count as outermost.
            bool timed = mask == 0 || state.SelectSample(mask);
            bool pluginOutermost = state.PluginDepth[plugin]++ == 0;
            bool ownedOutermost = state.OwnedDepth++ == 0;
            if (!timed)
            {
                state.SkippedHooks++;
                return new ScopeToken(true, false, method, plugin, 0, pluginOutermost, ownedOutermost, mainThread,
                    state.Generation, 1, 0, 0);
            }
            state.TimedHooks++;
            long started = timestamp < 0 ? Stopwatch.GetTimestamp() : timestamp;
            return new ScopeToken(true, true, method, plugin, started, pluginOutermost, ownedOutermost, mainThread,
                state.Generation, mask + 1, state.TimedHooks, state.SkippedHooks);
        }

        internal long MainThreadTimedTicks => sessionOwnedTicks;
        internal long CountedFrames => frameTimes.Count;

        // Calibration survives ResetSession: it describes the hooks, not the capture.
        internal void SetHookCost(HookCost cost) => hookCost = cost;

        // Lets calibration time a method on its timed or skipped path regardless of its call rate.
        internal void SetSamplingMask(int method, int mask) => Volatile.Write(ref samplingMasks[method], mask);

        internal long MainThreadTicks(int method) => sessionMethods[method].Ticks;
        internal long MainThreadCalls(int plugin) => sessionPlugins[plugin].Calls;

        // Any game work inside an already timed plugin call is covered by that call's inclusive time.
        internal bool CanTimeAdditionalGameWork => capturing && frameOpen && State().OwnedDepth == 0;

        internal void Exit(ScopeToken token, long now)
        {
            if (!token.Active || token.Generation != generation) return;
            ThreadState state = State();
            if (state.PluginDepth[token.Plugin] > 0) state.PluginDepth[token.Plugin]--;
            if (state.OwnedDepth > 0) state.OwnedDepth--;
            if (!capturing) return;
            if (!token.Timed)
            {
                // Counts the frame as active for the plugin; its time is estimated from the timed samples.
                if (token.MainThread && token.PluginOutermost) TouchPlugin(token.Plugin);
                return;
            }
            long elapsed = Math.Max(0, now - token.Started);
            // The hooks' share of this call, scaled like its time to the calls the sample stands for.
            double overhead = hookCost.Within(state.TimedHooks - token.TimedMark, state.SkippedHooks - token.SkippedMark) *
                token.Weight;
            if (!token.MainThread)
            {
                Add(ref backgroundMethods[token.Method], elapsed);
                AddOverhead(ref backgroundMethods[token.Method].Overhead, overhead);
                if (token.Weight > 1)
                {
                    Interlocked.Increment(ref backgroundMethods[token.Method].Samples);
                    Interlocked.Add(ref backgroundMethods[token.Method].ExtraTicks, elapsed * (token.Weight - 1L));
                    Interlocked.Add(ref backgroundMethods[token.Method].ExtraCalls, token.Weight - 1L);
                }
                if (token.PluginOutermost) Add(ref backgroundPlugins[token.Plugin], elapsed);
                if (token.OwnedOutermost) Interlocked.Add(ref backgroundOwnedTicks, elapsed);
                return;
            }
            AddMain(ref sessionMethods[token.Method], elapsed);
            sessionMethods[token.Method].Overhead += overhead;
            // A timed sample stands for itself and the calls the sampler skipped around it.
            long extra = elapsed * (token.Weight - 1L);
            if (token.Weight > 1)
            {
                sessionMethods[token.Method].Samples++;
                sessionMethods[token.Method].ExtraTicks += extra;
                sessionMethods[token.Method].ExtraCalls += token.Weight - 1L;
            }
            if (!methodTouched[token.Method])
            {
                int at = touchedMethodCount;
                if (at < touchedMethods.Length)
                {
                    methodTouched[token.Method] = true;
                    touchedMethods[at] = token.Method;
                    touchedMethodCount = at + 1;
                }
            }
            frameMethodTicks[token.Method] += elapsed;
            // Skipped calls are added to a total only where no other hooked call contains them: a sampled
            // call inside another call of the same plugin is already part of that caller's time.
            if (token.PluginOutermost)
            {
                AddMain(ref sessionPlugins[token.Plugin], elapsed);
                sessionPlugins[token.Plugin].Overhead += overhead;
                if (token.Weight > 1)
                {
                    sessionPlugins[token.Plugin].ExtraTicks += extra;
                    sessionPlugins[token.Plugin].ExtraCalls += token.Weight - 1L;
                }
                TouchPlugin(token.Plugin);
                framePluginTicks[token.Plugin] += elapsed;
                framePluginExtraTicks[token.Plugin] += extra;
                framePluginOverhead[token.Plugin] += overhead;
            }
            if (token.OwnedOutermost)
            {
                sessionOwnedTicks += elapsed;
                frameOwnedTicks += elapsed;
                frameOwnedExtraTicks += extra;
                frameOwnedOverhead += overhead;
            }
        }

        private void TouchPlugin(int plugin)
        {
            if (pluginTouched[plugin]) return;
            int at = touchedPluginCount;
            if (at >= touchedPlugins.Length) return;
            pluginTouched[plugin] = true;
            touchedPlugins[at] = plugin;
            touchedPluginCount = at + 1;
        }

        private static void AddOverhead(ref double total, double value)
        {
            if (value == 0) return;
            double seen;
            do seen = total;
            while (Interlocked.CompareExchange(ref total, seen + value, seen) != seen);
        }

        // Called on the main thread at the start of every frame. The first call of a capture only opens the
        // frame clock, so startup work and the partial frame a capture began in are kept out of frame figures.
        internal void EndFrame(long now, int frame, int collectionsInFrame)
        {
            if (!capturing) return;
            if (frameOpen)
            {
                long ticks = Math.Max(0, now - frameStart);
                frameTimes.Add(ticks);
                frameOwnedTotal += frameOwnedTicks;
                frameOwnedExtraTotal += frameOwnedExtraTicks;
                frameOwnedOverheadTotal += frameOwnedOverhead;
                collections += collectionsInFrame;
                for (int i = 0; i < touchedPluginCount; i++)
                {
                    int plugin = touchedPlugins[i];
                    long spent = framePluginTicks[plugin];
                    pluginFrameTicks[plugin] += spent;
                    pluginFrameExtraTicks[plugin] += framePluginExtraTicks[plugin];
                    pluginFrameOverhead[plugin] += framePluginOverhead[plugin];
                    pluginFrames[plugin]++;
                    if (spent > pluginWorstTicks[plugin]) pluginWorstTicks[plugin] = spent;
                }
                int index = frameLengths.Count;
                if (candidates.Count < CandidateLimit && (index < Neighbours ||
                    ticks > ShortestBefore(index) * stutterMultiplier))
                {
                    SlowFrame slow = RecordSlow(frame, ticks, collectionsInFrame);
                    slow.Index = index;
                    candidates.Add(slow);
                }
                frameLengths.Add(ticks);
            }
            else clockOpened = now;
            ClearFrame();
            frameStart = now;
            frameOpen = true;
        }

        private void JudgeStutters()
        {
            if (judgedFrames == frameLengths.Count) return;
            var stutters = new List<SlowFrame>();
            foreach (SlowFrame frame in candidates)
            {
                frame.UsualTicks = Usual(frame.Index - Neighbours, frame.Index + Neighbours + 1, frame.Index);
                if (frame.UsualTicks > 0 && frame.Ticks > frame.UsualTicks * stutterMultiplier) stutters.Add(frame);
            }
            // The total comes from every frame's length, so it stays exact where details were not kept.
            int total = 0;
            for (int i = 0; i < frameLengths.Count; i++)
            {
                long usual = Usual(i - Neighbours, i + Neighbours + 1, i);
                if (usual > 0 && frameLengths[i] > usual * stutterMultiplier) total++;
            }
            judgedStutters = stutters.ToArray();
            judgedTotal = total;
            judgedFrames = frameLengths.Count;
        }

        private long ShortestBefore(int index)
        {
            long shortest = long.MaxValue;
            for (int i = index - Neighbours; i < index; i++)
                if (frameLengths[i] < shortest) shortest = frameLengths[i];
            return shortest;
        }

        // The middle length of the counted frames from start up to end, leaving out the frame being judged.
        // Zero when there are none.
        private long Usual(int start, int end, int skip)
        {
            int count = 0;
            for (int i = Math.Max(0, start); i < Math.Min(end, frameLengths.Count); i++)
                if (i != skip) window[count++] = frameLengths[i];
            if (count == 0) return 0;
            Array.Sort(window, 0, count);
            return window[count / 2];
        }

        // Called on the main thread at the end of LateUpdate with the time since the frame's first physics step
        // or Update. Uses the same counted-frame rule as EndFrame.
        internal void RecordGamePhase(long ticks)
        {
            if (!capturing || !frameOpen) return;
            frameGamePhase = Math.Max(0, ticks);
            gamePhase.Add(frameGamePhase);
        }

        private SlowFrame RecordSlow(int frame, long ticks, int collectionsInFrame)
        {
            // Only the heaviest few are kept, picked without copying or sorting everything the frame touched.
            int[] plugins = Heaviest(touchedPlugins, touchedPluginCount, framePluginTicks, SlowFramePlugins, out long[] pluginTicks);
            int[] methods = Heaviest(touchedMethods, touchedMethodCount, frameMethodTicks, SlowFrameMethods, out long[] methodTicks);
            return new SlowFrame
            {
                Frame = frame,
                StartTicks = frameStart - clockOpened,
                Ticks = ticks,
                GamePhaseTicks = frameGamePhase,
                OwnedTicks = frameOwnedTicks,
                Collections = collectionsInFrame,
                Plugins = plugins,
                PluginTicks = pluginTicks,
                Methods = methods,
                MethodTicks = methodTicks
            };
        }

        private static int[] Heaviest(int[] ids, int count, long[] ticksById, int limit, out long[] ticks)
        {
            int kept = Math.Min(limit, count);
            var top = new int[kept];
            ticks = new long[kept];
            int filled = 0;
            for (int i = 0; i < count; i++)
            {
                int id = ids[i];
                long value = ticksById[id];
                if (filled == kept && (kept == 0 || value <= ticks[kept - 1])) continue;
                int at = filled < kept ? filled++ : kept - 1;
                while (at > 0 && ticks[at - 1] < value)
                {
                    ticks[at] = ticks[at - 1];
                    top[at] = top[at - 1];
                    at--;
                }
                ticks[at] = value;
                top[at] = id;
            }
            return top;
        }

        private void ClearFrame()
        {
            for (int i = 0; i < touchedMethodCount; i++)
            {
                int method = touchedMethods[i];
                methodTouched[method] = false;
                frameMethodTicks[method] = 0;
            }
            for (int i = 0; i < touchedPluginCount; i++)
            {
                int plugin = touchedPlugins[i];
                pluginTouched[plugin] = false;
                framePluginTicks[plugin] = 0;
                framePluginExtraTicks[plugin] = 0;
                framePluginOverhead[plugin] = 0;
            }
            touchedMethodCount = 0;
            touchedPluginCount = 0;
            frameGamePhase = 0;
            frameOwnedTicks = 0;
            frameOwnedExtraTicks = 0;
            frameOwnedOverhead = 0;
        }

        // Count every invocation, including ones skipped by the sampler, so each window can adapt to load.
        internal void UpdateSampling(long now, long frequency)
        {
            if (!capturing) return;
            int count = methodCount;
            if (rateCheckedAt == 0)
            {
                for (int i = 0; i < count; i++) rateBaseline[i] = TotalInvocations(i);
                rateCheckedAt = now;
                return;
            }
            double seconds = (now - rateCheckedAt) / (double)frequency;
            if (seconds < 0.5) return;
            for (int i = 0; i < count; i++)
            {
                long calls = TotalInvocations(i);
                double rate = (calls - rateBaseline[i]) / seconds;
                // Hysteresis avoids switching repeatedly around the original 20K cutoff.
                int stride = 1;
                if (rate > (samplingMasks[i] == 0 ? 20_000 : 10_000))
                    while (rate / stride > 500 && stride < (1 << 30)) stride <<= 1;
                Volatile.Write(ref samplingMasks[i], stride - 1);
                rateBaseline[i] = calls;
            }
            rateCheckedAt = now;
        }

        private long TotalInvocations(int method) =>
            sessionMethods[method].Invocations + Interlocked.Read(ref backgroundMethods[method].Invocations);

        internal CaptureSnapshot SnapshotSession() => Snapshot(sessionMethods, sessionPlugins, sessionOwnedTicks);

        internal CaptureSnapshot SnapshotBackground() =>
            Snapshot(backgroundMethods, backgroundPlugins, Interlocked.Read(ref backgroundOwnedTicks));

        internal FrameStats SnapshotFrames()
        {
            var stats = new FrameStats
            {
                Frames = frameTimes.Count,
                TotalTicks = frameTimes.TotalTicks,
                MaximumTicks = frameTimes.MaximumTicks,
                OwnedTicks = frameOwnedTotal,
                OwnedExtraTicks = frameOwnedExtraTotal,
                OwnedOverhead = frameOwnedOverheadTotal,
                Collections = collections,
                FrameTimes = frameTimes.Copy(),
                GamePhase = gamePhase.Copy(),
                PluginTicks = new long[pluginCount],
                PluginExtraTicks = new long[pluginCount],
                PluginOverhead = new double[pluginCount],
                PluginWorstTicks = new long[pluginCount],
                PluginFrames = new int[pluginCount],
                PluginInvocations = new long[pluginCount],
                MedianTicks = frameTimes.Percentile(0.5),
                StutterMultiplier = stutterMultiplier
            };
            if (frameLengths.Count >= 4)
            {
                stats.QuarterLowTicks = long.MaxValue;
                for (int quarter = 0; quarter < 4; quarter++)
                {
                    int start = frameLengths.Count * quarter / 4;
                    int end = frameLengths.Count * (quarter + 1) / 4;
                    long sum = 0;
                    for (int i = start; i < end; i++) sum += frameLengths[i];
                    long average = sum / (end - start);
                    stats.QuarterLowTicks = Math.Min(stats.QuarterLowTicks, average);
                    stats.QuarterHighTicks = Math.Max(stats.QuarterHighTicks, average);
                }
            }
            JudgeStutters();
            stats.Stutters = judgedStutters;
            stats.UnrecordedStutters = Math.Max(0, judgedTotal - judgedStutters.Length);
            stats.Timeline = BuildTimeline(frameLengths, judgedStutters, 120);
            Array.Copy(pluginFrameTicks, stats.PluginTicks, pluginCount);
            Array.Copy(pluginFrameExtraTicks, stats.PluginExtraTicks, pluginCount);
            Array.Copy(pluginFrameOverhead, stats.PluginOverhead, pluginCount);
            Array.Copy(pluginFrameInvocations, stats.PluginInvocations, pluginCount);
            Array.Copy(pluginWorstTicks, stats.PluginWorstTicks, pluginCount);
            Array.Copy(pluginFrames, stats.PluginFrames, pluginCount);
            return stats;
        }

        internal static TimelineBucket[] BuildTimeline(IList<long> lengths, SlowFrame[] stutters, int maxBuckets)
        {
            if (lengths == null || lengths.Count == 0 || maxBuckets <= 0) return new TimelineBucket[0];
            int count = lengths.Count;
            int bucketCount = Math.Min(maxBuckets, count);
            var buckets = new TimelineBucket[bucketCount];
            long cumulative = 0;
            for (int b = 0; b < bucketCount; b++)
            {
                int start = (int)((long)b * count / bucketCount);
                int end = (int)((long)(b + 1) * count / bucketCount);
                if (end <= start) end = Math.Min(count, start + 1);
                long sum = 0;
                long peak = 0;
                long startTicks = cumulative;
                for (int i = start; i < end; i++)
                {
                    long len = lengths[i];
                    sum += len;
                    if (len > peak) peak = len;
                }
                cumulative += sum;
                buckets[b] = new TimelineBucket
                {
                    StartFrame = start,
                    EndFrame = end,
                    StartTicks = startTicks,
                    EndTicks = cumulative,
                    AverageTicks = sum / Math.Max(1, end - start),
                    PeakTicks = peak,
                    StutterCause = TimelineCause.None,
                    CulpritPlugin = -1,
                    StutterTicks = 0
                };
            }
            if (stutters != null)
            {
                foreach (SlowFrame stutter in stutters)
                {
                    if (stutter.Index < 0 || stutter.Index >= count) continue;
                    int b = (int)((long)stutter.Index * bucketCount / count);
                    if (b >= bucketCount) b = bucketCount - 1;
                    if (stutter.Ticks <= buckets[b].StutterTicks) continue;
                    int culprit = CaptureReport.Culprit(stutter);
                    buckets[b].StutterTicks = stutter.Ticks;
                    buckets[b].CulpritPlugin = culprit;
                    buckets[b].StutterCause = culprit >= 0 ? TimelineCause.Mod
                        : stutter.Collections > 0 ? TimelineCause.GarbageCollection
                        : TimelineCause.GameOrRender;
                }
            }
            return buckets;
        }

        private CaptureSnapshot Snapshot(Counter[] methodCounters, Counter[] pluginCounters, long ownedTicks)
        {
            var methods = new MetricSnapshot[methodCount];
            for (int i = 0; i < methods.Length; i++) methods[i] = Read(ref methodCounters[i]);
            var plugins = new MetricSnapshot[pluginCount];
            for (int i = 0; i < plugins.Length; i++) plugins[i] = Read(ref pluginCounters[i]);
            var names = new string[methods.Length];
            var owners = new int[methods.Length];
            var guids = new string[plugins.Length];
            var display = new string[plugins.Length];
            Array.Copy(methodPlugins, owners, owners.Length);
            Array.Copy(methodNames, names, names.Length);
            Array.Copy(pluginGuids, guids, guids.Length);
            Array.Copy(pluginNames, display, display.Length);
            return new CaptureSnapshot(methods, plugins, owners, names, guids, display, ownedTicks, hookCost);
        }

        private ThreadState State()
        {
            int current = generation;
            if (threadState == null || !ReferenceEquals(threadState.Owner, this) || threadState.Generation != current)
                threadState = new ThreadState
                {
                    Owner = this,
                    PluginDepth = new int[pluginGuids.Length],
                    Generation = current,
                    RandomState = unchecked((uint)(Thread.CurrentThread.ManagedThreadId * 16777619 + current)) | 1u
                };
            return threadState;
        }

        private static void AddMain(ref Counter counter, long elapsed)
        {
            counter.Calls++;
            counter.Ticks += elapsed;
            if (elapsed > counter.Maximum) counter.Maximum = elapsed;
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

        private static void Drain(ref Counter counter)
        {
            Interlocked.Exchange(ref counter.Calls, 0);
            Interlocked.Exchange(ref counter.Ticks, 0);
            Interlocked.Exchange(ref counter.Maximum, 0);
            Interlocked.Exchange(ref counter.Invocations, 0);
            Interlocked.Exchange(ref counter.SampledInvocations, 0);
            Interlocked.Exchange(ref counter.Samples, 0);
            Interlocked.Exchange(ref counter.ExtraTicks, 0);
            Interlocked.Exchange(ref counter.ExtraCalls, 0);
            Interlocked.Exchange(ref counter.Overhead, 0);
        }

        private static MetricSnapshot Read(ref Counter counter) => new MetricSnapshot(
            Interlocked.Read(ref counter.Calls), Interlocked.Read(ref counter.Ticks),
            Interlocked.Read(ref counter.Maximum), Interlocked.Read(ref counter.Invocations),
            Interlocked.Read(ref counter.SampledInvocations), Interlocked.Read(ref counter.Samples),
            Interlocked.Read(ref counter.ExtraTicks), Interlocked.Read(ref counter.ExtraCalls),
            Interlocked.CompareExchange(ref counter.Overhead, 0, 0));
    }
}
