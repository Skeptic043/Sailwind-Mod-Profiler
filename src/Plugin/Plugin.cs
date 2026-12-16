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

namespace SailwindModProfiler
{
    public enum Detail
    {
        Boundary,
        Deep,
        Frames
    }

    // Runs after every other LateUpdate, closing the game phase that Plugin opens at the frame's first physics
    // step or Update.
    [DefaultExecutionOrder(32000)]
    internal sealed class GamePhaseEnd : MonoBehaviour
    {
        internal Plugin Owner;

        private void LateUpdate() => Owner?.EndGamePhase();
    }

    [BepInPlugin(Guid, PluginName, Version)]
    [BepInProcess("Sailwind.exe")]
    [DefaultExecutionOrder(-32000)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = EarlyProfiler.PluginGuid;
        public const string PluginName = "Sailwind Mod Profiler";
        public const string Version = "0.1.11";

        private ConfigEntry<bool> captureStartup;
        private ConfigEntry<KeyCode> toggleKey;
        private ConfigEntry<int> captureSeconds;
        private ConfigEntry<Detail> detail;
        private ConfigEntry<string> mods;
        private StreamWriter output;
        private string outputPath;
        private string captureTitle;
        private string captureReason;
        private float nextProgress;
        private bool startupDrained;
        private float captureStarted;
        private int previousFrame = -1;
        private int previousCollections;
        private SailCapture sailCapture;

        private void Awake()
        {
            toggleKey = Config.Bind("Controls", "ToggleKey", KeyCode.F10,
                "Start or stop a profiler capture.");
            captureSeconds = Config.Bind("Capture", "CaptureSeconds", 120,
                new ConfigDescription("Automatically stop a capture after this many seconds. Set zero to stop only with the toggle key.",
                    new AcceptableValueRange<int>(0, 600)));
            detail = Config.Bind("Capture", "Detail", Detail.Boundary,
                "Boundary times mod entry points and supported game-side callbacks. " +
                "Deep times every method in the selected mods, or all mods, and takes longer to prepare. " +
                "Frames records frame and game-phase times only, with no timing hooks, for comparing runs with a mod on and off. " +
                "Applies to the next capture.");
            mods = Config.Bind("Capture", "Mods", "",
                "Comma-separated plugin GUIDs or names to profile. Leave empty to profile every loaded mod. Applies to the next capture.");
            captureStartup = Config.Bind("Capture", "CaptureStartup", false,
                "Begin a capture as soon as the profiler loads, to include mod loading. Otherwise nothing is hooked until the toggle key is pressed.");

            EarlyProfiler.Initialize();
            RuntimeBridge.SetMainThread(Thread.CurrentThread.ManagedThreadId);
            gameObject.AddComponent<GamePhaseEnd>().Owner = this;
            if (captureStartup.Value) StartCapture("startup");
            Logger.LogInfo("Profiler ready. Toggle: " + toggleKey.Value + ".");
        }

        private int phaseFrame = -1;
        private long phaseStart;

        private void BeginGamePhase()
        {
            if (phaseFrame == Time.frameCount) return;
            phaseFrame = Time.frameCount;
            phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        internal void EndGamePhase()
        {
            if (output != null && phaseFrame == Time.frameCount) RuntimeBridge.RecordGamePhase(phaseStart);
        }

        private void FixedUpdate() => BeginGamePhase();

        private void Update()
        {
            BeginGamePhase();
            if (RuntimeBridge.PendingHooks > 0) StepHooks();
            int frame = Time.frameCount;
            if (output != null)
            {
                int collections = GC.CollectionCount(0);
                RuntimeBridge.EndFrame(previousFrame, collections - previousCollections);
                sailCapture?.EndFrame();
                previousCollections = collections;
                RuntimeBridge.UpdateSampling();
            }
            previousFrame = frame;

            if (Input.GetKeyDown(toggleKey.Value))
            {
                if (output != null) StopCapture("toggle key", true);
                else if (RuntimeBridge.Preparing)
                {
                    SailCapture.Release();
                    sailCapture = null;
                    RuntimeBridge.ReleaseHooks();
                    Notice("Preparation cancelled; nothing was recorded.");
                    Logger.LogInfo("Capture cancelled before it started. Removing its timing hooks.");
                }
                else if (RuntimeBridge.RemovingHooks)
                {
                    Notice("Still removing hooks from the last capture. Try again when that finishes.");
                    Logger.LogInfo("Still removing timing hooks from the last capture (" + RuntimeBridge.PendingHooks +
                        " left). Try again when that finishes.");
                }
                else StartCapture("manual");
            }
            if (output != null && captureSeconds.Value > 0 &&
                Time.realtimeSinceStartup - captureStarted >= captureSeconds.Value)
                StopCapture("time limit", true);
        }

        // Each hook costs several milliseconds, so one per frame made a Deep capture of every mod take a quarter
        // of an hour to start. Nothing is recorded while preparing or removing, so those get most of each frame:
        // the game stays responsive enough to show progress and take the cancel key. A mod that loads during a
        // capture gets the small budget so its hooks barely disturb the frames being measured.
        private const double BusyBudgetMilliseconds = 100;
        private const double RecordingBudgetMilliseconds = 4;

        private void StepHooks()
        {
            bool waiting = RuntimeBridge.Preparing;
            // Mods loaded after the profiler queue their hooks while the chainloader runs. A startup capture
            // installs them all in the first frame, which is still part of loading and outside the frame figures.
            bool loading = captureReason == "startup" && !startupDrained;
            startupDrained = true;
            double budget = output == null ? BusyBudgetMilliseconds : RecordingBudgetMilliseconds;
            int left = RuntimeBridge.StepHooks(loading ? long.MaxValue :
                (long)(System.Diagnostics.Stopwatch.Frequency * budget / 1000));
            if (waiting && RuntimeBridge.Capturing) OpenCapture();
            else if (left > 0 && Time.realtimeSinceStartup >= nextProgress)
            {
                nextProgress = Time.realtimeSinceStartup + 5;
                Logger.LogInfo((RuntimeBridge.RemovingHooks ? "Removing" : "Installing") + " timing hooks: " + left + " left.");
            }
        }

        private void StartCapture(string reason)
        {
            if (output != null) return;
            if (detail.Value == Detail.Frames)
            {
                RuntimeBridge.StartFrameCapture();
                if (!RuntimeBridge.Capturing)
                {
                    string why = string.IsNullOrEmpty(RuntimeBridge.Problem) ? "." : ": " + RuntimeBridge.Problem;
                    Notice("Capture did not start" + why);
                    Logger.LogError("Capture did not start" + why);
                    return;
                }
                captureReason = reason;
                OpenCapture();
                return;
            }
            RuntimeBridge.StartCapture(detail.Value == Detail.Deep, mods.Value);
            if (!RuntimeBridge.Preparing)
            {
                string why = string.IsNullOrEmpty(RuntimeBridge.Problem) ? "." : ": " + RuntimeBridge.Problem;
                Notice("Capture did not start" + why);
                Logger.LogError("Capture did not start" + why);
                return;
            }
            if (reason == "manual" && detail.Value == Detail.Boundary)
            {
                try { sailCapture = SailCapture.Prepare(); }
                catch (Exception error)
                {
                    SailCapture.Release();
                    Logger.LogWarning("Sail attribution unavailable: " + error.GetBaseException().Message);
                }
            }
            captureReason = reason;
            preparingTotal = RuntimeBridge.PendingHooks;
            nextProgress = Time.realtimeSinceStartup + 5;
            // Startup is a loading screen anyway, so its hooks go in at once to catch mods as they load.
            if (reason == "startup") RuntimeBridge.StepHooks(long.MaxValue);
            if (RuntimeBridge.Capturing) OpenCapture();
            else Logger.LogInfo("Installing " + RuntimeBridge.PendingHooks +
                " timing hooks a few per frame. The capture starts when they are in place; press " + toggleKey.Value +
                " to cancel.");
        }

        private void OpenCapture()
        {
            string reason = captureReason;
            string directory = Path.Combine(Paths.BepInExRootPath, "SailwindModProfiler", "Profiles");
            Directory.CreateDirectory(directory);
            string name = "profile-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            outputPath = Path.Combine(directory, name);
            string selection = detail.Value == Detail.Frames ? "no timing hooks" :
                string.IsNullOrWhiteSpace(mods.Value) ? "all mods" : mods.Value.Trim();
            captureTitle = PluginName + " " + Version + ", " + name + " (" + reason + ", " +
                detail.Value.ToString().ToLowerInvariant() + " detail, " + selection + ")";
            output = new StreamWriter(outputPath + ".jsonl", false, new UTF8Encoding(false), 65536);
            captureStarted = Time.realtimeSinceStartup;
            previousCollections = GC.CollectionCount(0);
            sailCapture?.ObserveExisting();
            var loaded = new StringBuilder();
            foreach (BepInEx.PluginInfo info in LoadedPlugins())
            {
                if (loaded.Length != 0) loaded.Append(',');
                loaded.Append("{\"guid\":\"").Append(Escape(info.Metadata.GUID))
                    .Append("\",\"name\":\"").Append(Escape(info.Metadata.Name))
                    .Append("\",\"version\":\"").Append(Escape(info.Metadata.Version?.ToString())).Append("\"}");
            }
            output.WriteLine("{\"type\":\"header\",\"schema\":6,\"profiler_version\":\"" + Version +
                "\",\"reason\":\"" + Escape(reason) + "\",\"unity\":\"" + Escape(Application.unityVersion) +
                "\",\"game_version\":\"" + Escape(Application.version) +
                "\",\"detail\":\"" + detail.Value.ToString().ToLowerInvariant() +
                "\",\"mods\":\"" + Escape(mods.Value.Trim()) + "\",\"loaded\":[" + loaded + "]}");
            Logger.LogInfo("Profiler capture started: " + name);
        }

        private void StopCapture(string reason, bool releaseHooks)
        {
            if (output == null) return;
            RuntimeBridge.StopCapture();
            output.WriteLine(RuntimeBridge.CoverageJson());
            output.WriteLine(RuntimeBridge.SessionSummaryJson());
            output.WriteLine(RuntimeBridge.HotspotsJson());
            output.WriteLine(RuntimeBridge.SlowFramesJson());
            if (sailCapture != null) output.WriteLine(sailCapture.Json(Escape));
            output.WriteLine("{\"type\":\"end\",\"reason\":\"" + Escape(reason) + "\"}");
            output.Dispose();
            output = null;
            string[] profiled = RuntimeBridge.InstrumentedPlugins();
            File.WriteAllText(outputPath + ".txt", captureTitle + Environment.NewLine +
                "Loaded: " + string.Join(", ", LoadedPlugins().Select(info => info.Metadata.Name + " " +
                    info.Metadata.Version).ToArray()) + Environment.NewLine +
                (profiled.Length == 0 ? "" : "Profiled: " + string.Join(", ", profiled) + Environment.NewLine) +
                Environment.NewLine + RuntimeBridge.ReportText() + sailCapture?.Text(), new UTF8Encoding(false));
            SailCapture.Release();
            sailCapture = null;
            if (releaseHooks) RuntimeBridge.ReleaseHooks();
            Notice("Saved " + Path.GetFileName(outputPath) + ".txt");
            Logger.LogInfo("Profiler capture finished: " + outputPath + ".txt");
        }

        private string notice;
        private float noticeUntil;
        private int preparingTotal;
        private GUIStyle statusStyle;

        private void Notice(string text)
        {
            notice = text;
            noticeUntil = Time.realtimeSinceStartup + 8;
        }

        // One line in the top-left corner whenever the profiler is doing anything, so it is never unclear
        // whether a capture is being recorded. Nothing is drawn while the profiler is idle.
        private void OnGUI()
        {
            string state;
            int pending = RuntimeBridge.PendingHooks;
            if (output != null)
            {
                int elapsed = (int)(Time.realtimeSinceStartup - captureStarted);
                state = "Profiler: RECORDING " + elapsed / 60 + ":" + (elapsed % 60).ToString("00") +
                    (captureSeconds.Value > 0 ? " of " + captureSeconds.Value / 60 + ":" +
                        (captureSeconds.Value % 60).ToString("00") : "") + "  (" + toggleKey.Value + " stops)";
            }
            else if (RuntimeBridge.Preparing)
            {
                preparingTotal = Math.Max(preparingTotal, pending);
                int percent = preparingTotal == 0 ? 100 : (preparingTotal - pending) * 100 / preparingTotal;
                state = "Profiler: preparing, not recording yet. " + percent + "%, " + pending + " hooks left  (" +
                    toggleKey.Value + " cancels)";
            }
            else if (RuntimeBridge.RemovingHooks)
                state = "Profiler: removing hooks, " + pending + " left";
            else state = null;
            if (state == null && Time.realtimeSinceStartup < noticeUntil) state = "Profiler: " + notice;
            if (state == null) return;

            if (statusStyle == null)
            {
                statusStyle = new GUIStyle(GUI.skin.box) { fontSize = 14 };
                statusStyle.normal.textColor = Color.white;
            }
            var content = new GUIContent(state);
            Vector2 size = statusStyle.CalcSize(content);
            GUI.Box(new Rect(8, 8, size.x + 8, size.y + 4), content, statusStyle);
        }

        // Every loaded BepInEx plugin with its version, so runs with a mod on and off can be told apart.
        private static BepInEx.PluginInfo[] LoadedPlugins() =>
            BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .Where(info => info?.Metadata != null)
                .OrderBy(info => info.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        // The process is ending, so the hooks are left in place.
        private void OnApplicationQuit() => StopCapture("application quit", false);
        private void OnDestroy() => StopCapture("plugin destroyed", false);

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
