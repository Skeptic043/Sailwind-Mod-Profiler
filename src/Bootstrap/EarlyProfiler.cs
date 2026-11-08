using System;
using BepInEx;
using BepInEx.Logging;

namespace SailwindModProfiler.Runtime
{
    internal static class EarlyProfiler
    {
        internal const string PluginGuid = "com.skeptic043.sailwind.modprofiler";
        private static bool initialized;

        internal static ManualLogSource Log { get; private set; }

        internal static void Initialize(bool armed, bool captureStartup, string deepGuid)
        {
            if (initialized) return;
            initialized = true;
            Log = Logger.CreateLogSource("Sailwind Mod Profiler Runtime");
            try
            {
                RuntimeBridge.Initialize(armed, captureStartup);
                if (!armed)
                {
                    Log.LogInfo("Profiler is not armed. No mod methods will be patched this run.");
                    return;
                }
                Instrumentation.Initialize(deepGuid);
            }
            catch (Exception error)
            {
                RuntimeBridge.Disable("runtime initialization failed: " + error.GetBaseException().Message);
                Log.LogError("Profiler runtime is inactive: " + error);
            }
        }
    }
}
