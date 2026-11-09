using System;
using System.Diagnostics;
using System.Linq;

namespace SailwindModProfiler.Runtime
{
    public static class RuntimeBridge
    {
        private static readonly ProfilerAccumulator Accumulator = new ProfilerAccumulator();
        private static volatile bool available;
        private static volatile bool armed;
        private static volatile bool capturing;
        private static string problem;
        private static int mainThreadId;
        private static int currentFrame = -1;

        public static bool Available => available;
        public static bool Armed => armed;
        public static bool Capturing => capturing;
        public static string Problem => problem;
        public static long Frequency => Stopwatch.Frequency;

        internal static ProfilerAccumulator Store => Accumulator;
        internal static int MainThreadId => mainThreadId;
        internal static int CurrentFrame => currentFrame;

        internal static void Initialize(bool shouldArm, bool captureStartup)
        {
            mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            armed = shouldArm;
            capturing = shouldArm && captureStartup;
            Accumulator.SetCapturing(capturing);
            available = true;
        }

        internal static void Disable(string reason)
        {
            problem = reason;
            available = false;
            armed = false;
            capturing = false;
            Accumulator.SetCapturing(false);
        }

        public static void SetMainThread(int managedThreadId) => mainThreadId = managedThreadId;

        public static void BeginFrame(int frame)
        {
            currentFrame = frame;
        }

        public static void StartCapture()
        {
            if (!available || !armed) return;
            Accumulator.ResetSession();
            capturing = true;
            Accumulator.SetCapturing(true);
        }

        public static void StopCapture()
        {
            capturing = false;
            Accumulator.SetCapturing(false);
        }

        public static string DrainFrameJson(int frame)
        {
            FrameCapture capture = Accumulator.DrainFrame(frame);
            return CaptureJson.HasData(capture) ? CaptureJson.Frame(capture, Stopwatch.Frequency) : null;
        }

        public static string DrainFrameJson(int frame, double frameMilliseconds, long monoUsedBytes,
            int generationZeroCollections)
        {
            FrameCapture capture = Accumulator.DrainFrame(frame);
            return CaptureJson.HasData(capture)
                ? CaptureJson.Frame(capture, Stopwatch.Frequency, frameMilliseconds, monoUsedBytes,
                    generationZeroCollections)
                : null;
        }

        public static string SessionSummaryJson() =>
            CaptureJson.Summary(Accumulator.SnapshotSession(), Accumulator.SnapshotBackground(), Stopwatch.Frequency);

        public static string HotspotsJson() =>
            CaptureJson.Hotspots(Accumulator.SnapshotSession(), Accumulator.SnapshotBackground(), Stopwatch.Frequency);

        // Above any per-frame or per-event rate in the profiled mods (about 6,000/s at most), below any per-sample
        // audio helper (one mono 22 kHz stream is 22,050/s).
        internal const double UnhookCallsPerSecond = 20000;

        public static string[] UnhookHighFrequencyMethods() => UnhookHighFrequencyMethods(Stopwatch.GetTimestamp());

        internal static string[] UnhookHighFrequencyMethods(long now)
        {
            int[] methods = Accumulator.TakeHighFrequency(now, Stopwatch.Frequency, UnhookCallsPerSecond);
            if (methods.Length == 0) return Array.Empty<string>();
            var removed = new System.Collections.Generic.List<string>();
            foreach (int method in methods)
            {
                string signature = Instrumentation.Unhook(method);
                if (signature == null) continue;
                Accumulator.MarkUnhooked(method);
                removed.Add(signature);
            }
            return removed.ToArray();
        }

        public static string CoverageJson() => Instrumentation.CoverageJson();

        public static string[] InstrumentedPlugins() => Instrumentation.PluginNames().ToArray();
    }
}
