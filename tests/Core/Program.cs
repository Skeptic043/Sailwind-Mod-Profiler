using System;
using System.Globalization;
using SailwindModProfiler.Runtime;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Main()
    {
        Check(PersonalModCatalog.TryGet("com.skeptic043.sailwind.alarmclock", out var alarm) &&
            alarm.Name == "Alarm Clock", "personal Alarm Clock is selected");
        Check(PersonalModCatalog.TryGet("local.sailwind.fastforward", out _), "legacy Fast Forward is selected");
        Check(PersonalModCatalog.TryGet("local.sailwind.radio", out _), "legacy Radio is selected");
        Check(PersonalModCatalog.TryGet("skeptic043.sailwind.receiptalert", out _), "legacy Receipt Alert is selected");
        Check(!PersonalModCatalog.TryGet("com.skeptic043.sailwind.dinghiesfixes", out _),
            "modified Dinghies plugin is excluded");
        Check(!PersonalModCatalog.TryGet("com.skeptic043.sailwind.shatteredseascompatibility", out _),
            "modified Shattered Seas plugin is excluded");
        Check(PersonalModCatalog.TryGet("com.skeptic043.sailwind.custompaintings", out var paintings) &&
            paintings.Name == "Custom Paintings", "personal Custom Paintings is selected");
        Check(!PersonalModCatalog.TryGet("com.skeptic043.sailwind.lanternfuelcontrol", out _),
            "unreleased Lantern Fuel Control plugin is excluded");
        Check(!PersonalModCatalog.TryGet("somebody.else.mod", out _), "third-party plugin is excluded");

        var profiler = new ProfilerAccumulator(methodCapacity: 8, pluginCapacity: 4);
        int plugin = profiler.RegisterPlugin("personal", "Personal");
        int outer = profiler.RegisterMethod(plugin, "Personal.Plugin.Update");
        int inner = profiler.RegisterMethod(plugin, "Personal.Helper.Tick");
        profiler.SetCapturing(true);
        var outerScope = profiler.Enter(outer, 100, mainThread: true);
        var innerScope = profiler.Enter(inner, 110, mainThread: true);
        profiler.Exit(innerScope, 130, frame: 7);
        profiler.Exit(outerScope, 160, frame: 7);

        var frame = profiler.DrainFrame(7);
        Check(frame.Methods[outer].Calls == 1 && frame.Methods[outer].Ticks == 60,
            "outer method time is recorded");
        Check(frame.Methods[inner].Calls == 1 && frame.Methods[inner].Ticks == 20,
            "nested method time is recorded");
        Check(frame.Plugins[plugin].Calls == 1 && frame.Plugins[plugin].Ticks == 60,
            "nested calls are not double-counted in plugin total");
        Check(frame.OwnedTicks == 60, "nested calls are not double-counted in owned total");
        string hotspots = CaptureJson.Hotspots(frame, profiler.SnapshotBackground(), 1_000_000);
        Check(hotspots.Contains("\"type\":\"hotspots\"") &&
            hotspots.Contains("Personal.Plugin.Update") && hotspots.Contains("\"average_us\":60"),
            "ranked hotspot report includes ordinary method totals and averages");
        Check(hotspots.IndexOf("Personal.Plugin.Update", StringComparison.Ordinal) <
            hotspots.IndexOf("Personal.Helper.Tick", StringComparison.Ordinal),
            "hotspot report ranks methods by inclusive time");

        int worker = profiler.RegisterMethod(plugin, "Personal.Decoder.Run");
        profiler.Exit(profiler.Enter(worker, 200, mainThread: false), 900_200, frame: -1);
        string summary = CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(), 1_000_000);
        string mainSection = summary.Substring(0, summary.IndexOf("\"background\"", StringComparison.Ordinal));
        Check(!mainSection.Contains("Personal.Decoder.Run") &&
            summary.Contains("\"background\":{\"owned_ms\":900,"),
            "background-thread time is reported apart from main-thread frame cost");
        string ranked = CaptureJson.Hotspots(profiler.SnapshotSession(), profiler.SnapshotBackground(), 1_000_000);
        Check(ranked.IndexOf("Personal.Decoder.Run", StringComparison.Ordinal) >
            ranked.IndexOf("\"background_by_total\"", StringComparison.Ordinal),
            "background methods are ranked only in the background hotspot list");

        int sample = profiler.RegisterMethod(plugin, "Personal.Filter.Sample");
        Check(profiler.TakeHighFrequency(1_000_000, 1_000_000, 1000).Length == 0, "first rate check sets a baseline");
        for (int i = 0; i < 2000; i++)
            profiler.Exit(profiler.Enter(sample, 0, mainThread: false), 1, frame: -1);
        profiler.Exit(profiler.Enter(outer, 0, mainThread: true), 1, frame: 9);
        int[] fast = profiler.TakeHighFrequency(2_000_000, 1_000_000, 1000);
        Check(fast.Length == 1 && fast[0] == sample, "only a method above the call-rate limit is selected");
        profiler.MarkUnhooked(sample);
        Check(!profiler.Enter(sample, 0, mainThread: false).Active, "an unhooked method is no longer timed");
        summary = CaptureJson.Summary(profiler.SnapshotSession(), profiler.SnapshotBackground(), 1_000_000);
        Check(summary.Contains("\"method\":\"Personal.Filter.Sample\",\"calls_before_unhook\":2000") &&
            !summary.Contains("{\"name\":\"Personal.Filter.Sample\""),
            "summary lists an unhooked method separately from measured methods");
        Check(CaptureJson.Frame(profiler.DrainFrame(9), 1_000_000).IndexOf("Personal.Filter.Sample",
            StringComparison.Ordinal) < 0, "per-frame records omit an unhooked method");

        var spanning = profiler.Enter(worker, 0, mainThread: false);
        profiler.ResetSession();
        profiler.SetCapturing(true);
        var fresh = profiler.Enter(outer, 10, mainThread: false);
        Check(fresh.PluginOutermost && fresh.OwnedOutermost,
            "a call left running by the previous capture does not nest calls in the next one");
        profiler.Exit(fresh, 20, frame: -1);
        profiler.Exit(spanning, 5_000_000, frame: -1);
        FrameCapture restarted = profiler.SnapshotBackground();
        Check(restarted.Methods[worker].Calls == 0 && restarted.OwnedTicks == 10,
            "a call left running by the previous capture is not recorded in the next one");

        profiler.SetCapturing(false);
        var inactive = profiler.Enter(outer, 200, mainThread: true);
        profiler.Exit(inactive, 250, frame: 8);
        Check(profiler.DrainFrame(8).OwnedTicks == 0, "disabled capture records nothing");

        CultureInfo prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string json = CaptureJson.Frame(frame, 1_000_000);
            Check(json.Contains("\"owned_ms\":0.06"), "JSON numbers are culture invariant");
        }
        finally { CultureInfo.CurrentCulture = prior; }

        Console.WriteLine($"{passed} passed, {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
