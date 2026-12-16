using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SailwindModProfiler
{
    internal sealed class RunMod
    {
        internal string Guid = "";
        internal string Name = "";
        internal string Version = "";
        // Net main-thread time per frame; null when the run recorded no time for the mod.
        internal double? MsPerFrame;
    }

    // The headline figures of one capture, kept after the capture so later runs can be compared with it.
    internal sealed class RunSummary
    {
        internal string Name = "";
        internal DateTime Time;
        internal string Detail = "";
        internal string ProfilerVersion = "";
        internal string GameVersion = "";
        internal string Resolution = "";
        internal string Quality = "";
        internal double Seconds;
        internal long Frames;
        internal double FrameMs;
        // Zero in summaries saved before these were recorded.
        internal double MedianMs;
        internal double P95Ms;
        internal double P99Ms;
        internal double WorstMs;
        // Zero when the game phase was not recorded.
        internal double GamePhaseMs;
        // Null for runs without timing hooks.
        internal double? ModMs;
        internal double HookMs;
        internal int Collections;
        internal int Stutters;
        internal double StutterThresholdMs;
        internal List<RunMod> Mods = new List<RunMod>();

        internal string Label => Time.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

        internal string Serialize()
        {
            var text = new StringBuilder();
            void Put(string key, string value) => text.Append(key).Append('=').Append(value).Append('\n');
            Put("name", Clean(Name));
            Put("time", Time.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            Put("detail", Clean(Detail));
            Put("profiler", Clean(ProfilerVersion));
            Put("game", Clean(GameVersion));
            Put("resolution", Clean(Resolution));
            Put("quality", Clean(Quality));
            Put("seconds", Number(Seconds));
            Put("frames", Frames.ToString(CultureInfo.InvariantCulture));
            Put("frame_ms", Number(FrameMs));
            Put("median_ms", Number(MedianMs));
            Put("p95_ms", Number(P95Ms));
            Put("p99_ms", Number(P99Ms));
            Put("worst_ms", Number(WorstMs));
            Put("game_phase_ms", Number(GamePhaseMs));
            Put("mod_ms", ModMs.HasValue ? Number(ModMs.Value) : "");
            Put("hook_ms", Number(HookMs));
            Put("gc", Collections.ToString(CultureInfo.InvariantCulture));
            Put("stutters", Stutters.ToString(CultureInfo.InvariantCulture));
            Put("stutter_threshold_ms", Number(StutterThresholdMs));
            foreach (RunMod mod in Mods)
                Put("mod", Clean(mod.Guid) + "\t" + Clean(mod.Name) + "\t" + Clean(mod.Version) + "\t" +
                    (mod.MsPerFrame.HasValue ? Number(mod.MsPerFrame.Value) : ""));
            return text.ToString();
        }

        // Returns null when the text is not a run summary.
        internal static RunSummary Parse(string text)
        {
            var run = new RunSummary();
            bool timed = false;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                string key = line.Substring(0, equals);
                string value = line.Substring(equals + 1);
                switch (key)
                {
                    case "name": run.Name = value; break;
                    case "time":
                        timed = DateTime.TryParseExact(value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out run.Time);
                        break;
                    case "detail": run.Detail = value; break;
                    case "profiler": run.ProfilerVersion = value; break;
                    case "game": run.GameVersion = value; break;
                    case "resolution": run.Resolution = value; break;
                    case "quality": run.Quality = value; break;
                    case "seconds": run.Seconds = Real(value); break;
                    case "frames": long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Frames); break;
                    case "frame_ms": run.FrameMs = Real(value); break;
                    case "median_ms": run.MedianMs = Real(value); break;
                    case "p95_ms": run.P95Ms = Real(value); break;
                    case "p99_ms": run.P99Ms = Real(value); break;
                    case "worst_ms": run.WorstMs = Real(value); break;
                    case "game_phase_ms": run.GamePhaseMs = Real(value); break;
                    case "mod_ms": run.ModMs = value.Length == 0 ? (double?)null : Real(value); break;
                    case "hook_ms": run.HookMs = Real(value); break;
                    case "gc": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Collections); break;
                    case "stutters": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Stutters); break;
                    case "stutter_threshold_ms": run.StutterThresholdMs = Real(value); break;
                    case "mod":
                        string[] fields = value.Split('\t');
                        if (fields.Length < 4) break;
                        run.Mods.Add(new RunMod
                        {
                            Guid = fields[0], Name = fields[1], Version = fields[2],
                            MsPerFrame = fields[3].Length == 0 ? (double?)null : Real(fields[3])
                        });
                        break;
                }
            }
            return timed && run.Frames > 0 ? run : null;
        }

        private static double Real(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;

        private static string Clean(string value) =>
            (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        internal static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    internal static class RunHistory
    {
        private const string Extension = ".run";

        internal static void Save(string directory, RunSummary run)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, run.Name + Extension), run.Serialize(), new UTF8Encoding(false));
        }

        // The newest runs first. Files that cannot be read are left out.
        internal static List<RunSummary> Load(string directory, int count)
        {
            var runs = new List<RunSummary>();
            if (!Directory.Exists(directory)) return runs;
            foreach (string path in Directory.GetFiles(directory, "*" + Extension)
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal))
            {
                if (runs.Count >= count) break;
                RunSummary run;
                try { run = RunSummary.Parse(File.ReadAllText(path)); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (run != null) runs.Add(run);
            }
            return runs;
        }

        // Runs side by side, newest first, then what changed between each run and the one before it.
        internal static string Compare(IList<RunSummary> runs, double thresholdMs)
        {
            var text = new StringBuilder();
            void Line(string format, params object[] values) =>
                text.AppendFormat(CultureInfo.InvariantCulture, format, values).AppendLine();
            if (runs.Count == 0) return "No earlier runs to compare yet. Each capture adds one." + Environment.NewLine;

            text.AppendLine(Advice);
            text.AppendLine();
            Line("Last {0}, newest first", runs.Count == 1 ? "run" : runs.Count + " runs");
            Runtime.CaptureReport.Header(text, string.Format(CultureInfo.InvariantCulture,
                "  {0,-13} {1,-9} {2,10} {3,11} {4,9} {5,9} {6,5} {7,5}",
                "When", "Detail", "Avg frame", "Game phase", "Mod code", "Stutters", "GC", "Mods"));
            foreach (RunSummary run in runs)
                Line("  {0,-13} {1,-9} {2,10} {3,11} {4,9} {5,9} {6,5} {7,5}", run.Label, run.Detail,
                    Ms(run.FrameMs, 1), run.GamePhaseMs > 0 ? Ms(run.GamePhaseMs, 1) : "-",
                    run.ModMs.HasValue ? Ms(run.ModMs.Value, 2) : "-", run.Stutters, run.Collections, run.Mods.Count);
            if (runs.Count == 1)
            {
                text.AppendLine();
                text.AppendLine("Run another capture to compare it with this one.");
                return text.ToString();
            }

            text.AppendLine();
            text.AppendLine("Changes from each run to the next");
            for (int i = 0; i + 1 < runs.Count; i++)
            {
                RunSummary newer = runs[i];
                RunSummary older = runs[i + 1];
                var sentences = new List<string>();
                string mods = ModChanges(older, newer);
                sentences.Add(mods.Length == 0 ? "No mod changes." : mods);
                var figures = new List<string>
                {
                    "average frame " + Signed(newer.FrameMs - older.FrameMs)
                };
                if (newer.GamePhaseMs > 0 && older.GamePhaseMs > 0)
                    figures.Add("game phase " + Signed(newer.GamePhaseMs - older.GamePhaseMs));
                figures.Add("stutters " + older.Stutters + " to " + newer.Stutters);
                figures.Add("garbage collections " + older.Collections + " to " + newer.Collections);
                sentences.Add(Capitalize(string.Join(", ", figures.ToArray())) + ".");
                string costs = CostChanges(older, newer, thresholdMs);
                if (costs.Length != 0) sentences.Add(costs);
                sentences.AddRange(Differences(older, newer));
                text.AppendLine(Runtime.CaptureReport.Wrap(string.Join(" ", sentences.ToArray()),
                    "  " + older.Label + " to " + newer.Label + ": ", "    "));
            }
            return text.ToString();
        }

        internal const string Advice =
            "For the most accurate results, compare profiler runs taken in the same place doing the same activities";
        internal const int MostSideBySide = 4;

        // The selected runs in columns, oldest first, with the mods that differ between them.
        internal static string SideBySide(IList<RunSummary> selected, double thresholdMs)
        {
            var text = new StringBuilder();
            RunSummary[] runs = selected.OrderBy(run => run.Time).ToArray();
            if (runs.Length == 0) return "Choose runs above to show them side by side." + Environment.NewLine;
            string Row(string label, Func<RunSummary, string> cell, int width = 20) =>
                ("  " + label.PadRight(width) + string.Concat(runs.Select(run => cell(run).PadRight(14)).ToArray())).TrimEnd();
            string Figure(double value, int decimals) => value > 0
                ? value.ToString(decimals == 1 ? "0.0" : "0.00", CultureInfo.InvariantCulture) : "-";

            text.AppendLine(Advice);
            text.AppendLine();
            Runtime.CaptureReport.Header(text, Row("", run => run.Label));
            text.AppendLine(Row("Detail", run => run.Detail));
            text.AppendLine(Row("Average frame ms", run => Figure(run.FrameMs, 1)));
            text.AppendLine(Row("Median frame ms", run => Figure(run.MedianMs, 1)));
            text.AppendLine(Row("Slowest 1 in 20 ms", run => Figure(run.P95Ms, 1)));
            text.AppendLine(Row("Slowest 1 in 100 ms", run => Figure(run.P99Ms, 1)));
            text.AppendLine(Row("Worst frame ms", run => Figure(run.WorstMs, 1)));
            text.AppendLine(Row("Game phase ms", run => Figure(run.GamePhaseMs, 1)));
            text.AppendLine(Row("Rendering ms", run => run.GamePhaseMs > 0 ? Figure(run.FrameMs - run.GamePhaseMs, 1) : "-"));
            text.AppendLine(Row("Mod code ms", run => run.ModMs.HasValue ? Figure(run.ModMs.Value, 2) : "-"));
            text.AppendLine(Row("Profiler hooks ms", run => Figure(run.HookMs, 2)));
            text.AppendLine(Row("Stutters", run => run.Stutters.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine(Row("Stutter over ms", run => Figure(run.StutterThresholdMs, 1)));
            text.AppendLine(Row("Garbage collections", run => run.Collections.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine(Row("Seconds", run => run.Seconds.ToString("0", CultureInfo.InvariantCulture)));
            text.AppendLine(Row("Mods loaded", run => run.Mods.Count.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine(Row("Resolution", run => run.Resolution));
            text.AppendLine(Row("Graphics quality", run => run.Quality));
            text.AppendLine(Row("Game version", run => run.GameVersion));
            text.AppendLine();
            text.AppendLine(Runtime.CaptureReport.Wrap("Slowest 1 in 20 is the frame time that one frame in 20 took longer " +
                "than, and Slowest 1 in 100 the same for one frame in 100.", ""));

            // Mods over the threshold in any run, and mods some runs did not load.
            Dictionary<string, RunMod>[] indexes = runs.Select(Index).ToArray();
            var shown = new List<string>();
            foreach (Dictionary<string, RunMod> index in indexes)
                foreach (RunMod mod in index.Values)
                    if (!shown.Contains(mod.Guid, StringComparer.OrdinalIgnoreCase) &&
                        (indexes.Any(other => !other.ContainsKey(mod.Guid)) ||
                            indexes.Any(other => other.TryGetValue(mod.Guid, out RunMod same) &&
                                same.MsPerFrame.HasValue && same.MsPerFrame.Value > thresholdMs)))
                        shown.Add(mod.Guid);
            text.AppendLine();
            if (shown.Count == 0)
            {
                text.AppendLine(Runtime.CaptureReport.Wrap("No mod was over " + Runtime.CaptureReport.Number(thresholdMs) +
                    " ms per frame or missing from one of these runs.", ""));
                return text.ToString();
            }
            text.AppendLine("Mod code in ms per frame, for mods over " + Runtime.CaptureReport.Number(thresholdMs) +
                " ms or missing from a run");
            string NameOf(string guid) => indexes.Select(index => index.TryGetValue(guid, out RunMod mod) ? mod.Name : null)
                .First(found => found != null);
            int nameWidth = Math.Max(20, shown.Max(guid => NameOf(guid).Length) + 2);
            Runtime.CaptureReport.Header(text, Row("Mod", run => run.Label, nameWidth));
            foreach (string guid in shown.OrderBy(guid => indexes.Select(index =>
                index.TryGetValue(guid, out RunMod mod) ? mod.MsPerFrame ?? 0 : 0).Max() * -1))
            {
                text.AppendLine(Row(NameOf(guid), run =>
                {
                    RunMod mod = Index(run).TryGetValue(guid, out RunMod found) ? found : null;
                    return mod == null ? "not loaded" : mod.MsPerFrame.HasValue
                        ? mod.MsPerFrame.Value.ToString("0.00", CultureInfo.InvariantCulture) : "-";
                }, nameWidth));
            }
            text.AppendLine("A dash means the run did not time mods.");
            return text.ToString();
        }

        private static string ModChanges(RunSummary older, RunSummary newer)
        {
            Dictionary<string, RunMod> before = Index(older);
            Dictionary<string, RunMod> after = Index(newer);
            var parts = new List<string>();
            string[] added = after.Keys.Where(key => !before.ContainsKey(key)).Select(key => Named(after[key])).ToArray();
            string[] removed = before.Keys.Where(key => !after.ContainsKey(key)).Select(key => Named(before[key])).ToArray();
            string[] updated = after.Keys.Where(key => before.ContainsKey(key) && before[key].Version != after[key].Version)
                .Select(key => after[key].Name + " " + before[key].Version + " to " + after[key].Version).ToArray();
            if (added.Length != 0) parts.Add("added " + string.Join(", ", added));
            if (removed.Length != 0) parts.Add("removed " + string.Join(", ", removed));
            if (updated.Length != 0) parts.Add("updated " + string.Join(", ", updated));
            return parts.Count == 0 ? "" : Capitalize(string.Join("; ", parts.ToArray())) + ".";
        }

        // Mods whose recorded time changed by more than the report threshold, in runs that both timed mods.
        private static string CostChanges(RunSummary older, RunSummary newer, double thresholdMs)
        {
            if (!older.ModMs.HasValue || !newer.ModMs.HasValue) return "";
            Dictionary<string, RunMod> before = Index(older);
            Dictionary<string, RunMod> after = Index(newer);
            var parts = new List<string>();
            foreach (string key in before.Keys.Union(after.Keys))
            {
                // A mod missing from a run or not profiled in it has no figure to compare.
                if (!before.TryGetValue(key, out RunMod a) || !after.TryGetValue(key, out RunMod b) ||
                    !a.MsPerFrame.HasValue || !b.MsPerFrame.HasValue) continue;
                double was = a.MsPerFrame.Value;
                double now = b.MsPerFrame.Value;
                if (Math.Abs(now - was) <= thresholdMs) continue;
                parts.Add(b.Name + " " + was.ToString("0.00", CultureInfo.InvariantCulture) + " to " +
                    now.ToString("0.00", CultureInfo.InvariantCulture) + " ms/frame");
            }
            return parts.Count == 0 ? "" : "Mod code: " + string.Join(", ", parts.ToArray()) + ".";
        }

        private static IEnumerable<string> Differences(RunSummary older, RunSummary newer)
        {
            if (older.Detail != newer.Detail)
            {
                RunSummary hooked = older.HookMs >= newer.HookMs ? older : newer;
                yield return "Detail differs (" + older.Detail + ", " + newer.Detail + ")" + (hooked.HookMs > 0
                    ? "; the " + hooked.Label + " frame times include about " +
                        hooked.HookMs.ToString("0.0#", CultureInfo.InvariantCulture) + " ms of profiler hooks."
                    : ".");
            }
            if (older.Resolution != newer.Resolution)
                yield return "Resolution differs (" + older.Resolution + ", " + newer.Resolution + ").";
            if (older.Quality != newer.Quality)
                yield return "Graphics quality differs (" + older.Quality + ", " + newer.Quality + ").";
            if (older.GameVersion != newer.GameVersion)
                yield return "Game version differs (" + older.GameVersion + ", " + newer.GameVersion + ").";
        }

        private static Dictionary<string, RunMod> Index(RunSummary run)
        {
            var index = new Dictionary<string, RunMod>(StringComparer.OrdinalIgnoreCase);
            foreach (RunMod mod in run.Mods) index[mod.Guid] = mod;
            return index;
        }

        private static string Named(RunMod mod) => mod.Name + (mod.Version.Length == 0 ? "" : " " + mod.Version);

        private static string Ms(double value, int decimals) =>
            value.ToString(decimals == 1 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " ms";

        private static string Signed(double value) =>
            (value >= 0 ? "+" : "") + value.ToString("0.0#", CultureInfo.InvariantCulture) + " ms";

        private static string Capitalize(string value) =>
            value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value.Substring(1);
    }
}
