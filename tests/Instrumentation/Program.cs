using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using SailwindModProfiler.Runtime;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("Expected personal, excluded and late fixture paths.");
        Assembly personal = Assembly.LoadFile(Path.GetFullPath(args[0]));
        Assembly excluded = Assembly.LoadFile(Path.GetFullPath(args[1]));
        personal.GetType("FixtureEntry").GetMethod("InstallDeclarative").Invoke(null, null);
        personal.GetType("FixtureEntry").GetMethod("InstallDynamic").Invoke(null, null);
        MethodInfo hidden = personal.GetType("HiddenHelper").GetMethod("Run");

        RuntimeBridge.Initialize();
        Check(HarmonyLib.Harmony.GetPatchInfo(hidden) == null, "nothing is hooked before a capture starts");

        // Deep detail, limited to two mods: one named by GUID and one by name.
        RuntimeBridge.StartCapture(true, "com.skeptic043.sailwind.alarmclock, late fixture");
        int queued = RuntimeBridge.PendingHooks;
        Check(queued > 1 && RuntimeBridge.Preparing && !RuntimeBridge.Capturing &&
            HarmonyLib.Harmony.GetPatchInfo(hidden) == null,
            "starting a capture queues its hooks instead of installing them at once");
        Check(RuntimeBridge.StepHooks(0) == queued - 1, "a zero budget installs one hook per step");
        while (RuntimeBridge.StepHooks(0) > 0) { }
        Check(RuntimeBridge.Capturing && !RuntimeBridge.Preparing, "measuring starts once every hook is in place");
        HookCost cost = RuntimeBridge.Store.SnapshotSession().Cost;
        Check(cost.Measured && cost.Timed >= cost.Inner && cost.Timed > cost.Untimed,
            "the hook cost is measured before the capture begins");
        Check(!RuntimeBridge.SessionSummaryJson().Contains("calibration") &&
            !RuntimeBridge.CoverageJson().Contains("calibration"),
            "calibration calls are not part of the capture");
        personal.GetType("FixtureTarget").GetMethod("Run").Invoke(null, null);
        personal.GetType("DynamicTarget").GetMethod("Run").Invoke(null, null);
        excluded.GetType("ExcludedTarget").GetMethod("Run").Invoke(null, null);

        Assembly late = Assembly.LoadFile(Path.GetFullPath(args[2]));
        RuntimeBridge.StepHooks(long.MaxValue);
        late.GetType("LateFixtureEntry").GetMethod("InstallDynamic").Invoke(null, null);
        late.GetType("LateTarget").GetMethod("Run").Invoke(null, null);

        MethodInfo sampleMethod = personal.GetType("SampleHelper").GetMethod("Run");
        var sample = (Action)Delegate.CreateDelegate(typeof(Action), sampleMethod);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        RuntimeBridge.UpdateSampling(start);
        const int sampleCalls = 150_000;
        double fullTiming = CallLoop(sample, sampleCalls);
        RuntimeBridge.UpdateSampling(start + RuntimeBridge.Frequency);
        HarmonyLib.Patches patches = HarmonyLib.Harmony.GetPatchInfo(sampleMethod);
        Check(patches != null && patches.Prefixes.Count > 0 && patches.Finalizers.Count > 0,
            "a per-sample method stays visible after exceeding the old call-rate limit");
        int before = (int)personal.GetType("SampleHelper").GetField("Calls").GetValue(null);
        double sampledTiming = CallLoop(sample, sampleCalls);
        Check((int)personal.GetType("SampleHelper").GetField("Calls").GetValue(null) == before + sampleCalls,
            "sampled calls still execute the original method every time");
        RuntimeBridge.StopCapture();

        string summary = RuntimeBridge.SessionSummaryJson();
        string coverage = RuntimeBridge.CoverageJson();
        Check(summary.Contains("FixturePatch.Prefix"), "declarative Harmony callback is measured");
        Check(summary.Contains("DynamicCallbacks.ArbitraryHook"), "dynamic Harmony callback is measured");
        Check(summary.Contains("LateCallbacks.AfterLoad"),
            "callback registered after instrumentation is measured");
        Check(summary.Contains("HiddenHelper.Run"), "deep detail measures ordinary internal work");
        Check(!coverage.Contains("TinyHelper.Run"), "deep detail skips tiny methods that Mono would inline");
        Check(summary.Contains("{\"name\":\"SampleHelper.Run()\"") &&
            summary.Contains("\"invocations\":300000,\"sampled_invocations\":150000,\"timed_samples\":") &&
            RuntimeBridge.ReportText().Contains("SampleHelper.Run(): 300000 calls"),
            "both reports include all hot calls and show the timed sample coverage");
        Check(coverage.Contains("Personal Fixture"), "a mod selected by GUID is in coverage");
        Check(coverage.Contains("FixturePatch.Prefix"), "coverage lists the exact instrumented callback");
        Check(coverage.Contains("\"deep\":true"), "coverage declares method-level profiling");
        Check(coverage.Contains("Late Fixture") && coverage.Contains("LateCallbacks.AfterLoad"),
            "coverage includes a selected mod loaded during capture");
        Check(RuntimeBridge.InstrumentedPlugins().SequenceEqual(new[] { "Late Fixture", "Personal Fixture" }),
            "a mod left out of the selection is not profiled");

        RuntimeBridge.ReleaseHooks();
        Check(RuntimeBridge.RemovingHooks && RuntimeBridge.PendingHooks > 1, "hook removal is queued, not done at once");
        RuntimeBridge.StartCapture(false, "");
        Check(!RuntimeBridge.Preparing && RuntimeBridge.Problem != null,
            "a new capture waits until the last capture's hooks are removed");
        while (RuntimeBridge.StepHooks(0) > 0) { }
        double uninstrumented = CallLoop(sample, sampleCalls);
        Console.WriteLine($"Hot fixture ns/call (stopwatch): uninstrumented {uninstrumented:F0}, " +
            $"full timing {fullTiming:F0}, sampled {sampledTiming:F0}");
        patches = HarmonyLib.Harmony.GetPatchInfo(hidden);
        Check((patches == null || patches.Prefixes.Count == 0 && patches.Finalizers.Count == 0) &&
            !RuntimeBridge.RemovingHooks && RuntimeBridge.InstrumentedPlugins().Length == 0,
            "every timing hook is removed when a capture ends");
        int hiddenCalls = (int)personal.GetType("HiddenHelper").GetField("Calls").GetValue(null);
        int prefixCalls = (int)personal.GetType("FixturePatch").GetField("Calls").GetValue(null);
        personal.GetType("FixtureTarget").GetMethod("Run").Invoke(null, null);
        Check((int)personal.GetType("HiddenHelper").GetField("Calls").GetValue(null) == hiddenCalls + 1 &&
            (int)personal.GetType("FixturePatch").GetField("Calls").GetValue(null) == prefixCalls + 1,
            "mods and their patches run normally after the hooks are removed");

        RuntimeBridge.StartCapture(true, "Personal Fixture");
        RuntimeBridge.StepHooks(long.MaxValue);
        sample();
        RuntimeBridge.StopCapture();
        Check(RuntimeBridge.SessionSummaryJson().Contains("{\"name\":\"SampleHelper.Run()\",\"guid\":") &&
            !RuntimeBridge.ReportText().Contains("SAMPLED METHODS"),
            "a subsequent capture includes the formerly hot method at full timing");
        RuntimeBridge.ReleaseHooks();
        RuntimeBridge.StepHooks(long.MaxValue);

        // Boundary detail with no selection: every mod, entry points only.
        RuntimeBridge.StartCapture(false, "");
        RuntimeBridge.StepHooks(long.MaxValue);
        personal.GetType("FixtureTarget").GetMethod("Run").Invoke(null, null);
        personal.GetType("DynamicTarget").GetMethod("Run").Invoke(null, null);
        late.GetType("LateTarget").GetMethod("Run").Invoke(null, null);
        ((IEnumerator)excluded.GetType("ExcludedTarget").GetMethod("Routine").Invoke(null, null)).MoveNext();
        RuntimeBridge.StopCapture();

        summary = RuntimeBridge.SessionSummaryJson();
        coverage = RuntimeBridge.CoverageJson();
        Check(RuntimeBridge.InstrumentedPlugins().SequenceEqual(
            new[] { "Excluded Fixture", "Late Fixture", "Personal Fixture" }),
            "an empty selection profiles every loaded mod");
        Check(summary.Contains("FixturePatch.Prefix") && summary.Contains("DynamicCallbacks.ArbitraryHook") &&
            summary.Contains("LateCallbacks.AfterLoad"), "boundary detail measures Harmony callbacks");
        Check(summary.Contains("Routine") && summary.Contains("MoveNext"), "boundary detail measures coroutine steps");
        Check(!summary.Contains("HiddenHelper.Run") && !summary.Contains("ExcludedTarget.Run()") &&
            !coverage.Contains("HiddenHelper.Run") && coverage.Contains("\"deep\":false"),
            "boundary detail leaves ordinary internal methods unhooked");
        RuntimeBridge.ReleaseHooks();
        RuntimeBridge.StepHooks(long.MaxValue);

        RuntimeBridge.StartCapture(false, "Excluded Fixture");
        var nativeMethod = typeof(Program).GetMethod(nameof(GameOwnedCallback), BindingFlags.Static | BindingFlags.NonPublic);
        var nativeObserver = typeof(Program).GetMethod(nameof(ObserveGameOwnedCallback), BindingFlags.Static | BindingFlags.NonPublic);
        int installed = 0;
        Instrumentation.QueueCapturePatch(nativeMethod, null, new HarmonyLib.HarmonyMethod(nativeObserver), null,
            _ => installed++);
        RuntimeBridge.StepHooks(long.MaxValue);
        nativeMethod.Invoke(null, null);
        RuntimeBridge.StopCapture();
        Check(installed == 1 && nativeCalls == 1, "native callbacks are observed during the normal capture lifecycle");
        Check(RuntimeBridge.ReportText().Contains("Excluded Fixture: no timed calls") &&
            RuntimeBridge.CoverageJson().Contains("\"main_thread_status\":\"no timed calls\""),
            "both export formats show a covered plugin without timed callbacks");
        RuntimeBridge.ReleaseHooks();
        RuntimeBridge.StepHooks(long.MaxValue);
        nativeMethod.Invoke(null, null);
        Check(nativeCalls == 1, "the native observer is removed with the capture hooks");

        RuntimeBridge.StartFrameCapture();
        Check(RuntimeBridge.Capturing && RuntimeBridge.PendingHooks == 0 && Unhooked(hidden) && Unhooked(sampleMethod),
            "a frames capture starts at once without timing hooks");
        sample();
        RuntimeBridge.StopCapture();
        Check(RuntimeBridge.ReportText().Contains("No timing hooks") &&
            !RuntimeBridge.SessionSummaryJson().Contains("SampleHelper.Run()"),
            "a frames capture records no mod timings and says so");
        RuntimeBridge.ReleaseHooks();

        Console.WriteLine($"{passed} passed, {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static int nativeCalls;

    private static bool Unhooked(MethodBase method)
    {
        HarmonyLib.Patches patches = HarmonyLib.Harmony.GetPatchInfo(method);
        return patches == null || patches.Prefixes.Count == 0 && patches.Finalizers.Count == 0;
    }

    private static double CallLoop(Action callback, int calls)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++) callback();
        return (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1e9 / RuntimeBridge.Frequency / calls;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void GameOwnedCallback() { }

    private static void ObserveGameOwnedCallback() => nativeCalls++;

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
