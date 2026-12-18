using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SailwindModProfiler.Runtime
{
    // Everything one finished capture measured, kept so its report can be written again with other settings.
    internal sealed class CaptureResult
    {
        internal CaptureSnapshot Main;
        internal CaptureSnapshot Background;
        internal FrameStats Frames;
        internal long Frequency;
        internal string[] UntimedPlugins = new string[0];
        internal int ProfiledMods;
        // GUIDs of the mods this capture hooked; others can have figures left from an earlier capture.
        internal HashSet<string> ProfiledGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Optional one-shot scene snapshot captured when the run ends.
        internal SceneCensusSnapshot Census;
    }

    internal sealed class ReportOptions
    {
        internal string Title = "";
        internal int LoadedMods;
        // Empty when every loaded mod was profiled.
        internal string Selection = "";
        internal double ThresholdMs = 0.1;
        // Plugin GUID to version, for the names in the report.
        internal Func<string, string> Version = guid => null;
    }

    // The plain-text report: a factual summary for players, then details for mod authors.
    internal static class CaptureReport
    {
        private const int Width = 72;
        private const int ListedStutters = 10;
        private const int DetailedStutters = 30;

        internal static string Text(CaptureResult result, ReportOptions options) =>
            Summary(result, options) + Environment.NewLine + Details(result);

        internal static string Summary(CaptureResult result, ReportOptions options)
        {
            CaptureSnapshot main = result.Main;
            FrameStats frames = result.Frames;
            long frequency = result.Frequency;
            var text = new StringBuilder(4096);
            double count = Math.Max(1, frames.Frames);
            double seconds = frames.TotalTicks / (double)frequency;
            double Ms(double ticks) => ticks * 1000.0 / frequency;
            void Line(string format, params object[] values) =>
                text.AppendFormat(CultureInfo.InvariantCulture, format, values).AppendLine();

            text.AppendLine(options.Title);
            Line("Mods       {0} loaded", options.LoadedMods);
            if (!string.IsNullOrEmpty(options.Selection))
                Line("Profiled   {0} (Mods setting: {1})", result.ProfiledMods, options.Selection);
            text.AppendLine();

            double frameMs = Ms(frames.TotalTicks) / count;
            double gameMs = frames.GamePhase.Count > 0 ? Ms(frames.GamePhase.TotalTicks) / frames.GamePhase.Count : 0;
            double fps = seconds > 0 ? frames.Frames / seconds : 0;
            Line("Frame      {0:0.0} ms ({1:0} fps){2}", frameMs, fps, gameMs > 0
                ? string.Format(CultureInfo.InvariantCulture, "   game {0:0.0} \u00b7 render {1:0.0}", gameMs,
                    Math.Max(0, frameMs - gameMs)) : "");
            if (frames.QuarterHighTicks > 0)
                Line("Range      {0:0.0}-{1:0.0} ms between quarters of the run", Ms(frames.QuarterLowTicks),
                    Ms(frames.QuarterHighTicks));
            int stutterCount = frames.Stutters.Length + frames.UnrecordedStutters;
            int collected = frames.Stutters.Count(frame => frame.Collections > 0);
            Line("Stutters   {0}{1}", stutterCount == 0 ? "none" : stutterCount.ToString(CultureInfo.InvariantCulture),
                collected > 0 ? " (" + collected + " during garbage collection)" : "");
            if (result.Census != null) Line("Scene      {0}", result.Census.SummaryLine());
            text.AppendLine();

            bool hooked = main.Cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0);
            Dictionary<int, List<SlowFrame>> stutterMods = null;
            if (!hooked) text.AppendLine("Frames detail: no mod times recorded.");
            else
            {
                stutterMods = AssignStutters(frames);
                double threshold = options.ThresholdMs;
                int[] listed = Enumerable.Range(0, main.Plugins.Length)
                    .Where(plugin => Ms(frames.NetPluginTicks(plugin)) / count > threshold)
                    .OrderByDescending(plugin => frames.NetPluginTicks(plugin))
                    .ToArray();
                var rows = new List<string[]>();
                foreach (int plugin in listed)
                {
                    double modMs = Ms(frames.NetPluginTicks(plugin)) / count;
                    rows.Add(new[] { Name(main, options, plugin), Figure(modMs),
                        string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", Share(modMs, frameMs)) });
                }
                int others = Math.Max(0, result.ProfiledMods - listed.Length);
                if (others > 0)
                    rows.Add(new[] { others + (listed.Length == 0 ? " mod" : " other mod") + (others == 1 ? "" : "s"),
                        "< " + Number(threshold), "" });
                if (main.Cost.Measured)
                {
                    double hookMs = HookMs(result) / count;
                    rows.Add(new[] { "Profiler hooks", Figure(hookMs),
                        string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", Share(hookMs, frameMs)) });
                }
                int nameWidth = Math.Max(20, Math.Min(36, rows.Max(row => row[0].Length)));
                string ModRow(string[] row) =>
                    ("  " + Clip(row[0], nameWidth).PadRight(nameWidth) + row[1].PadLeft(10) + row[2].PadLeft(10)).TrimEnd();
                Header(text, ModRow(new[] { "Mod code", "ms/frame", "of frame" }));
                foreach (string[] row in rows) text.AppendLine(ModRow(row));
            }
            text.AppendLine();
            Stutters(text, result, options, stutterMods);
            text.AppendLine();
            text.AppendLine(ReadmeLine);
            return text.ToString();
        }

        internal const string ReadmeLine = "See the README for details on how to read these numbers.";

        private static string Figure(double ms) =>
            ms.ToString(ms < 0.1 ? "0.000" : "0.00", CultureInfo.InvariantCulture);

        private static string Clip(string name, int width) => name.Length <= width ? name : name.Substring(0, width - 1) + "~";

        // Each stutter goes to the mod whose code was more than half of the time the frame ran over its usual length.
        internal static Dictionary<int, List<SlowFrame>> AssignStutters(FrameStats frames)
        {
            var assigned = new Dictionary<int, List<SlowFrame>>();
            foreach (SlowFrame frame in frames.Stutters)
            {
                int plugin = Culprit(frame);
                if (plugin < 0) continue;
                if (!assigned.TryGetValue(plugin, out List<SlowFrame> list)) assigned[plugin] = list = new List<SlowFrame>();
                list.Add(frame);
            }
            return assigned;
        }

        internal static int Culprit(SlowFrame frame)
        {
            if (frame.Plugins.Length == 0) return -1;
            long extra = Math.Max(1, frame.Ticks - frame.UsualTicks);
            return frame.PluginTicks[0] * 2 > extra ? frame.Plugins[0] : -1;
        }

        private static void Stutters(StringBuilder text, CaptureResult result, ReportOptions options,
            Dictionary<int, List<SlowFrame>> stutterMods)
        {
            FrameStats frames = result.Frames;
            CaptureSnapshot main = result.Main;
            long frequency = result.Frequency;
            double Ms(double ticks) => ticks * 1000.0 / frequency;
            void Line(string format, params object[] values) =>
                text.AppendFormat(CultureInfo.InvariantCulture, format, values).AppendLine();

            bool hooked = stutterMods != null;
            SlowFrame[] shown = Shown(frames, ListedStutters);
            if (shown.Length == 0) return;
            string StutterRow(string at, string frame, string usual, string cause) =>
                ("  " + at.PadRight(8) + frame.PadLeft(6) + usual.PadLeft(7) + "  " + cause).TrimEnd();
            Header(text, StutterRow("Stutter", "Frame", "Usual", "Most of it"));
            foreach (SlowFrame frame in shown)
            {
                int culprit = hooked ? Culprit(frame) : -1;
                string cause = culprit >= 0 ? Name(main, options, culprit) + " " + Fixed(Ms(frame.PluginTicks[0]))
                    : frame.Collections > 0 ? "garbage collection"
                    : hooked ? "game or rendering" : "-";
                text.AppendLine(StutterRow(Clock(frame.StartTicks, frequency), Fixed(Ms(frame.Ticks)),
                    Fixed(Ms(frame.UsualTicks)), cause));
            }
            if (shown.Length < frames.Stutters.Length)
                Line("  The {0} longest are shown.", shown.Length);
            if (frames.UnrecordedStutters > 0)
                Line("  {0} more were counted without details.", frames.UnrecordedStutters);
        }

        // The longest stutters, in the order they happened.
        private static SlowFrame[] Shown(FrameStats frames, int most) =>
            frames.Stutters.Length <= most ? frames.Stutters :
                frames.Stutters.OrderByDescending(frame => frame.Ticks).Take(most)
                    .OrderBy(frame => frame.StartTicks).ToArray();

        // The two mods with the most code in a stutter, optionally with their heaviest method.
        private static string StutterMods(CaptureSnapshot main, SlowFrame frame, long frequency, bool methods)
        {
            var parts = new List<string>();
            long named = 0;
            for (int i = 0; i < frame.Plugins.Length && parts.Count < 2; i++)
            {
                double ms = frame.PluginTicks[i] * 1000.0 / frequency;
                if (ms < 0.05) break;
                named += frame.PluginTicks[i];
                string method = methods ? TopMethod(main, frame, frame.Plugins[i]) : null;
                parts.Add(main.PluginNames[frame.Plugins[i]] + " " + Fixed(ms) + (method == null ? "" : " (" + method + ")"));
            }
            // The rest of the mod code in the frame, so the row still adds up when more mods ran.
            double others = (frame.OwnedTicks - named) * 1000.0 / frequency;
            if (others >= 0.05) parts.Add((parts.Count == 0 ? "mods " : "other mods ") + Fixed(others));
            return parts.Count == 0 ? "-" : string.Join(", ", parts.ToArray());
        }

        private static string Fixed(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

        // A table header with a line under it.
        internal static void Header(StringBuilder text, string header)
        {
            text.AppendLine(header);
            text.AppendLine("  " + new string('\u2500', Math.Max(0, header.Length - 2)));
        }


        private static string TopMethod(CaptureSnapshot main, SlowFrame frame, int plugin)
        {
            for (int i = 0; i < frame.Methods.Length; i++)
                if (main.MethodPlugins[frame.Methods[i]] == plugin) return ShortMethod(main.MethodNames[frame.Methods[i]]);
            return null;
        }

        // "Namespace.Type+Nested.Method(Args)" becomes "Nested.Method".
        internal static string ShortMethod(string name)
        {
            int open = name.IndexOf('(');
            if (open >= 0) name = name.Substring(0, open);
            string[] parts = name.Split('.', '+');
            return parts.Length <= 2 ? name : parts[parts.Length - 2] + "." + parts[parts.Length - 1];
        }

        private static string Name(CaptureSnapshot main, ReportOptions options, int plugin)
        {
            string version = options.Version(main.PluginGuids[plugin]);
            return main.PluginNames[plugin] + (string.IsNullOrEmpty(version) ? "" : " " + version);
        }

        internal static double HookMs(CaptureResult result)
        {
            HookCost cost = result.Main.Cost;
            if (!cost.Measured) return 0;
            double hooks = 0;
            foreach (MetricSnapshot method in result.Main.Methods)
                hooks += method.Calls * cost.Timed + (method.Invocations - method.Calls) * cost.Untimed;
            return hooks * 1000.0 / result.Frequency;
        }

        // The tables behind the summary: every timed mod and method, sampling and background threads.
        internal static string Details(CaptureResult result, int? filterPlugin = null)
        {
            CaptureSnapshot main = result.Main;
            CaptureSnapshot background = result.Background;
            FrameStats frames = result.Frames;
            long frequency = result.Frequency;
            var text = new StringBuilder(4096);
            double count = Math.Max(1, frames.Frames);
            double seconds = frames.TotalTicks / (double)frequency;
            HookCost cost = main.Cost;
            double Ms(double ticks) => ticks * 1000.0 / frequency;
            double Ns(double ticks) => ticks * 1e9 / frequency;
            void Line(string format, params object[] values) =>
                text.AppendFormat(CultureInfo.InvariantCulture, format, values).AppendLine();
            void Spread(string label, Durations durations) =>
                Line("{0} in ms: average {1:0.00}, median {2:0.00}, 95th percentile {3:0.00}, 99th {4:0.00}, worst {5:0.00}",
                    label, Ms(durations.TotalTicks) / Math.Max(1, durations.Count), Ms(durations.Percentile(0.5)),
                    Ms(durations.Percentile(0.95)), Ms(durations.Percentile(0.99)), Ms(durations.MaximumTicks));

            text.AppendLine("DETAILS FOR MOD AUTHORS");
            Line("{0:0.0} s over {1} frames. {2} garbage collections.", seconds, frames.Frames, frames.Collections);
            Spread("Frame time", frames.FrameTimes);
            if (frames.GamePhase.Count > 0)
                Spread("Game phase (physics, scripts and animation to the end of LateUpdate; not OnGUI or rendering)",
                    frames.GamePhase);

            bool timed = cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0);
            if (!timed)
            {
                text.AppendLine("No timing hooks, so the figures above are free of profiler overhead.");
                AppendCensus();
                return text.ToString();
            }

            if (cost.Measured)
                Line("Profiler hooks: at least {0:0} ns per timed call and {1:0} ns per skipped call, about {2:0.000} ms " +
                    "per frame in all. Frame and game-phase times include that. Mod and method times have the hooks' " +
                    "measured share removed, including hooks on calls nested inside them.",
                    Ns(cost.Timed), Ns(cost.Untimed), HookMs(result) / count);
            else text.AppendLine("The hooks' cost could not be measured, so mod times include the profiler's overhead.");
            text.AppendLine("Mod times include work inside their calls, such as game code and other mods' patches.");
            if (main.SampledMethodsByPlugin.Any(methods => methods > 0) || background.SampledMethodsByPlugin.Any(methods => methods > 0))
                text.AppendLine("Methods called too often to time every call are sampled: the skipped calls are estimated " +
                    "from the timed ones and included in the totals.");
            text.AppendLine();

            text.AppendLine("MODS BY MAIN-THREAD TIME");
            text.AppendLine("  ms/frame   share  calls/frame  worst timed frame ms  active frames  mod");
            foreach (int plugin in Enumerable.Range(0, main.Plugins.Length)
                .Where(index => main.Plugins[index].Calls > 0)
                .OrderByDescending(index => frames.NetPluginTicks(index))
                .ThenByDescending(index => main.Plugins[index].Ticks))
                Line("  {0,8:0.000}  {1,5:0.0}%  {2,11:0.0}  {3,20:0.00}  {4,12:0.0}%  {5}",
                    Ms(frames.NetPluginTicks(plugin)) / count,
                    Share(frames.NetPluginTicks(plugin), frames.TotalTicks),
                    frames.PluginInvocations[plugin] / count, Ms(frames.PluginWorstTicks[plugin]),
                    Share(frames.PluginFrames[plugin], frames.Frames), main.PluginNames[plugin] +
                    (main.SampledMethodsByPlugin[plugin] == 0 ? "" : " (includes sampled calls)"));
            text.AppendLine();

            if (result.UntimedPlugins.Length != 0)
            {
                text.AppendLine("SELECTED MODS WITHOUT MAIN-THREAD TIMINGS");
                foreach (string row in result.UntimedPlugins) Line("  {0}", row);
                text.AppendLine();
            }

            const string MethodHeader = "  ms/frame  total ms  average us    max ms       calls  mod: method";
            string filterSuffix = filterPlugin.HasValue && filterPlugin.Value >= 0 && filterPlugin.Value < main.PluginNames.Length
                ? " (filtered to " + main.PluginNames[filterPlugin.Value] + ")" : "";
            int[] FilterMethods(CaptureSnapshot capture, bool byMaximum, int limit)
            {
                if (!filterPlugin.HasValue) return CaptureJson.Rank(capture, byMaximum, limit);
                int target = filterPlugin.Value;
                var measured = Enumerable.Range(0, capture.Methods.Length)
                    .Where(index => capture.Methods[index].Calls > 0 && capture.MethodPlugins[index] == target);
                return (byMaximum
                        ? measured.OrderByDescending(index => capture.Methods[index].Maximum)
                            .ThenByDescending(index => capture.Methods[index].Ticks)
                        : measured.OrderByDescending(index => capture.NetTicks(index))
                            .ThenByDescending(index => capture.Methods[index].Maximum))
                    .Take(limit)
                    .ToArray();
            }

            text.AppendLine("METHODS BY TOTAL TIME (each includes the methods it calls)" + filterSuffix);
            text.AppendLine(MethodHeader);
            foreach (int method in FilterMethods(main, false, 30)) MethodLine(main, method);
            text.AppendLine();

            text.AppendLine("METHODS BY SLOWEST RECORDED CALL" + filterSuffix);
            text.AppendLine(MethodHeader);
            foreach (int method in FilterMethods(main, true, 15)) MethodLine(main, method);

            int[] workers = FilterMethods(background, false, 15);
            if (workers.Length != 0)
            {
                text.AppendLine();
                text.AppendLine("BACKGROUND THREADS (wall time on audio and worker threads, not frame cost)" + filterSuffix);
                text.AppendLine(MethodHeader);
                foreach (int method in workers) MethodLine(background, method);
            }

            SlowFrame[] stutters = Shown(frames, DetailedStutters);
            if (stutters.Length != 0)
            {
                text.AppendLine();
                text.AppendLine("STUTTERS WITH THE HEAVIEST METHOD OF EACH MOD");
                Header(text, "  " + "At".PadRight(6) + "Frame ms".PadLeft(8) + "  Mod code ms (method)");
                foreach (SlowFrame frame in stutters)
                    text.AppendLine("  " + Clock(frame.StartTicks, frequency).PadRight(6) + Fixed(Ms(frame.Ticks)).PadLeft(8) +
                        "  " + StutterMods(main, frame, frequency, true));
            }

            SamplingSection(main, "MAIN THREAD");
            SamplingSection(background, "BACKGROUND THREADS");
            AppendCensus();
            return text.ToString();

            void AppendCensus()
            {
                if (result.Census == null || result.Census.TopPhysicsRoots == null || result.Census.TopPhysicsRoots.Length == 0)
                    return;
                text.AppendLine();
                text.AppendLine("SCENE CENSUS (top root objects by rigidbody count)");
                foreach (SceneRootCount root in result.Census.TopPhysicsRoots)
                    Line("  {0,5}  {1}", root.Rigidbodies, root.Name);
            }

            void MethodLine(CaptureSnapshot capture, int method)
            {
                MetricSnapshot metric = capture.Methods[method];
                double net = capture.NetTicks(method);
                Line("  {0,8:0.000}  {1,8:0.0}  {2,10:0.0}  {3,8:0.00}  {4,10}  {5}: {6}", Ms(net) / count, Ms(net),
                    Ms(net) * 1000 / Math.Max(1, metric.EstimatedCalls), Ms(metric.Maximum), metric.Invocations,
                    capture.PluginNames[capture.MethodPlugins[method]], capture.MethodNames[method] +
                    (metric.SampledInvocations == 0 ? "" : " (sampled)"));
            }

            void SamplingSection(CaptureSnapshot capture, string thread)
            {
                int[] sampled = Enumerable.Range(0, capture.Methods.Length)
                    .Where(i => capture.Methods[i].SampledInvocations > 0)
                    .OrderByDescending(i => capture.NetTicks(i))
                    .ToArray();
                if (sampled.Length == 0) return;
                text.AppendLine();
                text.AppendLine("SAMPLED METHODS (" + thread + ")");
                foreach (int index in sampled)
                {
                    MetricSnapshot metric = capture.Methods[index];
                    string estimate = metric.Samples == 0 ? "no samples, estimate unavailable" :
                        Ms(capture.NetTicks(index)).ToString("0.000", CultureInfo.InvariantCulture) + " ms estimated" +
                        (metric.Samples < CaptureJson.MinimumSamples ? " (few samples)" : "");
                    Line("  {0}: {1} calls, {2} of {3} timed while sampling, {4}",
                        capture.PluginNames[capture.MethodPlugins[index]] + " / " + capture.MethodNames[index],
                        metric.Invocations, metric.Samples, metric.SampledInvocations, estimate);
                }
            }
        }

        internal static string Clock(long ticks, long frequency)
        {
            long total = Math.Max(0, ticks / frequency);
            return total >= 3600
                ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", total / 3600, total / 60 % 60, total % 60)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", total / 60, total % 60);
        }


        internal static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static double Share(double part, double whole) => whole > 0 ? part * 100.0 / whole : 0;

        // Breaks every line longer than the given width at spaces, continuing under the line's own indent, so the
        // window never needs to scroll sideways.
        internal static string[] Fit(string value, int columns)
        {
            var lines = new List<string>();
            columns = Math.Max(10, columns);
            foreach (string raw in value.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd();
                int lead = line.Length - line.TrimStart(' ').Length;
                string indent = new string(' ', lead < columns / 2 ? lead : 0);
                while (line.Length > columns)
                {
                    int cut = line.LastIndexOf(' ', columns);
                    if (cut <= indent.Length) cut = columns;
                    lines.Add(line.Substring(0, cut).TrimEnd());
                    line = indent + line.Substring(cut).TrimStart(' ');
                }
                lines.Add(line);
            }
            return lines.ToArray();
        }

        // Wraps at the report width; lines after the first are indented to line up under the text.

        internal static string Wrap(string value, string lead, string indent)
        {
            var text = new StringBuilder();
            string line = lead;
            bool empty = true;
            foreach (string word in value.Split(' '))
            {
                if (word.Length == 0) continue;
                if (!empty && line.Length + 1 + word.Length > Width)
                {
                    text.AppendLine(line);
                    line = indent;
                    empty = true;
                }
                line += (empty ? "" : " ") + word;
                empty = false;
            }
            return text.Append(line).ToString();
        }
    }
}
