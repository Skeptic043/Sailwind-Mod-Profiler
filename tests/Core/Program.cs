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
        Check(!PersonalModCatalog.TryGet("com.skeptic043.sailwind.custompaintings", out _),
            "modified Custom Paintings plugin is excluded");
        Check(!PersonalModCatalog.TryGet("com.skeptic043.sailwind.lanternfuelcontrol", out _),
            "unreleased Lantern Fuel Control plugin is excluded");
        Check(!PersonalModCatalog.TryGet("somebody.else.mod", out _), "third-party plugin is excluded");

        var profiler = new ProfilerAccumulator(methodCapacity: 8, pluginCapacity: 4);
        int plugin = profiler.RegisterPlugin("personal", "Personal");
        int outer = profiler.RegisterMethod(plugin, "Personal.Plugin.Update");
        int inner = profiler.RegisterMethod(plugin, "Personal.Helper.Tick");
        profiler.SetCapturing(true);
        var outerScope = profiler.Enter(outer, 100, threadId: 1, frame: 7);
        var innerScope = profiler.Enter(inner, 110, threadId: 1, frame: 7);
        profiler.Exit(innerScope, 130, threadId: 1, frame: 7);
        profiler.Exit(outerScope, 160, threadId: 1, frame: 7);

        var frame = profiler.DrainFrame(7);
        Check(frame.Methods[outer].Calls == 1 && frame.Methods[outer].Ticks == 60,
            "outer method time is recorded");
        Check(frame.Methods[inner].Calls == 1 && frame.Methods[inner].Ticks == 20,
            "nested method time is recorded");
        Check(frame.Plugins[plugin].Calls == 1 && frame.Plugins[plugin].Ticks == 60,
            "nested calls are not double-counted in plugin total");
        Check(frame.OwnedTicks == 60, "nested calls are not double-counted in owned total");

        profiler.SetCapturing(false);
        var inactive = profiler.Enter(outer, 200, threadId: 1, frame: 8);
        profiler.Exit(inactive, 250, threadId: 1, frame: 8);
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
