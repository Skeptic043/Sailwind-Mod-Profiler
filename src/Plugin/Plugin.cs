using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using SailwindModProfiler.Runtime;
using UnityEngine;
using UnityEngine.Profiling;

namespace SailwindModProfiler
{
    [BepInPlugin(Guid, PluginName, Version)]
    [BepInProcess("Sailwind.exe")]
    [DefaultExecutionOrder(-32000)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.skeptic043.sailwind.modprofiler";
        public const string PluginName = "Sailwind Mod Profiler";
        public const string Version = "0.1.4";

        private ConfigEntry<bool> armOnStartup;
        private ConfigEntry<bool> captureStartup;
        private ConfigEntry<KeyCode> toggleKey;
        private ConfigEntry<int> captureSeconds;
        private StreamWriter output;
        private string outputName;
        private float captureStarted;
        private int previousFrame = -1;
        private int previousCollections;

        private void Awake()
        {
            armOnStartup = Config.Bind("Capture", "ArmOnStartup", true,
                "Install timing hooks when the profiler loads. Changing this setting requires a game restart.");
            captureStartup = Config.Bind("Capture", "CaptureStartup", true,
                "Begin collecting measurements as soon as instrumentation is ready.");
            toggleKey = Config.Bind("Controls", "ToggleKey", KeyCode.F10,
                "Start or stop a profiler capture.");
            captureSeconds = Config.Bind("Capture", "CaptureSeconds", 120,
                new ConfigDescription("Automatically stop a capture after this many seconds. Set zero to stop only with the toggle key.",
                    new AcceptableValueRange<int>(0, 600)));

            EarlyProfiler.Initialize(armOnStartup.Value, captureStartup.Value);
            RuntimeBridge.SetMainThread(Thread.CurrentThread.ManagedThreadId);
            if (!RuntimeBridge.Available)
            {
                Logger.LogError("The profiler runtime is inactive" +
                    (string.IsNullOrEmpty(RuntimeBridge.Problem) ? "." : ": " + RuntimeBridge.Problem));
                enabled = false;
                return;
            }
            if (!RuntimeBridge.Armed)
            {
                Logger.LogInfo("Profiler is not armed. Enable ArmOnStartup and restart Sailwind to profile mods.");
                return;
            }
            if (RuntimeBridge.Capturing) OpenCapture("startup");
            string[] plugins = RuntimeBridge.InstrumentedPlugins();
            Logger.LogInfo("Profiler ready for " + plugins.Length + " personal mod" +
                (plugins.Length == 1 ? "" : "s") + ". Toggle: " + toggleKey.Value + ".");
        }

        private void Update()
        {
            if (!RuntimeBridge.Available || !RuntimeBridge.Armed) return;
            int frame = Time.frameCount;
            if (output != null)
                foreach (string method in RuntimeBridge.UnhookHighFrequencyMethods())
                    Logger.LogInfo("Stopped timing " + method + " because it runs at per-sample rates; its callers include its time.");
            if (previousFrame >= 0 && output != null)
            {
                string line = RuntimeBridge.DrainFrameJson(previousFrame, Time.unscaledDeltaTime * 1000.0,
                    Profiler.GetMonoUsedSizeLong(), GC.CollectionCount(0) - previousCollections);
                if (line != null) output.WriteLine(line);
            }
            previousCollections = GC.CollectionCount(0);
            previousFrame = frame;
            RuntimeBridge.BeginFrame(frame);

            if (Input.GetKeyDown(toggleKey.Value))
            {
                if (output == null) StartManualCapture();
                else StopCapture("toggle key");
            }
            if (output != null && captureSeconds.Value > 0 &&
                Time.realtimeSinceStartup - captureStarted >= captureSeconds.Value)
                StopCapture("time limit");
        }

        private void StartManualCapture()
        {
            RuntimeBridge.StartCapture();
            OpenCapture("manual");
        }

        private void OpenCapture(string reason)
        {
            if (output != null) return;
            string directory = Path.Combine(Paths.BepInExRootPath, "SailwindModProfiler", "Profiles");
            Directory.CreateDirectory(directory);
            outputName = "profile-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".jsonl";
            output = new StreamWriter(Path.Combine(directory, outputName), false, new UTF8Encoding(false), 65536);
            captureStarted = Time.realtimeSinceStartup;
            previousCollections = GC.CollectionCount(0);
            output.WriteLine(Header(reason));
            output.WriteLine(RuntimeBridge.CoverageJson());
            string startup = RuntimeBridge.DrainFrameJson(-1, double.NaN, Profiler.GetMonoUsedSizeLong(), 0);
            if (startup != null) output.WriteLine(startup);
            Logger.LogInfo("Profiler capture started: " + outputName);
        }

        private void StopCapture(string reason)
        {
            if (output == null) return;
            if (previousFrame >= 0)
            {
                string line = RuntimeBridge.DrainFrameJson(previousFrame, Time.unscaledDeltaTime * 1000.0,
                    Profiler.GetMonoUsedSizeLong(), GC.CollectionCount(0) - previousCollections);
                if (line != null) output.WriteLine(line);
            }
            RuntimeBridge.StopCapture();
            output.WriteLine(RuntimeBridge.CoverageJson());
            output.WriteLine(RuntimeBridge.SessionSummaryJson());
            output.WriteLine(RuntimeBridge.HotspotsJson());
            output.WriteLine("{\"type\":\"end\",\"reason\":\"" + Escape(reason) + "\"}");
            output.Dispose();
            output = null;
            Logger.LogInfo("Profiler capture finished: " + outputName);
        }

        private string Header(string reason)
        {
            string mods = string.Join(",", RuntimeBridge.InstrumentedPlugins().Select(name => "\"" + Escape(name) + "\""));
            return "{\"type\":\"header\",\"schema\":3,\"profiler_version\":\"" + Version +
                "\",\"reason\":\"" + Escape(reason) + "\",\"unity\":\"" + Escape(Application.unityVersion) +
                "\",\"game_version\":\"" + Escape(Application.version) +
                "\",\"method_detail\":true,\"scope\":\"all-public-original-mods\",\"initial_plugins\":[" + mods + "]}";
        }

        private void OnApplicationQuit() => StopCapture("application quit");
        private void OnDestroy() => StopCapture("plugin destroyed");

        private static string Escape(string value)
        {
            var escaped = new StringBuilder();
            foreach (char character in value ?? "")
            {
                switch (character)
                {
                    case '\\': escaped.Append("\\\\"); break;
                    case '"': escaped.Append("\\\""); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\t': escaped.Append("\\t"); break;
                    default:
                        if (character < ' ') escaped.Append("\\u").Append(((int)character).ToString("x4"));
                        else escaped.Append(character);
                        break;
                }
            }
            return escaped.ToString();
        }
    }
}
