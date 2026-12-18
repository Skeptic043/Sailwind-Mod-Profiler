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
        internal double Seconds;
        internal long Frames;
        internal double FrameMs;
        // Zero in summaries saved before these were recorded.
        internal double MedianMs;
        internal double WorstMs;
        // The lowest and highest average frame among the run's four quarters; zero when not recorded.
        internal double QuarterLowMs;
        internal double QuarterHighMs;
        // Zero when the game phase was not recorded.
        internal double GamePhaseMs;
        // Null for runs without timing hooks.
        internal double? ModMs;
        internal double HookMs;
        internal int Collections;
        internal int Stutters;
        // Optional one-shot scene counts (-1 when not recorded, such as in pre-0.2.6 runs).
        internal int SceneClothActive = -1;
        internal int SceneClothTotal = -1;
        internal int SceneRbAwake = -1;
        internal int SceneRbTotal = -1;
        internal int SceneLights = -1;
        internal int SceneAudio = -1;
        internal List<RunMod> Mods = new List<RunMod>();

        internal bool HasSceneCensus => SceneRbTotal >= 0 || SceneClothTotal >= 0;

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
            Put("seconds", Number(Seconds));
            Put("frames", Frames.ToString(CultureInfo.InvariantCulture));
            Put("frame_ms", Number(FrameMs));
            Put("median_ms", Number(MedianMs));
            Put("worst_ms", Number(WorstMs));
            Put("quarter_low_ms", Number(QuarterLowMs));
            Put("quarter_high_ms", Number(QuarterHighMs));
            Put("game_phase_ms", Number(GamePhaseMs));
            Put("mod_ms", ModMs.HasValue ? Number(ModMs.Value) : "");
            Put("hook_ms", Number(HookMs));
            Put("gc", Collections.ToString(CultureInfo.InvariantCulture));
            Put("stutters", Stutters.ToString(CultureInfo.InvariantCulture));
            if (HasSceneCensus)
            {
                Put("scene_cloth", SceneClothActive.ToString(CultureInfo.InvariantCulture) + "/" +
                    SceneClothTotal.ToString(CultureInfo.InvariantCulture));
                Put("scene_rb", SceneRbAwake.ToString(CultureInfo.InvariantCulture) + "/" +
                    SceneRbTotal.ToString(CultureInfo.InvariantCulture));
                Put("scene_lights", SceneLights.ToString(CultureInfo.InvariantCulture));
                Put("scene_audio", SceneAudio.ToString(CultureInfo.InvariantCulture));
            }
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
                    case "seconds": run.Seconds = Real(value); break;
                    case "frames": long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Frames); break;
                    case "frame_ms": run.FrameMs = Real(value); break;
                    case "median_ms": run.MedianMs = Real(value); break;
                    case "worst_ms": run.WorstMs = Real(value); break;
                    case "quarter_low_ms": run.QuarterLowMs = Real(value); break;
                    case "quarter_high_ms": run.QuarterHighMs = Real(value); break;
                    case "game_phase_ms": run.GamePhaseMs = Real(value); break;
                    case "mod_ms": run.ModMs = value.Length == 0 ? (double?)null : Real(value); break;
                    case "hook_ms": run.HookMs = Real(value); break;
                    case "gc": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Collections); break;
                    case "stutters": int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out run.Stutters); break;
                    case "scene_cloth": ParsePair(value, out run.SceneClothActive, out run.SceneClothTotal); break;
                    case "scene_rb": ParsePair(value, out run.SceneRbAwake, out run.SceneRbTotal); break;
                    case "scene_lights":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lights)) run.SceneLights = lights;
                        break;
                    case "scene_audio":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int audio)) run.SceneAudio = audio;
                        break;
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

        private static void ParsePair(string value, out int first, out int second)
        {
            first = -1;
            second = -1;
            if (string.IsNullOrEmpty(value)) return;
            int slash = value.IndexOf('/');
            if (slash <= 0 || slash + 1 >= value.Length) return;
            if (int.TryParse(value.Substring(0, slash), NumberStyles.Integer, CultureInfo.InvariantCulture, out int a) &&
                int.TryParse(value.Substring(slash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
            {
                first = a;
                second = b;
            }
        }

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

        // Runs in a table, newest first, then what changed between each run and the one before it.
        internal static string Compare(IList<RunSummary> runs, double thresholdMs)
        {
            var text = new StringBuilder();
            if (runs.Count == 0) return "No earlier runs to compare yet. Each capture adds one." + Environment.NewLine;

            text.AppendLine(Advice);
            text.AppendLine();
            string RunRow(string when, string detail, string frame, string range, string stutters, string mods) =>
                ("  " + when.PadRight(15) + detail.PadRight(10) + frame.PadRight(8) + range.PadRight(12) +
                    stutters.PadRight(10) + mods).TrimEnd();
            Runtime.CaptureReport.Header(text, RunRow("Run", "Detail", "Frame", "Range", "Stutters", "Mods"));
            foreach (RunSummary run in runs)
                text.AppendLine(RunRow(run.Label, run.Detail, Marked(run, run.FrameMs.ToString("0.0", CultureInfo.InvariantCulture)), Range(run),
                    run.Stutters.ToString(CultureInfo.InvariantCulture), run.Mods.Count.ToString(CultureInfo.InvariantCulture)));

            if (runs.Count > 1)
            {
                text.AppendLine();
                text.AppendLine("Changes between runs");
                for (int i = 0; i + 1 < runs.Count; i++)
                {
                    RunSummary newer = runs[i];
                    RunSummary older = runs[i + 1];
                    var items = new List<string>();
                    // Timing hooks slow every frame, so frame times are only compared between runs with the same Detail.
                    if (older.Detail == newer.Detail)
                    {
                        double change = newer.FrameMs - older.FrameMs;
                        double variation = Math.Max(older.QuarterHighMs - older.QuarterLowMs,
                            newer.QuarterHighMs - newer.QuarterLowMs);
                        string span = string.Format(CultureInfo.InvariantCulture, "({0:0.0} \u2192 {1:0.0} ms)",
                            older.FrameMs, newer.FrameMs);
                        string suffix = variation > 0 && Math.Abs(change) <= variation ? ", within range" : "";
                        string summary = Math.Abs(change) < 0.05
                            ? "Frame time: unchanged " + span
                            : "Frame time: " + Signed(change) + (change < 0 ? " faster " : " slower ") + span + suffix;
                        items.Add(summary);
                    }
                    else
                    {
                        items.Add("Detail changed: " + older.Detail + " \u2192 " + newer.Detail +
                            " (frame times not compared across Detail modes)");
                    }
                    List<string> mods = ModChanges(older, newer);
                    if (mods.Count == 0) items.Add("no mod changes");
                    else items.AddRange(mods);
                    items.AddRange(CostChanges(older, newer, thresholdMs));
                    if (older.Resolution != newer.Resolution) items.Add("resolution differs");
                    if (older.GameVersion != newer.GameVersion) items.Add("game version differs");

                    string newerStamp = older.Time.Date == newer.Time.Date
                        ? newer.Time.ToString("HH:mm", CultureInfo.InvariantCulture)
                        : newer.Label;
                    text.AppendLine("  " + older.Label + " \u2192 " + newerStamp);
                    foreach (string item in items)
                        text.AppendLine("    - " + item);
                }
            }
            if (runs.Any(Hooked)) text.AppendLine(HookNote);
            text.AppendLine();
            text.AppendLine(Runtime.CaptureReport.ReadmeLine);
            return text.ToString();
        }

        internal const string Advice =
            "For the most accurate results, compare profiler runs taken in the same place doing the same activities";
        internal const string HookNote = "  * includes profiler hook overhead, so compare frame times only with runs of the same Detail";
        internal const int MostSideBySide = 4;

        // The selected runs in columns, oldest first, with the mods that differ between them.
        internal static string SideBySide(IList<RunSummary> selected, double thresholdMs)
        {
            var text = new StringBuilder();
            RunSummary[] runs = selected.OrderBy(run => run.Time).ToArray();
            if (runs.Length == 0) return "Choose runs above to show them side by side." + Environment.NewLine;
            string Row(string label, Func<RunSummary, string> cell, int width = 13) =>
                ("  " + label.PadRight(width) + string.Concat(runs.Select(run => cell(run).PadRight(14)).ToArray())).TrimEnd();
            string Figure(double value, int decimals) => value > 0
                ? value.ToString(decimals == 1 ? "0.0" : "0.00", CultureInfo.InvariantCulture) : "-";

            text.AppendLine(Advice);
            text.AppendLine();
            Runtime.CaptureReport.Header(text, Row("", run => run.Label));
            text.AppendLine(Row("Detail", run => run.Detail));
            text.AppendLine(Row("Frame ms", run => Marked(run, Figure(run.FrameMs, 1))));
            text.AppendLine(Row("Range ms", Range));
            text.AppendLine(Row("Game ms", run => Marked(run, Figure(run.GamePhaseMs, 1))));
            text.AppendLine(Row("Render ms", run => Marked(run, run.GamePhaseMs > 0 ? Figure(run.FrameMs - run.GamePhaseMs, 1) : "-")));
            text.AppendLine(Row("Stutters", run => run.Stutters.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine(Row("GC", run => run.Collections.ToString(CultureInfo.InvariantCulture)));
            text.AppendLine(Row("Mod code ms", run => run.ModMs.HasValue ? Figure(run.ModMs.Value, 2) : "-"));
            text.AppendLine(Row("Hooks ms", run => Figure(run.HookMs, 2)));
            if (runs.Any(run => run.HasSceneCensus))
            {
                text.AppendLine(Row("Cloth", run => run.SceneClothTotal >= 0
                    ? run.SceneClothActive.ToString(CultureInfo.InvariantCulture) + "/" +
                        run.SceneClothTotal.ToString(CultureInfo.InvariantCulture) : "-"));
                text.AppendLine(Row("Rigidbodies", run => run.SceneRbTotal >= 0
                    ? run.SceneRbAwake.ToString(CultureInfo.InvariantCulture) + "/" +
                        run.SceneRbTotal.ToString(CultureInfo.InvariantCulture) : "-"));
                text.AppendLine(Row("Lights/Audio", run => run.HasSceneCensus
                    ? Math.Max(0, run.SceneLights).ToString(CultureInfo.InvariantCulture) + " / " +
                        Math.Max(0, run.SceneAudio).ToString(CultureInfo.InvariantCulture) : "-"));
            }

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
            if (shown.Count != 0)
            {
                text.AppendLine();
                string NameOf(string guid) => indexes.Select(index => index.TryGetValue(guid, out RunMod mod) ? mod.Name : null)
                    .First(found => found != null);
                int nameWidth = Math.Max(20, shown.Max(guid => NameOf(guid).Length) + 2);
                Runtime.CaptureReport.Header(text, Row("Mod code ms", run => run.Label, nameWidth));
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
            }
            text.AppendLine();
            if (runs.Any(Hooked)) text.AppendLine(HookNote);
            text.AppendLine(Runtime.CaptureReport.ReadmeLine);
            return text.ToString();
        }

        private static string Marked(RunSummary run, string cell) => cell != "-" && Hooked(run) ? cell + "*" : cell;

        private static string Range(RunSummary run) => run.QuarterHighMs > 0
            ? run.QuarterLowMs.ToString("0.0", CultureInfo.InvariantCulture) + "-" +
                run.QuarterHighMs.ToString("0.0", CultureInfo.InvariantCulture)
            : "-";

        private static List<string> ModChanges(RunSummary older, RunSummary newer)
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
            return parts;
        }

        // Builds a stacked frame-breakdown bar for a saved run summary, using the same buckets as This run.
        internal static Runtime.BreakdownBar BuildBar(RunSummary run, double thresholdMs)
        {
            if (run == null || run.FrameMs <= 0)
                return new Runtime.BreakdownBar { Title = run?.Label ?? "", TotalMs = 0 };

            bool hooked = run.ModMs.HasValue;
            bool hasGamePhase = run.GamePhaseMs > 0;
            double renderMs = hasGamePhase ? Math.Max(0, run.FrameMs - run.GamePhaseMs) : 0;
            var segments = new List<Runtime.BreakdownSegment>();
            double listedModMs = 0;
            double otherModMs = 0;
            double hookMs = 0;

            if (hooked)
            {
                foreach (RunMod mod in run.Mods
                    .Where(m => m.MsPerFrame.HasValue && m.MsPerFrame.Value > thresholdMs)
                    .OrderByDescending(m => m.MsPerFrame.Value))
                {
                    double ms = mod.MsPerFrame.Value;
                    listedModMs += ms;
                    segments.Add(new Runtime.BreakdownSegment
                    {
                        Label = mod.Name,
                        Key = mod.Guid,
                        MsPerFrame = ms,
                        Kind = Runtime.BreakdownKind.Mod
                    });
                }

                otherModMs = Math.Max(0, run.ModMs.Value - listedModMs);
                if (otherModMs >= 0.0005)
                {
                    segments.Add(new Runtime.BreakdownSegment
                    {
                        Label = "Other mods",
                        Key = "__other_mods__",
                        MsPerFrame = otherModMs,
                        Kind = Runtime.BreakdownKind.OtherMods
                    });
                }

                hookMs = Math.Max(0, run.HookMs);
                if (hookMs >= 0.0005)
                {
                    segments.Add(new Runtime.BreakdownSegment
                    {
                        Label = "Profiler hooks",
                        Key = "__hooks__",
                        MsPerFrame = hookMs,
                        Kind = Runtime.BreakdownKind.Hooks
                    });
                }
            }

            double accountedModAndHooks = listedModMs + otherModMs + hookMs;
            double gameRemainderMs = hasGamePhase
                ? Math.Max(0, run.GamePhaseMs - accountedModAndHooks)
                : Math.Max(0, run.FrameMs - accountedModAndHooks);

            if (gameRemainderMs >= 0.0005 || segments.Count == 0)
            {
                segments.Add(new Runtime.BreakdownSegment
                {
                    Label = hooked ? "Game (other)" : "Game",
                    Key = "__game__",
                    MsPerFrame = gameRemainderMs,
                    Kind = Runtime.BreakdownKind.Game
                });
            }

            if (hasGamePhase && renderMs >= 0.0005)
            {
                segments.Add(new Runtime.BreakdownSegment
                {
                    Label = "Render",
                    Key = "__render__",
                    MsPerFrame = renderMs,
                    Kind = Runtime.BreakdownKind.Render
                });
            }

            double sum = segments.Sum(s => s.MsPerFrame);
            if (sum <= 0) sum = run.FrameMs;
            foreach (Runtime.BreakdownSegment seg in segments) seg.Share = seg.MsPerFrame / sum;

            return new Runtime.BreakdownBar
            {
                Title = string.Format(CultureInfo.InvariantCulture, "{0} {1}", run.Label, run.Detail),
                TotalMs = run.FrameMs,
                Segments = segments.ToArray()
            };
        }

        // Mods whose recorded time changed by more than the report threshold, in runs that both timed mods.
        private static List<string> CostChanges(RunSummary older, RunSummary newer, double thresholdMs)
        {
            var parts = new List<string>();
            if (!older.ModMs.HasValue || !newer.ModMs.HasValue) return parts;
            Dictionary<string, RunMod> before = Index(older);
            Dictionary<string, RunMod> after = Index(newer);
            foreach (string key in before.Keys.Union(after.Keys))
            {
                // A mod missing from a run or not profiled in it has no figure to compare.
                if (!before.TryGetValue(key, out RunMod a) || !after.TryGetValue(key, out RunMod b) ||
                    !a.MsPerFrame.HasValue || !b.MsPerFrame.HasValue) continue;
                double was = a.MsPerFrame.Value;
                double now = b.MsPerFrame.Value;
                if (Math.Abs(now - was) <= thresholdMs) continue;
                parts.Add(b.Name + " " + Signed(now - was, 2));
            }
            return parts;
        }

        private static bool Hooked(RunSummary run) => run.HookMs > 0 || run.ModMs.HasValue;

        private static Dictionary<string, RunMod> Index(RunSummary run)
        {
            var index = new Dictionary<string, RunMod>(StringComparer.OrdinalIgnoreCase);
            foreach (RunMod mod in run.Mods) index[mod.Guid] = mod;
            return index;
        }

        private static string Named(RunMod mod) => mod.Name + (mod.Version.Length == 0 ? "" : " " + mod.Version);

        private static string Signed(double value, int decimals = 1) => (value >= 0 ? "+" : "") +
            value.ToString(decimals == 1 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " ms";
    }
}
