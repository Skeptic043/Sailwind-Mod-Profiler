using BepInEx.Logging;

namespace SailwindModProfiler.Runtime
{
    internal static class EarlyProfiler
    {
        internal const string PluginGuid = "com.skeptic043.sailwind.modprofiler";
        private static bool initialized;

        internal static ManualLogSource Log { get; private set; }

        internal static void Initialize()
        {
            if (initialized) return;
            initialized = true;
            Log = Logger.CreateLogSource("Sailwind Mod Profiler Runtime");
            RuntimeBridge.Initialize();
        }
    }
}
