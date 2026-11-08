using System;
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

        RuntimeBridge.Initialize(true, false);
        Instrumentation.Initialize("");

        RuntimeBridge.StartCapture();
        RuntimeBridge.BeginFrame(1);
        personal.GetType("FixtureTarget").GetMethod("Run").Invoke(null, null);
        personal.GetType("DynamicTarget").GetMethod("Run").Invoke(null, null);
        excluded.GetType("ExcludedTarget").GetMethod("Run").Invoke(null, null);

        Assembly late = Assembly.LoadFile(Path.GetFullPath(args[2]));
        late.GetType("LateFixtureEntry").GetMethod("InstallDynamic").Invoke(null, null);
        late.GetType("LateTarget").GetMethod("Run").Invoke(null, null);
        RuntimeBridge.StopCapture();

        string summary = RuntimeBridge.SessionSummaryJson();
        string coverage = RuntimeBridge.CoverageJson();
        Check(summary.Contains("FixturePatch.Prefix"), "declarative Harmony callback is measured");
        Check(summary.Contains("DynamicCallbacks.ArbitraryHook"), "dynamic Harmony callback is measured");
        Check(summary.Contains("LateCallbacks.AfterLoad"),
            "callback registered after instrumentation is measured");
        Check(coverage.Contains("Alarm Clock"), "personal fixture is in coverage");
        Check(coverage.Contains("FixturePatch.Prefix"), "coverage lists the exact instrumented callback");
        Check(coverage.Contains("Drop Safety") && coverage.Contains("LateCallbacks.AfterLoad"),
            "coverage includes a personal mod loaded during capture");
        Check(coverage.IndexOf("dinghies", StringComparison.OrdinalIgnoreCase) < 0,
            "modified Dinghies fixture is excluded");
        Check(RuntimeBridge.InstrumentedPlugins().SequenceEqual(new[] { "Alarm Clock", "Drop Safety" }),
            "only the personal fixtures are registered");

        Console.WriteLine($"{passed} passed, {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
