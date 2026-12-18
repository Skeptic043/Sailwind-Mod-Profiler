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
        CheckStutters();
        CheckRunHistory();
        CheckVisualsAndCensus();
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
        string hotspots = CaptureJson.Hotspots(session, profiler.SnapshotBackground(), 1_000_000);
        Check(hotspots.Contains("\"type\":\"hotspots\"") &&
            hotspots.Contains("Personal.Plugin.Update") && hotspots.Contains("\"average_us\":60"),
            "ranked hotspot report includes ordinary method totals and averages");
        Check(hotspots.IndexOf("Personal.Plugin.Update", StringComparison.Ordinal) <
            hotspots.IndexOf("Personal.Helper.Tick", StringComparison.Ordinal),
            "hotspot report ranks methods by inclusive time");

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
        string sampledText = CaptureReport.Text(Result(profiler), new ReportOptions());
        Check(sampledText.Contains("SAMPLED METHODS (BACKGROUND THREADS)") &&
            sampledText.Contains("Personal.Filter.Sample: 100001 calls") &&
            sampledText.Contains("skipped calls are estimated"), "the text report keeps sampled coverage visible");

        CultureInfo prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Check(CaptureJson.Summary(session, profiler.SnapshotBackground(), stats, 1_000_000)
                .Contains("\"owned_ms\":0.06"), "JSON numbers are culture invariant");
            CaptureResult result = Result(profiler, new[] { "Asset Loader: no timed calls" });
            result.Main = session;
            result.Frames = stats;
            string report = CaptureReport.Text(result, new ReportOptions { ThresholdMs = 0.05 });
            Check(report.Contains("0.060") && report.Contains("Personal: Personal.Plugin.Update") &&
                report.Contains("Frame      1.0 ms (1000 fps)"), "text report ranks mods and methods");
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

        string report = CaptureReport.Details(Result(profiler));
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
        CaptureResult result = Result(profiler);
        profiler.ResetSession();
        Check(profiler.SnapshotSession().Cost.Inner == 0.5, "the measured hook cost carries over to the next capture");
        string report = CaptureReport.Text(result, new ReportOptions());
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
        // A game phase before the frame clock opens belongs to no counted frame.
        profiler.RecordGamePhase(9_000);
        profiler.EndFrame(0, 1, 0);
        profiler.RecordGamePhase(5_000);
        profiler.EndFrame(10_000, 2, 0);
        profiler.RecordGamePhase(4_000);
        profiler.EndFrame(20_000, 3, 0);
        profiler.RecordGamePhase(6_000);
        profiler.EndFrame(30_000, 4, 0);
        FrameStats frames = profiler.SnapshotFrames();
        Check(frames.GamePhase.Count == 3 && frames.GamePhase.TotalTicks == 15_000 && frames.GamePhase.MaximumTicks == 6_000,
            "the game phase is recorded for every counted frame and none before the clock opens");
        string report = CaptureReport.Text(Result(profiler), new ReportOptions());
        Check(report.Contains("not OnGUI or rendering) in ms: average 5.00") &&
            report.Contains("No timing hooks") && !report.Contains("MODS BY"),
            "a capture without hooks reports frame and game-phase times only");
        Check(CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(), frames, 1_000_000)
            .Contains("\"game_phase_ms\":{\"frames\":3,\"average\":5,"), "the JSON summary includes the game phase");
    }

    private static CaptureResult Result(ProfilerAccumulator profiler, string[] untimed = null) => new CaptureResult
    {
        Main = profiler.SnapshotSession(),
        Background = profiler.SnapshotBackground(),
        Frames = profiler.SnapshotFrames(),
        Frequency = 1_000_000,
        UntimedPlugins = untimed ?? new string[0],
        ProfiledMods = profiler.SnapshotSession().Plugins.Length
    };

    // Stutters are frames over the multiplier times the whole capture's median, each told apart by what was in it.
    private static void CheckStutters()
    {
        var profiler = new ProfilerAccumulator(frequency: 1_000_000);
        int vittles = profiler.RegisterPlugin("vittles", "Vittles");
        profiler.RegisterPlugin("quiet", "Quiet Mod");
        profiler.RegisterPlugin("other", "Other Mod");
        int update = profiler.RegisterMethod(vittles, "Vittles.VittlesPlugin.Update()");
        profiler.SetStutterMultiplier(2);
        profiler.SetCapturing(true);
        long clock = 0;
        profiler.EndFrame(clock, 0, 0);
        for (int frame = 1; frame <= 1000; frame++)
        {
            long length = 10_000;
            int collections = 0;
            if (frame == 200 || frame == 500 || frame == 800)
            {
                length = 30_000;
                profiler.Exit(profiler.Enter(update, clock + 1_000, true), clock + 19_000);
            }
            else if (frame == 900) { length = 25_000; collections = 1; }
            else if (frame == 950) length = 25_000;
            else if (frame == 960) length = 19_000;
            profiler.RecordGamePhase(4_000);
            clock += length;
            profiler.EndFrame(clock, frame, collections);
        }
        FrameStats frames = profiler.SnapshotFrames();
        Check(frames.Stutters.Length == 5 && frames.UnrecordedStutters == 0 &&
            frames.Stutters.All(frame => frame.UsualTicks == 10_000),
            "every frame over twice the frames around it is a stutter and nothing under it is");
        Check(frames.Stutters[0].Frame == 200 && frames.Stutters[0].StartTicks == 1_990_000 &&
            frames.Stutters[0].GamePhaseTicks == 4_000 && frames.Stutters[4].Frame == 950,
            "stutters keep their order, start time and game phase");

        CaptureResult result = Result(profiler);
        var options = new ReportOptions
        {
            Title = "Test run",
            LoadedMods = 4,
            Version = guid => guid == "vittles" ? "1.0.64" : null
        };
        string summary = CaptureReport.Summary(result, options);
        string flatSummary = string.Join(" ", summary.Split(new[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
        string[] lines = summary.Replace("\r\n", "\n").Split('\n');
        Check(lines.Contains("Stutters   5 (1 during garbage collection)") &&
            lines.Contains("See the README for details on how to read these numbers.") &&
            !summary.Contains("A stutter is a frame"),
            "the summary gives the stutter count in one line and leaves the explanations to the README");
        Check(!lines.Any(line => line.StartsWith("  Vittles 1.0.64  ")) && lines.Contains("  3 mods                   < 0.1"),
            "a mod under the threshold is not listed with a figure, even when it caused stutters");
        CaptureResult unhooked = Result(profiler);
        unhooked.Main = new ProfilerAccumulator(frequency: 1_000_000).SnapshotSession();
        string[] frameLines = CaptureReport.Summary(unhooked, options).Replace("\r\n", "\n").Split('\n');
        Check(frameLines.Contains("Frames detail: no mod times recorded.") &&
            frameLines.Contains("  0:01      30.0   10.0  -") && frameLines.Contains("  0:09      25.0   10.0  garbage collection"),
            "a Frames run shows its stutters without naming mods");
        int listedRows = Array.IndexOf(lines, "  Stutter  Frame  Usual  Most of it");
        Check(listedRows >= 0 && lines[listedRows + 1] == "  " + new string('─', lines[listedRows].Length - 2) &&
            lines.Contains("  0:01      30.0   10.0  Vittles 1.0.64 18.0") &&
            lines.Contains("  0:09      25.0   10.0  garbage collection") &&
            lines.Contains("  0:09      25.0   10.0  game or rendering"),
            "each stutter is one row with its time, usual frame and what took most of it");
        Check(!summary.Contains("VittlesPlugin.Update") &&
            CaptureReport.Details(result).Contains("  0:01      30.0  Vittles 18.0 (VittlesPlugin.Update)"),
            "stutter methods are kept for the details");
        int modRows = Array.IndexOf(lines, "  Mod code              ms/frame  of frame");
        Check(modRows >= 0 && lines[modRows + 1] == "  " + new string('─', lines[modRows].Length - 2) &&
            lines.Contains("  3 mods                   < 0.1"),
            "the remaining mods are summed up against the threshold");

        Check(!summary.Contains("DETAILS FOR MOD AUTHORS") && CaptureReport.Text(result, options).Contains("DETAILS FOR MOD AUTHORS"),
            "the method tables are kept out of the summary");

        Check(frames.Stutters.All(frame => frame.Plugins.Length <= 5 && frame.Methods.Length <= 5),
            "a stutter keeps only its heaviest mods and methods");
        FrameStats undetailed = profiler.SnapshotFrames();
        undetailed.Stutters = new SlowFrame[0];
        undetailed.UnrecordedStutters = 3;
        CaptureResult counted = Result(profiler);
        counted.Frames = undetailed;
        Check(CaptureReport.Summary(counted, options).Contains("Stutters   3"),
            "stutters counted without details still produce a report");

        options.ThresholdMs = 0.05;
        Check(CaptureReport.Summary(result, options).Contains("  Vittles 1.0.64           0.054      0.5%") &&
            CaptureReport.Summary(result, options).Contains("  2 other mods            < 0.05"),
            "a mod over the threshold is shown against the frame");

        string json = CaptureJson.SlowFrames(result.Main, frames, 1_000_000);
        Check(json.Contains("\"type\":\"stutters\",\"median_frame_ms\":10.25,\"multiplier\":2,\"unrecorded\":0") &&
            json.Contains("{\"frame\":200,\"at_s\":1.99,\"frame_ms\":30,\"usual_ms\":10,\"game_phase_ms\":4,\"owned_ms\":18,\"gc0\":0"),
            "the JSON file lists every stutter with its timing");

        // A long stretch of slower frames, as when the player moves somewhere heavier, is not a run of stutters;
        // a spike inside it still is.
        var slowdown = new ProfilerAccumulator(frequency: 1_000_000);
        slowdown.SetStutterMultiplier(2);
        slowdown.SetCapturing(true);
        long now = 0;
        slowdown.EndFrame(now, 0, 0);
        for (int frame = 1; frame <= 1200; frame++)
        {
            now += frame == 900 ? 40_000 : frame <= 600 ? 8_000 : 17_000;
            slowdown.EndFrame(now, frame, 0);
        }
        FrameStats slowed = slowdown.SnapshotFrames();
        Check(slowed.Stutters.Length == 1 && slowed.UnrecordedStutters == 0 && slowed.Stutters[0].Frame == 900 &&
            slowed.Stutters[0].UsualTicks == 17_000,
            "a lasting slowdown is not counted as stutters, but a spike within it is");

        var quarters = new ProfilerAccumulator(frequency: 1_000_000);
        quarters.SetCapturing(true);
        now = 0;
        quarters.EndFrame(now, 0, 0);
        for (int frame = 1; frame <= 400; frame++)
        {
            now += 8_000 + (frame - 1) / 100 * 2_000;
            quarters.EndFrame(now, frame, 0);
        }
        FrameStats spread = quarters.SnapshotFrames();
        var spreadResult = new CaptureResult
        {
            Main = quarters.SnapshotSession(), Background = quarters.SnapshotBackground(), Frames = spread,
            Frequency = 1_000_000
        };
        string spreadText = string.Join(" ", CaptureReport.Summary(spreadResult, new ReportOptions())
            .Split(new[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
        Check(spread.QuarterLowTicks == 8_000 && spread.QuarterHighTicks == 14_000 &&
            spreadText.Contains("Range 8.0-14.0 ms between quarters of the run"),
            "the report shows how much the run varied within itself");

        var speedup = new ProfilerAccumulator(frequency: 1_000_000);
        speedup.SetStutterMultiplier(2);
        speedup.SetCapturing(true);
        now = 0;
        speedup.EndFrame(now, 0, 0);
        for (int frame = 1; frame <= 1200; frame++)
        {
            now += frame == 606 ? 19_000 : frame <= 600 ? 17_000 : 8_000;
            speedup.EndFrame(now, frame, 0);
        }
        FrameStats sped = speedup.SnapshotFrames();
        Check(sped.Stutters.Length == 1 && sped.UnrecordedStutters == 0 && sped.Stutters[0].Frame == 606,
            "a stutter just after the frame rate rises keeps its details");
    }

    private static void CheckRunHistory()
    {
        RunSummary Run(string name, int minute, string detail, double frame, double game, int gc, params RunMod[] mods)
        {
            var run = new RunSummary
            {
                Name = name, Time = new DateTime(2026, 12, 15, 21, minute, 0), Detail = detail, ProfilerVersion = "0.2.0",
                GameVersion = "0.27", Resolution = "2560x1440", Seconds = 120, Frames = 13000,
                FrameMs = frame, GamePhaseMs = game, ModMs = detail == "Frames" ? (double?)null : 1.1,
                HookMs = detail == "Frames" ? 0 : 0.21, Collections = gc, Stutters = 4,
                MedianMs = frame - 0.2, WorstMs = frame + 30, QuarterLowMs = frame - 0.5, QuarterHighMs = frame + 0.5
            };
            run.Mods.AddRange(mods);
            return run;
        }
        RunMod Mod(string guid, string name, string version, double? ms) =>
            new RunMod { Guid = guid, Name = name, Version = version, MsPerFrame = ms };

        RunSummary older = Run("profile-20261215-211000", 10, "Frames", 8.3, 3.5, 60,
            Mod("console", "Sailwind\tConsole", "1.1.1", null));
        RunSummary newer = Run("profile-20261215-211700", 17, "Boundary", 9.6, 4.8, 450,
            Mod("console", "Sailwind Console", "1.1.2", 0.01), Mod("kemy", "Kemy's Furniture", "1.7.1", 1.06));
        RunSummary parsed = RunSummary.Parse(older.Serialize());
        Check(parsed != null && parsed.Mods.Count == 1 && parsed.Mods[0].Name == "Sailwind Console" &&
            parsed.Mods[0].MsPerFrame == null && parsed.ModMs == null && parsed.FrameMs == 8.3 &&
            parsed.Time == older.Time && parsed.MedianMs == 8.1 && parsed.QuarterLowMs == 7.8 && parsed.QuarterHighMs == 8.8 &&
            parsed.WorstMs == 38.3, "a run summary reads back what was saved");
        Check(RunSummary.Parse("not a run") == null, "text that is not a run summary is ignored");
        RunSummary saved = RunSummary.Parse("time=2026-12-16T10:25:00\nframes=100\nframe_ms=10.5\n");
        Check(saved != null && saved.MedianMs == 0 &&
            RunHistory.SideBySide(new[] { saved }, 0.1).Contains("  Range ms     -"),
            "a run saved by 0.2.0 shows its missing figures as dashes");

        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "profiler-runs-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunHistory.Save(directory, older);
            RunHistory.Save(directory, newer);
            System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "profile-20261215-211900.run"), "broken");
            var runs = RunHistory.Load(directory, 5);
            Check(runs.Count == 2 && runs[0].Name == newer.Name, "recent runs load newest first and unreadable ones are left out");
            string compare = RunHistory.Compare(runs, 0.1);
            string[] lines = compare.Replace("\r\n", "\n").Split('\n');
            Check(lines.Contains("  15 Dec 21:17   Boundary  9.6*    9.1-10.1    4         2") &&
                lines.Contains("  15 Dec 21:10   Frames    8.3     7.8-8.8     4         1") &&
                lines.Contains(RunHistory.HookNote),
                "runs are listed in one table, with hooked frame times marked");
            Check(lines.Contains("  15 Dec 21:10 \u2192 21:17") &&
                lines.Contains("    - Detail changed: Frames \u2192 Boundary (frame times not compared across Detail modes)") &&
                lines.Contains("    - added Kemy's Furniture 1.7.1") &&
                lines.Contains("    - updated Sailwind Console 1.1.1 to 1.1.2") &&
                !compare.Contains("+1.3 ms"),
                "the comparison lists mod changes as bullets and notes Detail changes without comparing frame times");
            RunSummary earliest = Run("profile-20261215-210500", 5, "Frames", 8.0, 3.4, 58);
            RunSummary later = Run("profile-20261215-212000", 20, "Frames", 9.8, 4.4, 61);
            later.Time = new DateTime(2026, 12, 16, 14, 15, 0);
            string[] sameDetailLines = RunHistory.Compare(new[] { later, older, earliest }, 0.1)
                .Replace("\r\n", "\n").Split('\n');
            Check(sameDetailLines.Contains("  15 Dec 21:05 \u2192 21:10") &&
                sameDetailLines.Contains("    - Frame time: +0.3 ms slower (8.0 \u2192 8.3 ms), within range") &&
                sameDetailLines.Contains("  15 Dec 21:10 \u2192 16 Dec 14:15") &&
                sameDetailLines.Contains("    - Frame time: +1.5 ms slower (8.3 \u2192 9.8 ms)") &&
                sameDetailLines.Any(line => line.StartsWith("    - removed Sailwind") && line.EndsWith("1.1.1")) &&
                !sameDetailLines.Contains(RunHistory.HookNote),
                "frame differences show direction and span, and cross-day pairs include both dates");

            BreakdownBar hookedBar = RunHistory.BuildBar(newer, 0.1);
            BreakdownBar framesRunBar = RunHistory.BuildBar(older, 0.1);
            Check(hookedBar.TotalMs == 9.6 &&
                hookedBar.Segments.Any(s => s.Kind == BreakdownKind.Mod && s.Label == "Kemy's Furniture") &&
                !hookedBar.Segments.Any(s => s.Label == "Sailwind Console") &&
                hookedBar.Segments.Any(s => s.Kind == BreakdownKind.OtherMods) &&
                hookedBar.Segments.Any(s => s.Kind == BreakdownKind.Hooks) &&
                hookedBar.Segments.Any(s => s.Kind == BreakdownKind.Game) &&
                hookedBar.Segments.Any(s => s.Kind == BreakdownKind.Render) &&
                Math.Abs(hookedBar.Segments.Sum(s => s.Share) - 1.0) < 0.001 &&
                framesRunBar.Segments.Length == 2 &&
                framesRunBar.Segments[0].Kind == BreakdownKind.Game &&
                framesRunBar.Segments[1].Kind == BreakdownKind.Render,
                "saved run summaries build breakdown bars matching This run for both Boundary and Frames runs");
            Check(!compare.Contains("Furniture +") && !compare.Contains("1.1.2 +"), "mod costs are compared only between runs that both timed mods");
            Check(lines[0] == "For the most accurate results, compare profiler runs taken in the same place doing the same activities" &&
                !compare.Contains("Repeat runs"), "the comparison advice comes first");
            int header = Array.FindIndex(lines, line => line.StartsWith("  Run "));
            Check(header >= 0 && lines[header + 1] == "  " + new string('─', lines[header].Length - 2),
                "the comparison table header is underlined");

            string side = RunHistory.SideBySide(new[] { older, newer }, 0.1);
            string[] sideLines = side.Replace("\r\n", "\n").Split('\n');
            int sideHeader = Array.IndexOf(sideLines, "               15 Dec 21:10  15 Dec 21:17");
            Check(sideHeader >= 0 && sideLines[sideHeader + 1] == "  " + new string('─', sideLines[sideHeader].Length - 2) &&
                sideLines.Contains("  Detail       Frames        Boundary") &&
                sideLines.Contains("  Frame ms     8.3           9.6*") &&
                sideLines.Contains("  Range ms     7.8-8.8       9.1-10.1") &&
                sideLines.Contains("  Mod code ms  -             1.10") &&
                sideLines.Contains("  GC           60            450") &&
                sideLines.Contains(RunHistory.HookNote) &&
                !side.Contains("Median") && !side.Contains("Worst") && !side.Contains("Resolution") &&
                !side.Contains("Game version") && !side.Contains("Seconds"),
                "selected runs are shown side by side, one column each");
            Check(sideLines.Contains("  Kemy's Furniture    not loaded    1.06") && !side.Contains("Sailwind Console"),
                "side by side lists mods over the threshold or missing from a run");

            string[] fitted = CaptureReport.Fit("short\n  one two three four\nabcdefghijkl", 10);
            Check(fitted.SequenceEqual(new[] { "short", "  one two", "  three", "  four", "abcdefghij", "kl" }),
                "long lines wrap to the window width under their own indent");
        }
        finally { if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true); }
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

    private static void CheckVisualsAndCensus()
    {
        const long Freq = 1_000_000;
        var profiler = new ProfilerAccumulator(methodCapacity: 16, pluginCapacity: 4, frequency: Freq);
        int heavy = profiler.RegisterPlugin("com.example.heavy", "Heavy Mod");
        int light = profiler.RegisterPlugin("com.example.light", "Light Mod");
        int[] heavyMethods = Enumerable.Range(0, 8)
            .Select(i => profiler.RegisterMethod(heavy, "Heavy.Worker.Step" + i))
            .ToArray();
        int lightMethod = profiler.RegisterMethod(light, "Light.Tiny.Tick");
        profiler.SetCapturing(true);

        long now = 10_000;
        profiler.EndFrame(now, 1, 0);
        for (int frame = 0; frame < 200; frame++)
        {
            long frameStart = now;
            // Heavy mod runs ~3 ms/frame across 8 methods; Light mod runs ~0.04 ms/frame.
            for (int m = 0; m < heavyMethods.Length; m++)
            {
                long dur = (8 - m) * 80; // total 2880 us = 2.88 ms
                var token = profiler.Enter(heavyMethods[m], now, true);
                now += dur;
                profiler.Exit(token, now);
            }
            var lightToken = profiler.Enter(lightMethod, now, true);
            now += 40;
            profiler.Exit(lightToken, now);

            // Inject a mod stutter on frame 60, a GC stutter on frame 120, and a game stutter on frame 160.
            int gc = 0;
            if (frame == 60)
            {
                var spike = profiler.Enter(heavyMethods[0], now, true);
                now += 40_000;
                profiler.Exit(spike, now);
            }
            else if (frame == 120)
            {
                now += 35_000;
                gc = 1;
            }
            else if (frame == 160)
            {
                now += 35_000;
            }

            long gameElapsed = (now - frameStart) + 4_000; // ~7 ms game phase normally
            profiler.RecordGamePhase(gameElapsed);
            now = frameStart + gameElapsed + 5_000; // +5 ms render
            profiler.EndFrame(now, frame + 2, gc);
        }

        var result = new CaptureResult
        {
            Main = profiler.SnapshotSession(),
            Background = profiler.SnapshotBackground(),
            Frames = profiler.SnapshotFrames(),
            Frequency = Freq,
            ProfiledMods = 2,
            ProfiledGuids = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "com.example.heavy", "com.example.light"
            },
            Census = new SceneCensusSnapshot
            {
                ActiveCloth = 14,
                TotalCloth = 18,
                AwakeRigidbodies = 25,
                TotalRigidbodies = 190,
                ActiveLights = 9,
                PlayingAudio = 6,
                TopPhysicsRoots = new[]
                {
                    new SceneRootCount { Name = "Dhow", Rigidbodies = 64 },
                    new SceneRootCount { Name = "IslandPort", Rigidbodies = 42 }
                }
            }
        };
        var options = new ReportOptions { Title = "Test run", LoadedMods = 2, ThresholdMs = 0.1 };

        // 1. Stacked frame bar
        BreakdownBar frameBar = CaptureVisuals.BuildFrameBar(result, options);
        Check(frameBar.Segments.Any(s => s.Kind == BreakdownKind.Mod && s.Label == "Heavy Mod") &&
            !frameBar.Segments.Any(s => s.Label == "Light Mod") &&
            frameBar.Segments.Any(s => s.Kind == BreakdownKind.OtherMods) &&
            frameBar.Segments.Any(s => s.Kind == BreakdownKind.Game && s.MsPerFrame > 0) &&
            frameBar.Segments.Any(s => s.Kind == BreakdownKind.Render && s.MsPerFrame > 0) &&
            Math.Abs(frameBar.Segments.Sum(s => s.Share) - 1.0) < 0.001,
            "frame breakdown bar lists mods above threshold, folds smaller mods into Other mods, and sums to 100%");

        // 2. Per-mod method drill-down bar
        BreakdownBar methodBar = CaptureVisuals.BuildModMethodBar(result, heavy, maxMethods: 6);
        Check(methodBar.Segments.Length == 7 &&
            methodBar.Segments[0].Label == "Worker.Step0" &&
            methodBar.Segments[6].Kind == BreakdownKind.OtherMethods &&
            Math.Abs(methodBar.Segments.Sum(s => s.Share) - 1.0) < 0.001,
            "per-mod method bar shows top methods and folds the rest into Other methods");

        // 3. Unhooked Frames run breakdown bar
        var framesOnly = new CaptureResult
        {
            Main = new CaptureSnapshot(new MetricSnapshot[0], new MetricSnapshot[0], new int[0], new string[0],
                new string[0], new string[0], 0, default),
            Background = new CaptureSnapshot(new MetricSnapshot[0], new MetricSnapshot[0], new int[0], new string[0],
                new string[0], new string[0], 0, default),
            Frames = result.Frames,
            Frequency = Freq,
            Census = result.Census
        };
        BreakdownBar framesBar = CaptureVisuals.BuildFrameBar(framesOnly, options);
        Check(framesBar.Segments.Length == 2 &&
            framesBar.Segments[0].Kind == BreakdownKind.Game &&
            framesBar.Segments[1].Kind == BreakdownKind.Render,
            "Frames breakdown bar splits cleanly into Game and Render");

        // 4. Post-capture timeline buckets & stutter attribution
        TimelineView timeline = CaptureVisuals.BuildTimeline(result);
        Check(timeline.Buckets.Length == 120 &&
            timeline.Buckets.Any(b => b.StutterCause == TimelineCause.Mod && b.CulpritPlugin == heavy) &&
            timeline.Buckets.Any(b => b.StutterCause == TimelineCause.GarbageCollection) &&
            timeline.Buckets.Any(b => b.StutterCause == TimelineCause.GameOrRender),
            "timeline caps at 120 buckets and attributes mod, GC, and game/render stutters");

        // 5. Mod filter in CaptureReport.Details
        string filtered = CaptureReport.Details(result, heavy);
        string unfiltered = CaptureReport.Details(result);
        Check(filtered.Contains("(filtered to Heavy Mod)") &&
            filtered.Contains("Heavy.Worker.Step0") &&
            !filtered.Contains("Light.Tiny.Tick") &&
            unfiltered.Contains("Light.Tiny.Tick"),
            "Details method tables filter cleanly to a selected mod while unfiltered details keep all mods");

        // 6. Scene census in Summary, Details (both hooked and Frames), and RunSummary round-trip
        string summary = CaptureReport.Summary(result, options);
        string framesDetails = CaptureReport.Details(framesOnly);
        Check(summary.Contains("Scene      14/18 cloth \u00b7 25/190 awake rigidbodies \u00b7 9 lights \u00b7 6 audio") &&
            unfiltered.Contains("SCENE CENSUS") && unfiltered.Contains("64  Dhow") &&
            framesDetails.Contains("SCENE CENSUS") && framesDetails.Contains("42  IslandPort"),
            "scene census appears in Summary and Details for both hooked and Frames runs");

        var withCensus = new RunSummary
        {
            Name = "profile-20261218-140000",
            Time = new DateTime(2026, 12, 18, 14, 0, 0),
            Detail = "Frames",
            Frames = 200,
            FrameMs = 12.0,
            GamePhaseMs = 7.0,
            SceneClothActive = 14,
            SceneClothTotal = 18,
            SceneRbAwake = 25,
            SceneRbTotal = 190,
            SceneLights = 9,
            SceneAudio = 6
        };
        var withoutCensus = new RunSummary
        {
            Name = "profile-20261218-130000",
            Time = new DateTime(2026, 12, 18, 13, 0, 0),
            Detail = "Frames",
            Frames = 200,
            FrameMs = 11.5,
            GamePhaseMs = 6.8
        };
        RunSummary reparsed = RunSummary.Parse(withCensus.Serialize());
        string side = RunHistory.SideBySide(new[] { withoutCensus, withCensus }, 0.1);
        Check(reparsed != null && reparsed.HasSceneCensus &&
            reparsed.SceneClothActive == 14 && reparsed.SceneClothTotal == 18 &&
            reparsed.SceneRbAwake == 25 && reparsed.SceneRbTotal == 190 &&
            reparsed.SceneLights == 9 && reparsed.SceneAudio == 6 &&
            side.Contains("  Cloth        -             14/18") &&
            side.Contains("  Rigidbodies  -             25/190") &&
            side.Contains("  Lights/Audio -             9 / 6"),
            "scene census persists in .run summaries and compares cleanly alongside older runs");

        Check(Plugin.ValidateCaptureRequest(Detail.Deep, "") != null &&
            Plugin.ValidateCaptureRequest(Detail.Deep, "   ") != null &&
            Plugin.ValidateCaptureRequest(Detail.Deep, "MyMod") == null &&
            Plugin.ValidateCaptureRequest(Detail.Boundary, "") == null &&
            Plugin.ValidateCaptureRequest(Detail.Frames, "") == null,
            "Deep detail requires at least one mod in Mods while Boundary and Frames allow empty Mods");
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
