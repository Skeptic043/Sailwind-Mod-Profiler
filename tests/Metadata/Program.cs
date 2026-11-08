using System;
using System.Linq;
using Mono.Cecil;

internal static class Program
{
    private const string Guid = "com.skeptic043.sailwind.modprofiler";
    private static int passed;
    private static int failed;

    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Expected the plugin assembly path.");
        using (AssemblyDefinition plugin = AssemblyDefinition.ReadAssembly(args[0]))
        {
            string[] pluginReferences = References(plugin);
            Check(pluginReferences.Contains("BepInEx") && pluginReferences.Contains("0Harmony") &&
                pluginReferences.Any(name => name.StartsWith("UnityEngine", StringComparison.Ordinal)),
                "plugin contains its loader, instrumentation and Unity dependencies");
            Check(!pluginReferences.Contains("Mono.Cecil") && !pluginReferences.Contains("SailwindModProfiler.Bootstrap"),
                "plugin has no preloader assembly dependency");
            Check(plugin.MainModule.GetType("SailwindModProfiler.Runtime.RuntimeBridge") != null &&
                plugin.MainModule.GetType("SailwindModProfiler.Runtime.Instrumentation") != null,
                "plugin contains the profiling runtime");

            TypeDefinition pluginType = plugin.MainModule.GetType("SailwindModProfiler.Plugin");
            CustomAttribute metadata = pluginType?.CustomAttributes.FirstOrDefault(attribute =>
                attribute.AttributeType.FullName == "BepInEx.BepInPlugin");
            Check(metadata != null && metadata.ConstructorArguments.Count == 3 &&
                (string)metadata.ConstructorArguments[0].Value == Guid &&
                (string)metadata.ConstructorArguments[2].Value == "0.1.1",
                "plugin metadata has the expected GUID and version");
        }

        Console.WriteLine($"{passed} passed, {failed} failed");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static string[] References(AssemblyDefinition assembly) =>
        assembly.MainModule.AssemblyReferences.Select(reference => reference.Name).ToArray();

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + name); }
        else { failed++; Console.WriteLine("FAIL: " + name); }
    }
}
