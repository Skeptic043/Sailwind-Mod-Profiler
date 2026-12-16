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
        private const int ListedStutters = 30;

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
            void Paragraph(string format, params object[] values) =>
                text.Append(Wrap(string.Format(CultureInfo.InvariantCulture, format, values), "")).AppendLine();

            text.AppendLine(options.Title);
            Line("Loaded mods: {0}", options.LoadedMods);
            if (!string.IsNullOrEmpty(options.Selection))
                Line("Profiled mods: {0} (selected in the Mods setting: {1})", result.ProfiledMods, options.Selection);
            text.AppendLine();

            double frameMs = Ms(frames.TotalTicks) / count;
            double gameMs = frames.GamePhase.Count > 0 ? Ms(frames.GamePhase.TotalTicks) / frames.GamePhase.Count : 0;
            double fps = seconds > 0 ? frames.Frames / seconds : 0;
            if (frames.GamePhase.Count > 0)
                Paragraph("Average frame: {0:0.0} ms ({1:0} fps). Game phase (scripts, physics, animation): {2:0.0} ms. " +
                    "Rendering and everything after: {3:0.0} ms.", frameMs, fps, gameMs, Math.Max(0, frameMs - gameMs));
            else Paragraph("Average frame: {0:0.0} ms ({1:0} fps).", frameMs, fps);
            if (frames.QuarterHighTicks > 0)
                Paragraph("The average frame in each quarter of the run was between {0:0.0} and {1:0.0} ms. Differences " +
                    "between runs smaller than this spread can come from what was on screen rather than from a mod.",
                    Ms(frames.QuarterLowTicks), Ms(frames.QuarterHighTicks));

            bool hooked = main.Cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0);
            if (!hooked)
            {
                Paragraph("Frames detail: no timing hooks, so the figures above have no profiler overhead and mod " +
                    "costs were not recorded. Compare this run with one where a mod is turned off to see that mod's " +
                    "whole cost.");
                text.AppendLine();
                Stutters(text, result, options, null);
                return text.ToString();
            }
            if (main.Cost.Measured) Line("Profiler hooks added about {0:0.0##} ms per frame.", HookMs(result) / count);
            else text.AppendLine("The profiler hooks' cost could not be measured and is included in mod times.");
            text.AppendLine();

            Dictionary<int, List<SlowFrame>> stutterMods = AssignStutters(frames);
            double threshold = options.ThresholdMs;
            int[] listed = Enumerable.Range(0, main.Plugins.Length)
                .Where(plugin => Ms(frames.NetPluginTicks(plugin)) / count > threshold || stutterMods.ContainsKey(plugin))
                .OrderByDescending(plugin => frames.NetPluginTicks(plugin))
                .ToArray();
            string thresholdText = Number(threshold);
            if (listed.Length != 0)
            {
                Paragraph("Time spent running each mod's code, for mods over {0} ms per frame. Objects a mod adds " +
                    "to the world are not included.", thresholdText);
                string[] names = listed.Select(plugin => Name(main, options, plugin)).ToArray();
                int nameWidth = Math.Min(36, names.Max(name => name.Length));
                for (int i = 0; i < listed.Length; i++)
                {
                    int plugin = listed[i];
                    double modMs = Ms(frames.NetPluginTicks(plugin)) / count;
                    string figure = (modMs < 0.1 ? modMs.ToString("0.000", CultureInfo.InvariantCulture) :
                        modMs.ToString("0.00", CultureInfo.InvariantCulture)) + " ms/frame";
                    string share = modMs > threshold
                        ? string.Format(CultureInfo.InvariantCulture, "{0,4:0.0}% of frame", Share(modMs, frameMs)) +
                            (gameMs > 0 ? string.Format(CultureInfo.InvariantCulture, ", {0,2:0}% of game phase",
                                Share(modMs, gameMs)) : "")
                        : "below threshold, listed for stutters";
                    Line("  {0}  {1,14}   {2}", names[i].PadRight(nameWidth), figure, share);
                }
                text.AppendLine();
            }
            else Line("No mod had a recorded cost over {0} ms per frame in this run.", thresholdText);

            int others = Math.Max(0, result.ProfiledMods - listed.Length);
            if (listed.Length == 0)
                Line("All {0} profiled mods were below {1} ms per frame in this test.", result.ProfiledMods, thresholdText);
            else if (others > 0)
                Line("All other {0}mods ({1}) were below {2} ms per frame in this test.",
                    string.IsNullOrEmpty(options.Selection) ? "" : "profiled ", others, thresholdText);
            Line("Recorded mod code in total: {0:0.00} ms of the {1:0.0} ms frame ({2:0}%).",
                Ms(frames.NetOwnedTicks()) / count, frameMs, Share(frames.NetOwnedTicks(), frames.TotalTicks));
            Paragraph("Work a mod causes inside the game's methods or rendering counts as game time, not as the " +
                "mod's. Before reporting a mod's cost to its author, compare Frames runs with and without it in the " +
                "same place.");
            text.AppendLine();

            Stutters(text, result, options, stutterMods);
            return text.ToString();
        }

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

        private static int Culprit(SlowFrame frame)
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

            double seconds = frames.TotalTicks / (double)frequency;
            string times = frames.StutterMultiplier == 2 ? "twice" :
                Number(frames.StutterMultiplier) + " times";
            string definition = "A stutter is a frame that took more than " + times +
                " as long as the frames just before and after it.";
            int total = frames.Stutters.Length + frames.UnrecordedStutters;
            if (total == 0)
            {
                text.Append(Wrap("Stutters: none in " + Number(Math.Round(seconds)) + " s. " + definition, ""))
                    .AppendLine();
                return;
            }
            string often = seconds / total >= 1.5
                ? string.Format(CultureInfo.InvariantCulture, ", about one every {0:0} s", seconds / total)
                : string.Format(CultureInfo.InvariantCulture, ", about {0:0.#} a second", total / seconds);
            text.Append(Wrap(string.Format(CultureInfo.InvariantCulture, "Stutters: {0} in {1:0} s{2}. {3}",
                total, seconds, often, definition), "")).AppendLine();
            if (frames.UnrecordedStutters > 0)
                Line("Details were kept for the first {0}; the other {1} are counted only.", frames.Stutters.Length,
                    frames.UnrecordedStutters);
            text.AppendLine();

            var rows = new List<string[]>();
            var claimed = new HashSet<SlowFrame>();
            if (stutterMods != null)
                foreach (KeyValuePair<int, List<SlowFrame>> group in stutterMods.OrderByDescending(pair => pair.Value.Count))
                {
                    List<SlowFrame> list = group.Value;
                    foreach (SlowFrame frame in list) claimed.Add(frame);
                    double low = list.Min(frame => Ms(frame.PluginTicks[0]));
                    double high = list.Max(frame => Ms(frame.PluginTicks[0]));
                    string range = Math.Abs(high - low) < 0.05 ? high.ToString("0.0", CultureInfo.InvariantCulture)
                        : low.ToString("0.0", CultureInfo.InvariantCulture) + "-" +
                            high.ToString("0.0", CultureInfo.InvariantCulture);
                    rows.Add(new[] { Name(main, options, group.Key), list.Count.ToString(CultureInfo.InvariantCulture),
                        range, When(list, frequency) });
                }
            SlowFrame[] rest = frames.Stutters.Where(frame => !claimed.Contains(frame)).ToArray();
            int collected = rest.Count(frame => frame.Collections > 0);
            int plain = rest.Length - collected;
            bool hooked = stutterMods != null;
            if (collected > 0)
                rows.Add(new[] { "Garbage collection", collected.ToString(CultureInfo.InvariantCulture), "-", "" });
            if (plain > 0)
                rows.Add(new[] { hooked ? "Game or rendering" : "No garbage collection",
                    plain.ToString(CultureInfo.InvariantCulture), "-", "" });
            if (rows.Count != 0)
            {
                int labelWidth = Math.Max(5, rows.Max(row => row[0].Length));
                string CauseRow(string[] row) => hooked
                    ? string.Format(CultureInfo.InvariantCulture, "  {0}  {1,8}  {2,11}  {3}",
                        row[0].PadRight(labelWidth), row[1], row[2], row[3]).TrimEnd()
                    : string.Format(CultureInfo.InvariantCulture, "  {0}  {1,8}", row[0].PadRight(labelWidth), row[1]);
                Header(text, CauseRow(new[] { "Cause", "Stutters", "Mod code ms", "When" }));
                foreach (string[] row in rows) text.AppendLine(CauseRow(row));
                text.AppendLine();
                text.Append(Wrap(hooked
                    ? "A mod is named when its code was more than half of the extra time in a stutter."
                    : "Frames detail records no mod times, so these stutters can come from the game, rendering or mod code.",
                    "")).AppendLine();
                text.AppendLine();
            }

            SlowFrame[] shown = Shown(frames);
            if (shown.Length < frames.Stutters.Length)
                Line("The {0} longest of {1} recorded stutters, in order:", shown.Length, frames.Stutters.Length);
            string StutterRow(string at, string frame, string usual, string game, string render, string gc, string mods) =>
                ("  " + at.PadRight(6) + frame.PadLeft(8) + "  " + usual.PadLeft(8) + "  " + game.PadLeft(7) + "  " +
                    render.PadLeft(9) + "  " +
                    gc.PadRight(3) + (hooked ? "  " + mods : "")).TrimEnd();
            if (shown.Length != 0)
                Header(text, StutterRow("At", "Frame ms", "Usual ms", "Game ms", "Render ms", "GC", "Mod code ms"));
            foreach (SlowFrame frame in shown)
            {
                bool phased = frame.GamePhaseTicks > 0;
                text.AppendLine(StutterRow(Clock(frame.StartTicks, frequency), Fixed(Ms(frame.Ticks)),
                    Fixed(Ms(frame.UsualTicks)),
                    phased ? Fixed(Ms(frame.GamePhaseTicks)) : "-",
                    phased ? Fixed(Ms(Math.Max(0, frame.Ticks - frame.GamePhaseTicks))) : "-",
                    frame.Collections > 0 ? "yes" : "no", StutterMods(main, frame, frequency, false)));
            }
        }

        // The longest stutters, in the order they happened.
        private static SlowFrame[] Shown(FrameStats frames) =>
            frames.Stutters.Length <= ListedStutters ? frames.Stutters :
                frames.Stutters.OrderByDescending(frame => frame.Ticks).Take(ListedStutters)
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

        // When a mod's stutters happened: a steady interval when there is one, otherwise the times.
        private static string When(List<SlowFrame> list, long frequency)
        {
            if (list.Count == 1) return Clock(list[0].StartTicks, frequency);
            string first = Clock(list[0].StartTicks, frequency);
            string last = Clock(list[list.Count - 1].StartTicks, frequency);
            if (list.Count >= 3)
            {
                double[] gaps = new double[list.Count - 1];
                for (int i = 1; i < list.Count; i++)
                    gaps[i - 1] = (list[i].StartTicks - list[i - 1].StartTicks) / (double)frequency;
                double[] sorted = gaps.OrderBy(gap => gap).ToArray();
                double median = sorted[sorted.Length / 2];
                if (median >= 0.5 && gaps.All(gap => Math.Abs(gap - median) <= median * 0.2))
                    return string.Format(CultureInfo.InvariantCulture, "every {0} s from {1} to {2}",
                        Number(Math.Round(median, median < 10 ? 1 : 0)), first, last);
            }
            const int Shown = 5;
            string listed = string.Join(", ", list.Take(Shown).Select(frame => Clock(frame.StartTicks, frequency)).ToArray());
            return listed + (list.Count > Shown ? " and " + (list.Count - Shown) + " more until " + last : "");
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
        internal static string Details(CaptureResult result)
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
            text.AppendLine("METHODS BY TOTAL TIME (each includes the methods it calls)");
            text.AppendLine(MethodHeader);
            foreach (int method in CaptureJson.Rank(main, false, 30)) MethodLine(main, method);
            text.AppendLine();

            text.AppendLine("METHODS BY SLOWEST RECORDED CALL");
            text.AppendLine(MethodHeader);
            foreach (int method in CaptureJson.Rank(main, true, 15)) MethodLine(main, method);

            int[] workers = CaptureJson.Rank(background, false, 15);
            if (workers.Length != 0)
            {
                text.AppendLine();
                text.AppendLine("BACKGROUND THREADS (wall time on audio and worker threads, not frame cost)");
                text.AppendLine(MethodHeader);
                foreach (int method in workers) MethodLine(background, method);
            }

            SlowFrame[] stutters = Shown(frames);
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
            return text.ToString();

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

        private static string Plural(int count, string noun) => count + " " + noun + (count == 1 ? "" : "s");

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
        internal static string Wrap(string value, string lead) => Wrap(value, lead, new string(' ', lead.Length));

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
