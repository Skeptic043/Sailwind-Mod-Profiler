using System;
using System.Diagnostics;
using System.Linq;

namespace SailwindModProfiler.Runtime
{
    public static class RuntimeBridge
    {
        private static readonly ProfilerAccumulator Accumulator = new ProfilerAccumulator();
        private static volatile bool available;
        private static volatile bool capturing;
        private static string problem;
        private static int mainThreadId;

        public static bool Available => available;
        public static bool Capturing => capturing;
        public static string Problem => problem;
        public static long Frequency => Stopwatch.Frequency;

        internal static ProfilerAccumulator Store => Accumulator;
        internal static int MainThreadId => mainThreadId;

        internal static void Initialize()
        {
            mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            available = true;
        }

        public static void SetMainThread(int managedThreadId) => mainThreadId = managedThreadId;

        // True between StartCapture and the moment the queued timing hooks are all in place.
        public static bool Preparing => preparing;
        public static int PendingHooks => Instrumentation.Pending;
        public static bool RemovingHooks => Instrumentation.Removing;
        private static volatile bool preparing;

        // Queues the timing hooks; measuring starts once StepHooks has installed them all. mods is a
        // comma-separated list of plugin GUIDs or names; empty selects every loaded mod.
        public static void StartCapture(bool methodDetail, string mods)
        {
            if (!available || capturing || preparing) return;
            if (Instrumentation.Removing)
            {
                problem = "hooks from the last capture are still being removed";
                return;
            }
            problem = null;
            try { Instrumentation.Arm(methodDetail, mods); }
            catch (Exception error)
            {
                Instrumentation.Disarm();
                problem = "could not install timing hooks: " + error.GetBaseException().Message;
                return;
            }
            preparing = true;
        }

        // Call on the main thread once per frame while PendingHooks is above zero.
        public static int StepHooks(long budgetTicks)
        {
            int left = Instrumentation.Step(budgetTicks);
            if (left == 0 && preparing)
            {
                preparing = false;
                // Calibration works from differences, so it can run before the session is reset.
                capturing = true;
                Accumulator.SetCapturing(true);
                HookCost cost = Instrumentation.Calibrate(Accumulator);
                Accumulator.SetHookCost(cost);
                Accumulator.ResetSession();
                Accumulator.SetCapturing(true);
                if (cost.Measured)
                    EarlyProfiler.Log?.LogInfo(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "Each timing hook costs at least {0:0} ns per timed call and {1:0} ns per call the sampler " +
                        "skips; {2:0} ns of each timed call's recorded time is the hook's own.",
                        Nanoseconds(cost.Timed), Nanoseconds(cost.Untimed), Nanoseconds(cost.Inner)));
                else
                    EarlyProfiler.Log?.LogWarning("Could not measure the timing hooks' cost; mod times in this " +
                        "capture include the hooks' own overhead.");
            }
            return left;
        }

        internal static double Nanoseconds(double ticks) => ticks * 1e9 / Stopwatch.Frequency;

        // Records frame times and the game phase only, with no timing hooks, so the measurement itself is the
        // same whatever mods are loaded. Used to compare runs with a mod on and off.
        public static void StartFrameCapture()
        {
            if (!available || capturing || preparing) return;
            if (Instrumentation.Removing)
            {
                problem = "hooks from the last capture are still being removed";
                return;
            }
            problem = null;
            Accumulator.SetHookCost(default);
            Accumulator.ResetSession();
            capturing = true;
            Accumulator.SetCapturing(true);
        }

        public static void RecordGamePhase(long startTimestamp) =>
            Accumulator.RecordGamePhase(Stopwatch.GetTimestamp() - startTimestamp);

        public static void StopCapture()
        {
            capturing = false;
            Accumulator.SetCapturing(false);
        }

        // Stops a capture that is still preparing, or queues removal after the reports are written: coverage
        // is forgotten along with the hooks.
        public static void ReleaseHooks()
        {
            preparing = false;
            StopCapture();
            Instrumentation.Disarm();
        }

        public static void EndFrame(int frame, int generationZeroCollections) =>
            Accumulator.EndFrame(Stopwatch.GetTimestamp(), frame, generationZeroCollections);

        public static string SessionSummaryJson() => CaptureJson.Summary(Accumulator.SnapshotSession(),
            Accumulator.SnapshotBackground(), Accumulator.SnapshotFrames(), Stopwatch.Frequency);

        public static string HotspotsJson() =>
            CaptureJson.Hotspots(Accumulator.SnapshotSession(), Accumulator.SnapshotBackground(), Stopwatch.Frequency);

        public static string SlowFramesJson() =>
            CaptureJson.SlowFrames(Accumulator.SnapshotSession(), Accumulator.SnapshotFrames(), Stopwatch.Frequency);

        // The finished capture's figures; they stay valid after the hooks are removed.
        internal static CaptureResult Result() => new CaptureResult
        {
            Main = Accumulator.SnapshotSession(),
            Background = Accumulator.SnapshotBackground(),
            Frames = Accumulator.SnapshotFrames(),
            Frequency = Stopwatch.Frequency,
            UntimedPlugins = Instrumentation.UntimedPlugins(),
            ProfiledMods = Instrumentation.PluginNames().Count(),
            ProfiledGuids = new System.Collections.Generic.HashSet<string>(Instrumentation.PluginGuids(),
                StringComparer.OrdinalIgnoreCase)
        };

        public static string ReportText() => CaptureReport.Text(Result(), new ReportOptions());

        // Applies from the next capture.
        public static void SetStutterMultiplier(double multiplier) => Accumulator.SetStutterMultiplier(multiplier);

        public static void UpdateSampling() => UpdateSampling(Stopwatch.GetTimestamp());

        internal static void UpdateSampling(long now) => Accumulator.UpdateSampling(now, Stopwatch.Frequency);

        public static string CoverageJson() => Instrumentation.CoverageJson();

        public static string[] InstrumentedPlugins() => Instrumentation.PluginNames().ToArray();
    }
}
