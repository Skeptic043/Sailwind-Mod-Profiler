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
        public const string Version = "0.2.8";

        private ConfigEntry<bool> captureStartup;
        private ConfigEntry<KeyCode> toggleKey;
        private ConfigEntry<int> captureSeconds;
        private ConfigEntry<Detail> detail;
        private ConfigEntry<string> mods;
        private ConfigEntry<float> reportThreshold;
        private ConfigEntry<float> stutterMultiplier;
        private ConfigEntry<bool> showResults;
        private ConfigEntry<bool> writeReportFile;
        private ConfigEntry<int> compareRuns;
        private ConfigEntry<float> uiScale;
        private ConfigEntry<KeyCode> resultsKey;
        // True while a capture is recording; the files are written when it stops.
        private bool recording;
        private string captureName;
        private string captureHeader;
        private DateTime captureTime;
        private Detail captureDetail;
        private string captureSelection;
        private string captureReason;
        private float nextProgress;
        private bool startupDrained;
        private float captureStarted;
        private int previousFrame = -1;
        private int previousCollections;
        private SailCapture sailCapture;

        private void Awake()
        {
            // F10 is one of Sailwind's pause keys, so the defaults use keys the game and common mods leave free.
            toggleKey = Config.Bind("Controls", "ToggleKey", KeyCode.F3,
                "Start or stop a profiler capture.");
            captureSeconds = Config.Bind("Capture", "CaptureSeconds", 120,
                new ConfigDescription("Automatically stop a capture after this many seconds. Set zero to stop only with the toggle key.",
                    new AcceptableValueRange<int>(0, 600)));
            detail = Config.Bind("Capture", "Detail", Detail.Boundary,
                "Boundary times mod entry points and supported game-side callbacks. " +
                "Deep times every method in the mods listed in Mods and takes longer to prepare. " +
                "Frames records frame and game-phase times only, with no timing hooks, for comparing runs with a mod on and off. " +
                "Applies to the next capture.");
            mods = Config.Bind("Capture", "Mods", "",
                "Comma-separated plugin GUIDs or names to profile. Leave empty to profile every loaded mod. Applies to the next capture.");
            captureStartup = Config.Bind("Capture", "CaptureStartup", false,
                "Begin a capture as soon as the profiler loads, to include mod loading. Otherwise nothing is hooked until the toggle key is pressed.");
            stutterMultiplier = Config.Bind("Capture", "StutterMultiplier", 2f,
                new ConfigDescription("A frame that takes longer than this many times the frames just before and after it counts as a stutter. " +
                    "Applies to the next capture.", new AcceptableValueRange<float>(1.5f, 10f)));
            reportThreshold = Config.Bind("Results", "ReportThresholdMs", 0.1f,
                new ConfigDescription("Mods with more recorded time than this, in milliseconds per frame, are listed by name in the results.",
                    new AcceptableValueRange<float>(0f, 10f)));
            showResults = Config.Bind("Results", "ShowResultsWindow", true,
                "Open the results window when a capture finishes.");
            writeReportFile = Config.Bind("Results", "WriteReportFile", true,
                "Write each capture's report as a .txt file, with a .jsonl file of the full figures, under BepInEx/SailwindModProfiler/Profiles. " +
                "A small summary of every run is kept under BepInEx/SailwindModProfiler/Runs either way, for comparing runs.");
            compareRuns = Config.Bind("Results", "CompareRuns", 5,
                new ConfigDescription("How many recent runs the Compare tab shows.", new AcceptableValueRange<int>(2, 20)));
            uiScale = Config.Bind("Results", "UiScale", 1f,
                new ConfigDescription("Text and chart scale for the results window.", new AcceptableValueRange<float>(0.75f, 1.75f)));
            resultsKey = Config.Bind("Controls", "ResultsKey", KeyCode.Insert,
                "Show or hide the results window.");
            reportThreshold.SettingChanged += (sender, args) => RefreshResults();
            compareRuns.SettingChanged += (sender, args) => RefreshResults();
            uiScale.SettingChanged += (sender, args) => ApplyUiScale();

            EarlyProfiler.Initialize();
            RuntimeBridge.SetMainThread(Thread.CurrentThread.ManagedThreadId);
            gameObject.AddComponent<GamePhaseEnd>().Owner = this;
            if (captureStartup.Value) StartCapture("startup");
            Logger.LogInfo("Profiler ready. Toggle: " + toggleKey.Value + ".");
        }

        private int phaseFrame = -1;
        private long phaseStart;

        // Each counted frame runs from one game phase start to the next, so it holds that frame's game phase
        // followed by its rendering.
        private void BeginGamePhase()
        {
            if (phaseFrame == Time.frameCount) return;
            phaseFrame = Time.frameCount;
            if (recording)
            {
                int collections = GC.CollectionCount(0);
                RuntimeBridge.EndFrame(previousFrame, collections - previousCollections);
                sailCapture?.EndFrame();
                previousCollections = collections;
            }
            previousFrame = Time.frameCount;
            phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        internal void EndGamePhase()
        {
            if (recording && phaseFrame == Time.frameCount) RuntimeBridge.RecordGamePhase(phaseStart);
        }

        private void FixedUpdate() => BeginGamePhase();

        private void Update()
        {
            BeginGamePhase();
            if (RuntimeBridge.PendingHooks > 0) StepHooks();
            if (recording) RuntimeBridge.UpdateSampling();
            if (windowOpen) KeepCursorFree();
            if (Input.GetKeyDown(resultsKey.Value))
            {
                if (windowOpen) CloseWindow();
                else OpenWindow();
            }

            if (Input.GetKeyDown(toggleKey.Value))
            {
                if (recording) StopCapture("toggle key", true);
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
            if (recording && captureSeconds.Value > 0 &&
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
            double budget = recording ? RecordingBudgetMilliseconds : BusyBudgetMilliseconds;
            int left = RuntimeBridge.StepHooks(loading ? long.MaxValue :
                (long)(System.Diagnostics.Stopwatch.Frequency * budget / 1000));
            if (waiting && RuntimeBridge.Capturing) OpenCapture();
            else if (left > 0 && Time.realtimeSinceStartup >= nextProgress)
            {
                nextProgress = Time.realtimeSinceStartup + 5;
                Logger.LogInfo((RuntimeBridge.RemovingHooks ? "Removing" : "Installing") + " timing hooks: " + left + " left.");
            }
        }

        internal static string ValidateCaptureRequest(Detail selectedDetail, string selectedMods) =>
            selectedDetail == Detail.Deep && string.IsNullOrWhiteSpace(selectedMods)
                ? "Deep detail requires listing one or two mods in the Mods setting."
                : null;

        private void StartCapture(string reason)
        {
            if (recording) return;
            string validationError = ValidateCaptureRequest(detail.Value, mods.Value);
            if (validationError != null)
            {
                Notice(validationError);
                Logger.LogWarning(validationError);
                return;
            }
            RuntimeBridge.SetStutterMultiplier(stutterMultiplier.Value);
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
            captureTime = DateTime.Now;
            captureName = "profile-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            captureDetail = detail.Value;
            captureSelection = captureDetail == Detail.Frames ? "" : mods.Value.Trim();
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
            captureHeader = "{\"type\":\"header\",\"schema\":8,\"profiler_version\":\"" + Version +
                "\",\"reason\":\"" + Escape(reason) + "\",\"unity\":\"" + Escape(Application.unityVersion) +
                "\",\"game_version\":\"" + Escape(Application.version) +
                "\",\"detail\":\"" + captureDetail.ToString().ToLowerInvariant() +
                "\",\"mods\":\"" + Escape(captureSelection) + "\",\"loaded\":[" + loaded + "]}";
            // The open window frees the cursor and stops mouse look, which would change what is measured.
            if (windowOpen) CloseWindow();
            recording = true;
            Logger.LogInfo("Profiler capture started: " + captureName);
        }

        private void StopCapture(string reason, bool releaseHooks)
        {
            if (!recording) return;
            recording = false;
            RuntimeBridge.StopCapture();
            float seconds = Time.realtimeSinceStartup - captureStarted;
            string saved = null;
            bool reported = false;
            // The hooks come out and the sail tracking stops even if the report cannot be built or saved.
            try
            {
                CaptureResult result = RuntimeBridge.Result();
                result.Census = SceneCensus.Capture();
                BepInEx.PluginInfo[] loaded = LoadedPlugins();
                lastResult = result;
                visuals.ClearSelection();
                lastOptions = new ReportOptions
                {
                    Title = PluginName + " " + Version + ", " +
                        captureTime.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) + ", " +
                        Math.Round(seconds).ToString(CultureInfo.InvariantCulture) + " s, " + captureDetail +
                        (captureReason == "startup" ? " (startup)" : ""),
                    LoadedMods = loaded.Length,
                    Selection = captureSelection,
                    ThresholdMs = reportThreshold.Value,
                    Version = guid => loaded.FirstOrDefault(info =>
                        string.Equals(info.Metadata.GUID, guid, StringComparison.OrdinalIgnoreCase))?.Metadata.Version?.ToString()
                };
                sailText = sailCapture?.Text();
                lastLoadedList = "Loaded mods: " + string.Join(", ", loaded.Select(info => info.Metadata.Name + " " +
                    info.Metadata.Version).ToArray()) + Environment.NewLine + Environment.NewLine;
                string summary = CaptureReport.Summary(result, lastOptions);
                reported = true;

                try { RunHistory.Save(RunsDirectory, Summarize(result, loaded)); }
                catch (Exception error)
                {
                    Logger.LogWarning("Could not save the run summary for comparison: " + error.GetBaseException().Message);
                }

                if (writeReportFile.Value)
                {
                    try
                    {
                        Directory.CreateDirectory(ProfilesDirectory);
                        string path = Path.Combine(ProfilesDirectory, captureName);
                        using (var output = new StreamWriter(path + ".jsonl", false, new UTF8Encoding(false), 65536))
                        {
                            output.WriteLine(captureHeader);
                            output.WriteLine(RuntimeBridge.CoverageJson());
                            output.WriteLine(RuntimeBridge.SessionSummaryJson());
                            output.WriteLine(RuntimeBridge.HotspotsJson());
                            output.WriteLine(RuntimeBridge.SlowFramesJson());
                            if (sailCapture != null) output.WriteLine(sailCapture.Json(Escape));
                            if (result.Census != null) output.WriteLine(SceneCensus.Json(result.Census, Escape));
                            output.WriteLine("{\"type\":\"end\",\"reason\":\"" + Escape(reason) + "\"}");
                        }
                        File.WriteAllText(path + ".txt", summary + Environment.NewLine + lastLoadedList +
                            CaptureReport.Details(result) + sailText, new UTF8Encoding(false));
                        saved = path + ".txt";
                    }
                    catch (Exception error)
                    {
                        Logger.LogWarning("Could not write the report file: " + error.GetBaseException().Message);
                    }
                }
            }
            catch (Exception error)
            {
                lastResult = null;
                Logger.LogError("Could not build the capture report: " + error);
            }
            finally
            {
                SailCapture.Release();
                sailCapture = null;
                if (releaseHooks) RuntimeBridge.ReleaseHooks();
            }
            if (saved != null)
            {
                Notice("Saved " + Path.GetFileName(saved));
                Logger.LogInfo("Profiler capture finished: " + saved);
            }
            else
            {
                Notice(reported ? "Capture finished" : "Capture finished, but its report failed; see the log");
                Logger.LogInfo("Profiler capture finished: " + captureName);
            }
            runs = null;
            if (releaseHooks && showResults.Value && reported) OpenWindow();
        }

        private static string ProfilerDirectory => Path.Combine(Paths.BepInExRootPath, "SailwindModProfiler");
        private static string ProfilesDirectory => Path.Combine(ProfilerDirectory, "Profiles");
        private static string RunsDirectory => Path.Combine(ProfilerDirectory, "Runs");

        private RunSummary Summarize(CaptureResult result, BepInEx.PluginInfo[] loaded)
        {
            FrameStats frames = result.Frames;
            double count = Math.Max(1, frames.Frames);
            double Ms(double ticks) => ticks * 1000.0 / result.Frequency;
            bool hooked = result.Main.Cost.Measured || result.Main.Plugins.Any(plugin => plugin.Calls > 0);
            var run = new RunSummary
            {
                Name = captureName,
                Time = captureTime,
                Detail = captureDetail.ToString(),
                ProfilerVersion = Version,
                GameVersion = Application.version,
                Resolution = Screen.width + "x" + Screen.height,
                Seconds = frames.TotalTicks / (double)result.Frequency,
                Frames = frames.Frames,
                FrameMs = Ms(frames.TotalTicks) / count,
                MedianMs = Ms(frames.FrameTimes.Percentile(0.5)),
                QuarterLowMs = Ms(frames.QuarterLowTicks),
                QuarterHighMs = Ms(frames.QuarterHighTicks),
                WorstMs = Ms(frames.FrameTimes.MaximumTicks),
                GamePhaseMs = frames.GamePhase.Count > 0 ? Ms(frames.GamePhase.TotalTicks) / frames.GamePhase.Count : 0,
                ModMs = hooked ? Ms(frames.NetOwnedTicks()) / count : (double?)null,
                HookMs = CaptureReport.HookMs(result) / count,
                Collections = frames.Collections,
                Stutters = frames.Stutters.Length + frames.UnrecordedStutters
            };
            if (result.Census != null)
            {
                run.SceneClothActive = result.Census.ActiveCloth;
                run.SceneClothTotal = result.Census.TotalCloth;
                run.SceneRbAwake = result.Census.AwakeRigidbodies;
                run.SceneRbTotal = result.Census.TotalRigidbodies;
                run.SceneLights = result.Census.ActiveLights;
                run.SceneAudio = result.Census.PlayingAudio;
            }
            foreach (BepInEx.PluginInfo info in loaded)
            {
                if (info.Metadata.GUID == Guid) continue;
                int plugin = Array.FindIndex(result.Main.PluginGuids, guid =>
                    string.Equals(guid, info.Metadata.GUID, StringComparison.OrdinalIgnoreCase));
                run.Mods.Add(new RunMod
                {
                    Guid = info.Metadata.GUID,
                    Name = info.Metadata.Name,
                    Version = info.Metadata.Version?.ToString() ?? "",
                    MsPerFrame = hooked && plugin >= 0 && plugin < frames.PluginTicks.Length &&
                        result.ProfiledGuids.Contains(info.Metadata.GUID)
                        ? Ms(frames.NetPluginTicks(plugin)) / count : (double?)null
                });
            }
            return run;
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

        // The results window: the last capture's summary and a comparison with earlier runs.
        private const int WindowId = 0x5A11;
        // Runs read for both views; CompareRuns is at most this many.
        private const int PickableRuns = 20;
        private CaptureResult lastResult;
        private ReportOptions lastOptions;
        private string sailText;
        private bool windowOpen;
        private bool showDetails;
        private int windowTab;
        private bool sideBySide;
        private Rect windowRect;
        private Vector2 scroll;
        private string summaryText;
        private string detailsText;
        private string compareText;
        private string sideText;
        private string lastLoadedList = "";
        private string combinedText;
        private float copiedUntil;
        // Recent runs, read again when the window opens after a new capture.
        private System.Collections.Generic.List<RunSummary> runs;
        private readonly System.Collections.Generic.HashSet<string> chosenRuns =
            new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        private bool freedCursor;
        private GUIStyle textStyle;
        private GUIStyle windowStyle;
        private GUIStyle toolbarButtonStyle;
        private GUIStyle toolbarToggleStyle;
        private GUIStyle toolbarLabelStyle;
        private float styledUiScale;
        private float lineHeight;
        private float charWidth;
        private readonly ResultsVisuals visuals = new ResultsVisuals();

        private float CurrentUiScale => Mathf.Clamp(uiScale != null ? uiScale.Value : 1f, 0.75f, 1.75f);

        private void ApplyUiScale()
        {
            textStyle = null;
            lineHeight = 0;
            fittedColumns = 0;
            if (windowOpen) ResizeWindow();
        }

        private void ResizeWindow()
        {
            float scale = CurrentUiScale;
            float width = Mathf.Min(Mathf.Round(1000f * scale), Screen.width - 40);
            float height = Mathf.Min(Mathf.Round(760f * scale), Screen.height - 40);
            windowRect = new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height);
        }

        private void OpenWindow()
        {
            windowOpen = true;
            RefreshResults();
            ResizeWindow();
            scroll = Vector2.zero;
            FreeCursor();
        }

        private void CloseWindow()
        {
            windowOpen = false;
            if (freedCursor) MouseLook.ToggleMouseLookAndCursor(newState: true);
            freedCursor = false;
        }

        // Frees the cursor the way the game's own menus do, which also pauses mouse look and world clicks.
        // A cursor that is already free, as in the main menu or an open game menu, is left to its owner.
        private void FreeCursor()
        {
            if (freedCursor || Cursor.lockState != CursorLockMode.Locked || GameState.inCursorMenu ||
                GameState.currentlyLoading) return;
            MouseLook.ToggleMouseLookAndCursor(newState: false);
            freedCursor = true;
        }

        private void KeepCursorFree()
        {
            // A game menu locked the cursor again when it closed, so the window no longer owns it.
            if (freedCursor && (Cursor.lockState == CursorLockMode.Locked || !GameState.inCursorMenu)) freedCursor = false;
        }

        private void RefreshResults()
        {
            if (!windowOpen) return;
            if (lastResult != null)
            {
                lastOptions.ThresholdMs = reportThreshold.Value;
                visuals.SetCapture(lastResult, lastOptions, false);
                summaryText = CaptureReport.Summary(lastResult, lastOptions);
                int? filter = visuals.SelectedPlugin >= 0 ? (int?)visuals.SelectedPlugin : null;
                detailsText = lastLoadedList + CaptureReport.Details(lastResult, filter) + sailText;
            }
            else
            {
                visuals.SetCapture(null, null, true);
                summaryText = "No capture in this session yet. Press " + toggleKey.Value + " to start one.";
                detailsText = "";
            }
            combinedText = summaryText + Environment.NewLine + detailsText;
            try
            {
                if (runs == null)
                {
                    runs = RunHistory.Load(RunsDirectory, PickableRuns);
                    // New runs start with the two newest chosen for the side-by-side view.
                    chosenRuns.Clear();
                    foreach (RunSummary run in runs.Take(2)) chosenRuns.Add(run.Name);
                }
                var overviewRuns = runs.Take(compareRuns.Value).ToList();
                var sideRuns = runs.Where(run => chosenRuns.Contains(run.Name)).OrderBy(run => run.Time).ToList();
                compareText = RunHistory.Compare(overviewRuns, reportThreshold.Value);
                sideText = RunHistory.SideBySide(sideRuns, reportThreshold.Value);
                visuals.SetCompareRuns(sideBySide ? sideRuns : overviewRuns, reportThreshold.Value);
            }
            catch (Exception error)
            {
                visuals.SetCompareRuns(null, reportThreshold.Value);
                compareText = sideText = "Earlier runs could not be read: " + error.GetBaseException().Message;
            }
        }

        private string ShownText() => windowTab == 1 ? (sideBySide ? sideText : compareText) :
            showDetails ? combinedText : summaryText;

        // The shown text broken to the window width, so it never scrolls sideways.
        private string fittedSource;
        private int fittedColumns;
        private string[] fittedLines = new string[0];

        private string[] FittedLines(int columns)
        {
            string text = ShownText() ?? "";
            if (ReferenceEquals(text, fittedSource) && columns == fittedColumns) return fittedLines;
            fittedSource = text;
            fittedColumns = columns;
            fittedLines = CaptureReport.Fit(text.TrimEnd(), columns);
            markedLine = -1;
            return fittedLines;
        }

        private void DrawResults()
        {
            float scale = CurrentUiScale;
            if (textStyle == null || Mathf.Abs(styledUiScale - scale) >= 0.01f)
            {
                styledUiScale = scale;
                var background = new Texture2D(1, 1);
                background.SetPixel(0, 0, new Color(0.08f, 0.09f, 0.11f, 0.97f));
                background.Apply();
                int titleSize = Mathf.Max(11, Mathf.RoundToInt(15f * scale));
                int bodySize = Mathf.Max(10, Mathf.RoundToInt(14f * scale));
                int buttonSize = Mathf.Max(10, Mathf.RoundToInt(13f * scale));
                windowStyle = new GUIStyle(GUI.skin.window) { fontSize = titleSize };
                windowStyle.normal.background = background;
                windowStyle.onNormal.background = background;
                windowStyle.normal.textColor = Color.white;
                windowStyle.onNormal.textColor = Color.white;
                toolbarButtonStyle = new GUIStyle(GUI.skin.button) { fontSize = buttonSize };
                toolbarToggleStyle = new GUIStyle(GUI.skin.toggle) { fontSize = buttonSize };
                toolbarLabelStyle = new GUIStyle(GUI.skin.label) { fontSize = buttonSize, alignment = TextAnchor.MiddleCenter };
                textStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = bodySize, wordWrap = false, richText = false, clipping = TextClipping.Clip,
                    // Centred in its row, so the text sits inside the hover and mark bars drawn behind it.
                    alignment = TextAnchor.MiddleLeft,
                    margin = new RectOffset(0, 0, 0, 0), padding = new RectOffset(0, 0, 0, 0)
                };
                textStyle.normal.textColor = new Color(0.92f, 0.92f, 0.92f);
                // Columns line up only in a fixed-width font; the first one installed is used.
                textStyle.font = Font.CreateDynamicFontFromOSFont(new[]
                    { "Consolas", "Cascadia Mono", "Courier New", "Lucida Console", "DejaVu Sans Mono", "Liberation Mono" }, bodySize);
                lineHeight = 0;
                fittedColumns = 0;
            }
            windowRect = GUI.Window(WindowId, windowRect, DrawWindow, PluginName, windowStyle);
        }

        private void DrawWindow(int id)
        {
            float scale = CurrentUiScale;
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(windowTab == 0, "This run", toolbarButtonStyle, GUILayout.Width(Mathf.Round(100f * scale)))) SwitchTab(0, sideBySide);
            if (GUILayout.Toggle(windowTab == 1, "Compare", toolbarButtonStyle, GUILayout.Width(Mathf.Round(100f * scale)))) SwitchTab(1, sideBySide);
            GUILayout.Space(10);
            if (windowTab == 0) showDetails = GUILayout.Toggle(showDetails, " Show details", toolbarToggleStyle);
            else
            {
                if (GUILayout.Toggle(!sideBySide, "Overview", toolbarButtonStyle, GUILayout.Width(Mathf.Round(96f * scale)))) SwitchTab(1, false);
                if (GUILayout.Toggle(sideBySide, "Side by side", toolbarButtonStyle, GUILayout.Width(Mathf.Round(108f * scale)))) SwitchTab(1, true);
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("-", toolbarButtonStyle, GUILayout.Width(Mathf.Round(28f * scale))))
                uiScale.Value = Mathf.Max(0.75f, Mathf.Round((scale - 0.1f) * 20f) / 20f);
            GUILayout.Label(Mathf.RoundToInt(scale * 100f) + "%", toolbarLabelStyle, GUILayout.Width(Mathf.Round(44f * scale)));
            if (GUILayout.Button("+", toolbarButtonStyle, GUILayout.Width(Mathf.Round(28f * scale))))
                uiScale.Value = Mathf.Min(1.75f, Mathf.Round((scale + 0.1f) * 20f) / 20f);
            GUILayout.Space(6);
            if (GUILayout.Button(Time.realtimeSinceStartup < copiedUntil ? "Copied" : "Copy", toolbarButtonStyle, GUILayout.Width(Mathf.Round(84f * scale))))
            {
                GUIUtility.systemCopyBuffer = ShownText();
                copiedUntil = Time.realtimeSinceStartup + 2;
            }
            if (GUILayout.Button("Open folder", toolbarButtonStyle, GUILayout.Width(Mathf.Round(106f * scale))))
            {
                string folder = Directory.Exists(ProfilesDirectory) ? ProfilesDirectory : ProfilerDirectory;
                Directory.CreateDirectory(folder);
                Application.OpenURL(new Uri(folder).AbsoluteUri);
            }
            if (GUILayout.Button("Close", toolbarButtonStyle, GUILayout.Width(Mathf.Round(80f * scale)))) CloseWindow();
            GUILayout.EndHorizontal();
            if (windowTab == 1 && sideBySide) DrawRunPicker();
            if (windowTab == 0 && lastResult != null)
            {
                GUILayout.Space(6);
                if (visuals.Draw(windowRect.width - 28f, scale, showDetails)) RefreshResults();
            }
            else if (windowTab == 1)
            {
                GUILayout.Space(6);
                visuals.DrawCompare(windowRect.width - 28f, scale);
            }
            GUILayout.Space(6);
            DrawText();
            GUI.DragWindow(new Rect(0, 0, 10000, Mathf.Round(24f * scale)));
        }

        // A toggle for each recent run; up to four are shown side by side.
        private void DrawRunPicker()
        {
            if (runs == null || runs.Count == 0) return;
            GUILayout.Space(6);
            GUILayout.Label("Choose up to " + RunHistory.MostSideBySide + " runs:");
            const int PerRow = 6;
            bool changed = false;
            for (int start = 0; start < runs.Count; start += PerRow)
            {
                GUILayout.BeginHorizontal();
                foreach (RunSummary run in runs.Skip(start).Take(PerRow))
                {
                    bool chosen = chosenRuns.Contains(run.Name);
                    bool wanted = GUILayout.Toggle(chosen, run.Label + " " + run.Detail, GUI.skin.button, GUILayout.Width(150));
                    if (wanted == chosen || (wanted && chosenRuns.Count >= RunHistory.MostSideBySide)) continue;
                    if (wanted) chosenRuns.Add(run.Name);
                    else chosenRuns.Remove(run.Name);
                    changed = true;
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            if (changed) RefreshResults();
        }

        // Only the lines in view are drawn, one label each, so long reports stay cheap and never overlap.
        // Clicking a line marks it, to follow a row across the columns of a wide table.
        private void DrawText()
        {
            // Measured on every layout pass: a font loaded from the system reports its real size only once its
            // characters have been requested, so a size taken once at the start can be too small.
            if (Event.current.type == EventType.Layout || lineHeight <= 0)
            {
                Font font = textStyle.font;
                if (font != null) font.RequestCharactersInTexture("AgjW0|\u2500", textStyle.fontSize);
                lineHeight = Mathf.Ceil(Mathf.Max(font != null ? font.lineHeight : 0,
                    textStyle.CalcSize(new GUIContent("Agj|")).y, textStyle.fontSize * 1.25f));
                charWidth = textStyle.CalcSize(new GUIContent(new string('W', 100))).x / 100f;
            }
            if (marked == null)
            {
                marked = SolidTexture(new Color(0.25f, 0.5f, 0.95f, 0.35f));
                hovered = SolidTexture(new Color(1f, 1f, 1f, 0.07f));
            }
            const float ScrollbarWidth = 20;
            float width = windowRect.width - 24 - ScrollbarWidth;
            string[] lines = FittedLines(Mathf.Max(10, Mathf.FloorToInt((width - 8) / Mathf.Max(1, charWidth))));
            scroll = GUILayout.BeginScrollView(scroll, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);
            Rect area = GUILayoutUtility.GetRect(width, lines.Length * lineHeight + 4);
            int first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / lineHeight));
            int last = Mathf.Min(lines.Length, first + Mathf.CeilToInt(windowRect.height / lineHeight) + 1);
            Event current = Event.current;
            // Only a pointer over the visible part of the list counts, not one over the controls above it.
            int pointed = area.Contains(current.mousePosition) && current.mousePosition.y >= scroll.y
                ? Mathf.FloorToInt((current.mousePosition.y - area.y) / lineHeight) : -1;
            if (current.type == EventType.MouseDown && current.button == 0 && pointed >= 0 && pointed < lines.Length)
            {
                markedLine = markedLine == pointed ? -1 : pointed;
                current.Use();
            }
            for (int i = first; i < last; i++)
            {
                var row = new Rect(area.x, area.y + i * lineHeight, width, lineHeight);
                if (current.type == EventType.Repaint && (i == markedLine || i == pointed))
                    GUI.DrawTexture(row, i == markedLine ? marked : hovered);
                GUI.Label(new Rect(row.x + 4, row.y, width - 4, lineHeight), lines[i], textStyle);
            }
            GUILayout.EndScrollView();
        }

        private int markedLine = -1;
        private Texture2D marked;
        private Texture2D hovered;

        private static Texture2D SolidTexture(Color color)
        {
            var texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private void SwitchTab(int tab, bool side)
        {
            if (windowTab == tab && sideBySide == side) return;
            windowTab = tab;
            sideBySide = side;
            scroll = Vector2.zero;
            if (windowTab == 1) RefreshResults();
        }

        // One line in the top-left corner whenever the profiler is doing anything, so it is never unclear
        // whether a capture is being recorded. Nothing is drawn while the profiler is idle.
        private void OnGUI()
        {
            string state;
            int pending = RuntimeBridge.PendingHooks;
            if (recording)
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
            if (windowOpen) DrawResults();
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
        private void OnDestroy()
        {
            StopCapture("plugin destroyed", false);
            if (windowOpen) CloseWindow();
        }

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
