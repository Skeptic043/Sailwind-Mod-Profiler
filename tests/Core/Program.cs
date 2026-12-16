using System;
using System.Globalization;
using System.Linq;
using SailwindModProfiler;
using SailwindModProfiler.Runtime;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Main()
    {
        CheckSailWork();
        CheckNestedSampling();
        CheckSampledRanking();
        CheckHookCost();
        CheckGamePhase();
        CheckNestingAndHookShare();
        var profiler = new ProfilerAccumulator(methodCapacity: 8, pluginCapacity: 4, frequency: 1_000_000);
        int plugin = profiler.RegisterPlugin("personal", "Personal");
        int outer = profiler.RegisterMethod(plugin, "Personal.Plugin.Update");
        int inner = profiler.RegisterMethod(plugin, "Personal.Helper.Tick");
        Check(profiler.RegisterMethod(plugin, "Personal.Plugin.Update") == outer,
            "registering a method again returns the same id");
        profiler.SetCapturing(true);
        profiler.EndFrame(50, 6, 0);
        var outerScope = profiler.Enter(outer, 100, mainThread: true);
        var innerScope = profiler.Enter(inner, 110, mainThread: true);
        profiler.Exit(innerScope, 130);
        profiler.Exit(outerScope, 160);
        profiler.EndFrame(1050, 7, 1);

        CaptureSnapshot session = profiler.SnapshotSession();
        FrameStats stats = profiler.SnapshotFrames();
        Check(session.Methods[outer].Calls == 1 && session.Methods[outer].Ticks == 60,
            "outer method time is recorded");
        Check(session.Methods[inner].Calls == 1 && session.Methods[inner].Ticks == 20,
            "nested method time is recorded");
        Check(session.Plugins[plugin].Calls == 1 && session.Plugins[plugin].Ticks == 60,
            "nested calls are not double-counted in plugin total");
        Check(session.OwnedTicks == 60, "nested calls are not double-counted in owned total");
        Check(stats.Frames == 1 && stats.TotalTicks == 1000 && stats.Collections == 1 && stats.OwnedTicks == 60 &&
            stats.PluginTicks[plugin] == 60 && stats.PluginWorstTicks[plugin] == 60 && stats.PluginFrames[plugin] == 1,
            "a finished frame records its length and each plugin's share of it");
        Check(stats.Slowest.Length == 1 && stats.Slowest[0].Frame == 7 && stats.Slowest[0].Plugins[0] == plugin &&
            stats.Slowest[0].Methods[0] == outer && stats.Slowest[0].MethodTicks[0] == 60,
            "a slow frame names the plugin and heaviest method inside it");
        string hotspots = CaptureJson.Hotspots(session, profiler.SnapshotBackground(), 1_000_000);
        Check(hotspots.Contains("\"type\":\"hotspots\"") &&
            hotspots.Contains("Personal.Plugin.Update") && hotspots.Contains("\"average_us\":60"),
            "ranked hotspot report includes ordinary method totals and averages");
        Check(hotspots.IndexOf("Personal.Plugin.Update", StringComparison.Ordinal) <
            hotspots.IndexOf("Personal.Helper.Tick", StringComparison.Ordinal),
            "hotspot report ranks methods by inclusive time");
        string slow = CaptureJson.SlowFrames(session, stats, 1_000_000);
        Check(slow.Contains("\"frame\":7,\"frame_ms\":1,\"owned_ms\":0.06,\"gc0\":1") &&
            slow.Contains("{\"name\":\"Personal\",\"ms\":0.06}"), "slow-frame record lists the frame and its plugins");

        int worker = profiler.RegisterMethod(plugin, "Personal.Decoder.Run");
        profiler.Exit(profiler.Enter(worker, 200, mainThread: false), 900_200);
        string summary = CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(),
            profiler.SnapshotFrames(), 1_000_000);
        string mainSection = summary.Substring(0, summary.IndexOf("\"background\"", StringComparison.Ordinal));
        Check(!mainSection.Contains("Personal.Decoder.Run") &&
            summary.Contains("\"background\":{\"owned_ms\":900,"),
            "background-thread time is reported apart from main-thread frame cost");
        Check(mainSection.Contains("\"frames\":1,") && mainSection.Contains(
                "\"ms_per_frame\":0.06,\"net_ms_per_frame\":0.06,\"calls_per_frame\":2,\"worst_timed_frame_ms\":0.06"),
            "summary reports frame count and each plugin's cost and calls per frame");
        string ranked = CaptureJson.Hotspots(profiler.SnapshotSession(), profiler.SnapshotBackground(), 1_000_000);
        Check(ranked.IndexOf("Personal.Decoder.Run", StringComparison.Ordinal) >
            ranked.IndexOf("\"background_by_total\"", StringComparison.Ordinal),
            "background methods are ranked only in the background hotspot list");

        int sample = profiler.RegisterMethod(plugin, "Personal.Filter.Sample");
        profiler.UpdateSampling(1_000_000, 1_000_000);
        for (int i = 0; i < 50_000; i++)
            profiler.Exit(profiler.Enter(sample, 0, mainThread: false), 1);
        profiler.UpdateSampling(2_000_000, 1_000_000);
        for (int i = 0; i < 50_000; i++)
            profiler.Exit(profiler.Enter(sample, 0, mainThread: false), 2);
        MetricSnapshot hot = profiler.SnapshotBackground().Methods[sample];
        Check(hot.Invocations == 100_000 && hot.SampledInvocations == 50_000 && hot.Samples > 100 && hot.Samples < 800,
            "the sampler counts every call and keeps measurements above the old cutoff");
        Check(hot.EstimatedTicks > 125_000 && hot.EstimatedTicks < 175_000,
            "weighted samples recover the expected cost of the hot period");
        Check(hot.Ticks == 50_000 + 2 * hot.Samples,
            "weighted estimates do not inflate observed method time");
        profiler.UpdateSampling(3_000_000, 1_000_000);
        profiler.UpdateSampling(4_000_000, 1_000_000);
        ScopeToken cooled = profiler.Enter(sample, 0, mainThread: false);
        Check(cooled.Active && cooled.Weight == 1, "a cooled method goes back to timing every call");
        profiler.Exit(cooled, 10);
        summary = CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(),
            profiler.SnapshotFrames(), 1_000_000);
        Check(summary.Contains("{\"name\":\"Personal.Filter.Sample\"") &&
            summary.Contains("\"invocations\":100001,\"sampled_invocations\":50000,\"timed_samples\":") &&
            summary.Contains("\"estimated_ms\":"),
            "the JSON report keeps the method and its total invocations, samples and estimate");
        string sampledText = CaptureReport.Text(profiler.SnapshotSession(), profiler.SnapshotBackground(),
            profiler.SnapshotFrames(), 1_000_000);
        Check(sampledText.Contains("SAMPLED METHODS (BACKGROUND THREADS)") &&
            sampledText.Contains("Personal.Filter.Sample: 100001 calls") &&
            sampledText.Contains("skipped calls are estimated"), "the text report keeps sampled coverage visible");

        CultureInfo prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Check(CaptureJson.Summary(session, profiler.SnapshotBackground(), stats, 1_000_000)
                .Contains("\"owned_ms\":0.06"), "JSON numbers are culture invariant");
            string report = CaptureReport.Text(session, profiler.SnapshotBackground(), stats, 1_000_000,
                new[] { "Asset Loader: no timed calls" });
            Check(report.Contains("0.060") && report.Contains("Personal: Personal.Plugin.Update") &&
                report.Contains("frame 7: 1.00 ms"), "text report ranks mods, methods and slow frames");
            Check(report.Contains("Asset Loader: no timed calls"),
                "a registered asset loader with no calls is visible and has no numeric gameplay cost");
        }
        finally { CultureInfo.CurrentCulture = prior; }

        var spanning = profiler.Enter(worker, 0, mainThread: false);
        profiler.ResetSession();
        profiler.SetCapturing(true);
        ScopeToken restartedHot = profiler.Enter(sample, 0, mainThread: false);
        Check(restartedHot.Active && restartedHot.Weight == 1, "the next capture starts timing a previously hot method");
        profiler.Exit(restartedHot, 0);
        var fresh = profiler.Enter(outer, 10, mainThread: false);
        Check(fresh.PluginOutermost && fresh.OwnedOutermost,
            "a call left running by the previous capture does not nest calls in the next one");
        profiler.Exit(fresh, 20);
        profiler.Exit(spanning, 5_000_000);
        CaptureSnapshot restarted = profiler.SnapshotBackground();
        Check(restarted.Methods[worker].Calls == 0 && restarted.OwnedTicks == 10,
            "a call left running by the previous capture is not recorded in the next one");

        profiler.Exit(profiler.Enter(outer, 0, mainThread: true), 500);
        profiler.EndFrame(600, 1, 0);
        profiler.Exit(profiler.Enter(outer, 700, mainThread: true), 710);
        profiler.EndFrame(1600, 2, 0);
        stats = profiler.SnapshotFrames();
        Check(stats.Frames == 1 && stats.PluginTicks[plugin] == 10 &&
            profiler.SnapshotSession().Plugins[plugin].Ticks == 510,
            "work before the first frame counts in totals but not in per-frame figures");

        long clock = 1600;
        for (int i = 1; i <= 25; i++)
        {
            clock += i * 1000;
            profiler.EndFrame(clock, 2 + i, 0);
        }
        stats = profiler.SnapshotFrames();
        Check(stats.Slowest.Length == 20 && stats.Slowest[0].Ticks == 25000 && stats.Slowest[19].Ticks == 6000 &&
            stats.MaximumTicks == 25000 && stats.Percentile(1) == 25000,
            "only the slowest frames are kept, slowest first");

        profiler.SetCapturing(false);
        long before = profiler.SnapshotSession().OwnedTicks;
        profiler.Exit(profiler.Enter(outer, 200, mainThread: true), 250);
        Check(profiler.SnapshotSession().OwnedTicks == before, "disabled capture records nothing");

        Check(profiler.RegisterPlugin("b", "B") >= 0 && profiler.RegisterPlugin("c", "C") >= 0 &&
            profiler.RegisterPlugin("d", "D") >= 0 && profiler.RegisterPlugin("e", "E") == -1,
            "a full plugin table declines further plugins instead of failing");

        Console.WriteLine($"{passed} passed, {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static void CheckNestedSampling()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int plugin = profiler.RegisterPlugin("fixture", "Fixture");
        int parent = profiler.RegisterMethod(plugin, "Parent");
        int child = profiler.RegisterMethod(plugin, "HotChild");
        profiler.SetCapturing(true);
        profiler.UpdateSampling(1_000_000, 1_000_000);
        for (int i = 0; i < 50_000; i++)
            profiler.Exit(profiler.Enter(child, i, true), i + 1);
        profiler.UpdateSampling(2_000_000, 1_000_000);
        profiler.EndFrame(100, 1, 0);

        ScopeToken outer = profiler.Enter(parent, 110, true);
        for (int i = 0; i < 50_000; i++)
            profiler.Exit(profiler.Enter(child, 120 + i, true), 121 + i);
        profiler.Exit(outer, 60_110);
        profiler.EndFrame(61_000, 2, 0);
        FrameStats frames = profiler.SnapshotFrames();
        CaptureSnapshot capture = profiler.SnapshotSession();
        Check(capture.Methods[child].Samples > 0 && capture.Methods[child].EstimatedTicks > capture.Methods[child].Ticks &&
            frames.OwnedTicks == 60_000 && frames.PluginTicks[plugin] == 60_000,
            "a sampled child's estimate is visible without adding it to its timed parent or frame totals");
    }

    // A per-item hook called from game code: most of its calls are skipped by the sampler, yet its mod must
    // rank by everything it costs, not by the few calls that were timed.
    private static void CheckSampledRanking()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int busy = profiler.RegisterPlugin("busy", "Busy Mod");
        int hot = profiler.RegisterPlugin("hot", "Hot Mod");
        int update = profiler.RegisterMethod(busy, "Busy.Update");
        int perItem = profiler.RegisterMethod(hot, "Hot.PerItemPrefix");
        profiler.SetCapturing(true);
        profiler.UpdateSampling(1_000_000, 1_000_000);
        for (int i = 0; i < 50_000; i++) profiler.Exit(profiler.Enter(perItem, 0, true), 1);
        profiler.UpdateSampling(2_000_000, 1_000_000);
        profiler.EndFrame(0, 1, 0);

        profiler.Exit(profiler.Enter(update, 0, true), 20_000);
        for (int i = 0; i < 50_000; i++) profiler.Exit(profiler.Enter(perItem, 0, true), 1);
        profiler.EndFrame(100_000, 2, 0);

        FrameStats frames = profiler.SnapshotFrames();
        CaptureSnapshot capture = profiler.SnapshotSession();
        double hotTotal = frames.NetPluginTicks(hot);
        Check(frames.PluginTicks[hot] < 1_000 && hotTotal > 40_000 && hotTotal < 60_000,
            "a sampled method called by the game adds its skipped calls to its mod's total");
        double owned = frames.NetOwnedTicks();
        Check(owned > 60_000 && owned < 80_000, "the measured mod total includes the sampled calls once");

        string report = CaptureReport.Text(capture, profiler.SnapshotBackground(), frames, 1_000_000);
        int hotRow = report.IndexOf("Hot Mod (includes sampled calls)", StringComparison.Ordinal);
        Check(hotRow >= 0 && hotRow < report.IndexOf("Busy Mod", StringComparison.Ordinal),
            "a mod with cheap calls in large numbers outranks a mod with fewer, slower timed calls");
        int rowStart = report.LastIndexOf('\n', hotRow) + 1;
        Check(report.Substring(rowStart, hotRow - rowStart).Contains(" 50000.0 "),
            "the mod ranking shows every call per frame, timed or skipped");
        Check(CaptureJson.Rank(capture, false, 2)[0] == perItem,
            "the method ranking orders by estimated time, not by the timed share");
    }

    // The part of each hook that falls inside a timed call is removed from every total, never below zero.
    private static void CheckHookCost()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int plugin = profiler.RegisterPlugin("cheap", "Cheap Mod");
        int method = profiler.RegisterMethod(plugin, "Cheap.Postfix");
        profiler.SetHookCost(new HookCost(0.5, 2, 1));
        profiler.SetCapturing(true);
        profiler.EndFrame(0, 1, 0);
        for (int i = 0; i < 1_000; i++) profiler.Exit(profiler.Enter(method, 0, true), 2);
        profiler.EndFrame(10_000, 2, 0);
        CaptureSnapshot capture = profiler.SnapshotSession();
        FrameStats frames = profiler.SnapshotFrames();
        Check(capture.NetTicks(method) == 1_500 && frames.NetPluginTicks(plugin) == 1_500 &&
            frames.NetOwnedTicks() == 1_500, "the hook's own share is removed from method, mod and total");
        Check(new MetricSnapshot(1_000, 100, 1, 1_000, 0, 0, 0, 0, 5_000).NetTicks == 0,
            "removing the hooks' share never makes time negative");
        profiler.ResetSession();
        Check(profiler.SnapshotSession().Cost.Inner == 0.5, "the measured hook cost carries over to the next capture");
        string report = CaptureReport.Text(capture, profiler.SnapshotBackground(), frames, 1_000_000);
        Check(report.Contains("Profiler hooks: at least 2000 ns per timed call and 1000 ns per skipped call, about 2.000 ms per frame"),
            "the report states what the hooks themselves cost");
        string summary = CaptureJson.Summary(capture, profiler.SnapshotBackground(), frames, 1_000_000);
        Check(summary.Contains("\"hook_cost_ns\":{\"inner\":500,\"timed\":2000,\"untimed\":1000}") &&
            summary.Contains("\"net_ms_per_frame\":1.5,\"calls_per_frame\":1000"),
            "the JSON summary includes the hook cost and net per-frame figures");
    }

    // A hooked call skipped by the sampler still contains whatever runs inside it, and every hook that runs
    // inside a timed call adds its own cost to that call's recorded time.
    private static void CheckNestingAndHookShare()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int plugin = profiler.RegisterPlugin("nest", "Nesting Mod");
        int other = profiler.RegisterPlugin("other", "Other Mod");
        int hot = profiler.RegisterMethod(plugin, "Nest.HotPrefix");
        int helper = profiler.RegisterMethod(plugin, "Nest.Helper");
        int patch = profiler.RegisterMethod(other, "Other.Postfix");
        profiler.SetHookCost(new HookCost(0, 10, 5));
        profiler.SetCapturing(true);
        profiler.EndFrame(0, 1, 0);

        profiler.SetSamplingMask(hot, (1 << 30) - 1);
        ScopeToken skipped = profiler.Enter(hot, 100, true);
        profiler.Exit(profiler.Enter(helper, 110, true), 140);
        profiler.Exit(profiler.Enter(patch, 150, true), 170);
        profiler.Exit(skipped, 200);
        profiler.EndFrame(1_000, 2, 0);
        FrameStats frames = profiler.SnapshotFrames();
        CaptureSnapshot capture = profiler.SnapshotSession();
        Check(!skipped.Timed && frames.PluginTicks[plugin] == 0 && frames.PluginTicks[other] == 20 &&
            frames.OwnedTicks == 0 && capture.Methods[helper].Ticks == 30 && frames.PluginFrames[plugin] == 1,
            "calls inside a skipped call do not count as outermost for its mod or the mod total");

        profiler.SetSamplingMask(hot, 0);
        ScopeToken timed = profiler.Enter(hot, 1_100, true);
        profiler.Exit(profiler.Enter(helper, 1_110, true), 1_140);
        profiler.SetSamplingMask(patch, (1 << 30) - 1);
        profiler.Exit(profiler.Enter(patch, 1_150, true), 1_170);
        profiler.Exit(timed, 1_300);
        profiler.EndFrame(2_000, 3, 0);
        frames = profiler.SnapshotFrames();
        capture = profiler.SnapshotSession();
        Check(capture.NetTicks(hot) == 185 && frames.NetPluginTicks(plugin) == 185 && frames.NetOwnedTicks() == 185,
            "the cost of hooks nested in a timed call is removed from it");
    }

    private static void CheckGamePhase()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        profiler.SetCapturing(true);
        profiler.RecordGamePhase(9_000);
        profiler.EndFrame(0, 1, 0);
        // The frame the clock opened in also held preparation and calibration.
        profiler.RecordGamePhase(90_000);
        profiler.EndFrame(10_000, 2, 0);
        profiler.RecordGamePhase(4_000);
        profiler.EndFrame(20_000, 3, 0);
        profiler.RecordGamePhase(6_000);
        profiler.EndFrame(30_000, 4, 0);
        FrameStats frames = profiler.SnapshotFrames();
        Check(frames.GamePhase.Count == 2 && frames.GamePhase.TotalTicks == 10_000 && frames.GamePhase.MaximumTicks == 6_000,
            "the game phase is recorded only in frames that started inside the capture");
        string report = CaptureReport.Text(profiler.SnapshotSession(), profiler.SnapshotBackground(), frames, 1_000_000);
        Check(report.Contains("not OnGUI or rendering) in ms: average 5.00") &&
            report.Contains("No timing hooks") && !report.Contains("MODS BY"),
            "a capture without hooks reports frame and game-phase times only");
        Check(CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(), frames, 1_000_000)
            .Contains("\"game_phase_ms\":{\"frames\":2,\"average\":5,"), "the JSON summary includes the game phase");
    }

    private static void CheckSailWork()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int loader = profiler.RegisterPlugin("asset-only", "Asset Loader");
        int otherPlugin = profiler.RegisterPlugin("other", "Other Mod");
        int mod = profiler.RegisterMethod(otherPlugin, "UnexpectedModCallback");
        var clock = new SailWorkClock();
        profiler.SetCapturing(true);
        Check(!clock.Enter(profiler, 1), "game-side work before the first counted frame is omitted");
        profiler.EndFrame(10, 1, 0);
        Check(clock.Enter(profiler, 20) && !clock.Enter(profiler, 25), "nested sail callbacks do not count twice");
        profiler.Exit(profiler.Enter(mod, 30, true), 55);
        Check(clock.Exit(profiler, 90) == 45 && profiler.MainThreadTimedTicks == 25,
            "game-side timing subtracts time already credited to a mod callback");
        ScopeToken outer = profiler.Enter(mod, 100, true);
        Check(!clock.Enter(profiler, 110), "a mod callback already covers its nested game-side time");
        profiler.Exit(outer, 150);
        Check(clock.Enter(profiler, 160) && clock.Exit(profiler, 190) == 30 && profiler.MainThreadCalls(loader) == 0,
            "game-side time is observed while the asset's loader has no timed calls");

        var fields = SailRegistration.DirectPrefabs(typeof(Program).GetMethod(nameof(RegisterFixture),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static),
            typeof(FixtureRegistry).GetField(nameof(FixtureRegistry.Sails)), typeof(object)).ToArray();
        Check(fields.Length == 1 && fields[0].Key == 135 && fields[0].Value.Name == nameof(Asset),
            "only the field written directly into the native prefab registry establishes a provider");
    }

    private sealed class FixtureRegistry
    {
        public object[] Sails = new object[150];
        public object[] Other = new object[10];
    }

    private static readonly object Asset = new object();
    private static readonly object OtherAsset = new object();

    private static void RegisterFixture(FixtureRegistry registry)
    {
        registry.Sails[135] = Asset;
        registry.Other[5] = OtherAsset;
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
