using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SailwindModProfiler.Runtime
{
    // The plain-text ranking written beside each capture.
    internal static class CaptureReport
    {
        internal static string Text(CaptureSnapshot main, CaptureSnapshot background, FrameStats frames, long frequency,
            string[] untimedPlugins = null)
        {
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

            Line("{0:0.0} s over {1} frames, {2:0.0} fps on average", seconds, frames.Frames,
                seconds > 0 ? frames.Frames / seconds : 0);
            Spread("Frame time", frames.FrameTimes);
            if (frames.GamePhase.Count > 0)
                Spread("Game phase (physics, scripts and animation to the end of LateUpdate; not OnGUI or rendering)",
                    frames.GamePhase);

            bool timed = cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0);
            if (!timed)
            {
                Line("No timing hooks, so the figures above are free of profiler overhead. {0} garbage collections.",
                    frames.Collections);
                return text.ToString();
            }

            Line("Mod code: {0:0.000} ms per frame, {1:0.0}% of frame time. {2} garbage collections.",
                Ms(frames.NetOwnedTicks()) / count, Share(frames.NetOwnedTicks(), frames.TotalTicks),
                frames.Collections);
            if (cost.Measured)
            {
                double hooks = 0;
                foreach (MetricSnapshot method in main.Methods)
                    hooks += method.Calls * cost.Timed + (method.Invocations - method.Calls) * cost.Untimed;
                Line("Profiler hooks: at least {0:0} ns per timed call and {1:0} ns per skipped call, about {2:0.000} ms " +
                    "per frame in all. Frame and game-phase times include that. Mod and method times have the hooks' " +
                    "measured share removed, including hooks on calls nested inside them.",
                    Ns(cost.Timed), Ns(cost.Untimed), Ms(hooks) / count);
            }
            else text.AppendLine("The hooks' cost could not be measured, so mod times include the profiler's own overhead.");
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

            if (untimedPlugins != null && untimedPlugins.Length != 0)
            {
                text.AppendLine("SELECTED MODS WITHOUT MAIN-THREAD TIMINGS");
                foreach (string row in untimedPlugins) Line("  {0}", row);
                text.AppendLine();
            }

            text.AppendLine("SLOWEST FRAMES (time as recorded)");
            foreach (SlowFrame frame in frames.Slowest.Take(10))
            {
                Line("  frame {0}: {1:0.00} ms, mods {2:0.00} ms{3}", frame.Frame, Ms(frame.Ticks), Ms(frame.OwnedTicks),
                    frame.Collections > 0 ? ", garbage collection" : "");
                for (int i = 0; i < frame.Plugins.Length && i < 3; i++)
                    Line("      {0,8:0.00} ms  {1}", Ms(frame.PluginTicks[i]), main.PluginNames[frame.Plugins[i]]);
                for (int i = 0; i < frame.Methods.Length && i < 3; i++)
                    Line("      {0,8:0.00} ms    {1}", Ms(frame.MethodTicks[i]), main.MethodNames[frame.Methods[i]]);
            }
            text.AppendLine();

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

        private static double Share(double part, double whole) => whole > 0 ? part * 100.0 / whole : 0;
    }
}
