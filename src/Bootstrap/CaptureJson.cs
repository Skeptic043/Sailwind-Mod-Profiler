using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SailwindModProfiler.Runtime
{
    internal static class CaptureJson
    {
        // Main-thread totals are frame cost. Background totals are wall time on audio and worker threads,
        // so a long-running loop reports its whole lifetime there.
        internal static string Summary(CaptureSnapshot main, CaptureSnapshot background, FrameStats frames,
            long frequency)
        {
            var json = new StringBuilder(1024);
            json.Append("{\"type\":\"summary\",\"thread\":\"main\",\"owned_ms\":")
                .Append(Milliseconds(main.OwnedTicks, frequency))
                .Append(",\"frames\":").Append(frames.Frames)
                .Append(",\"frame_ms\":{\"total\":").Append(Milliseconds(frames.TotalTicks, frequency))
                .Append(",\"average\":").Append(Milliseconds(frames.TotalTicks, frequency, Math.Max(1, frames.Frames)))
                .Append(",\"p50\":").Append(Milliseconds(frames.Percentile(0.5), frequency))
                .Append(",\"p95\":").Append(Milliseconds(frames.Percentile(0.95), frequency))
                .Append(",\"p99\":").Append(Milliseconds(frames.Percentile(0.99), frequency))
                .Append(",\"max\":").Append(Milliseconds(frames.MaximumTicks, frequency))
                .Append("}");
            AppendDurations(json, "game_phase_ms", frames.GamePhase, frequency);
            json.Append(",\"owned_in_frames_ms\":").Append(Milliseconds(frames.OwnedTicks, frequency))
                .Append(",\"net_owned_ms_per_frame\":").Append(Milliseconds(frames.NetOwnedTicks(), frequency,
                    Math.Max(1, frames.Frames)))
                .Append(",\"gc0\":").Append(frames.Collections);
            if (main.Cost.Measured)
                json.Append(",\"hook_cost_ns\":{\"inner\":").Append(Number(main.Cost.Inner * 1e9 / frequency))
                    .Append(",\"timed\":").Append(Number(main.Cost.Timed * 1e9 / frequency))
                    .Append(",\"untimed\":").Append(Number(main.Cost.Untimed * 1e9 / frequency)).Append('}');
            AppendMetrics(json, main, frequency, frames);
            json.Append(",\"background\":{\"owned_ms\":").Append(Milliseconds(background.OwnedTicks, frequency));
            AppendMetrics(json, background, frequency, null);
            return json.Append("},\"scope_totals\":\"Plain times are observed. estimated_ms adds calls the sampler " +
                "skipped. net_* fields add those and remove the timing hooks' measured share.\"}").ToString();
        }

        private static void AppendDurations(StringBuilder json, string name, Durations durations, long frequency)
        {
            if (durations == null || durations.Count == 0) return;
            json.Append(",\"").Append(name).Append("\":{\"frames\":").Append(durations.Count)
                .Append(",\"average\":").Append(Milliseconds(durations.TotalTicks, frequency, durations.Count))
                .Append(",\"p50\":").Append(Milliseconds(durations.Percentile(0.5), frequency))
                .Append(",\"p95\":").Append(Milliseconds(durations.Percentile(0.95), frequency))
                .Append(",\"p99\":").Append(Milliseconds(durations.Percentile(0.99), frequency))
                .Append(",\"max\":").Append(Milliseconds(durations.MaximumTicks, frequency)).Append('}');
        }

        internal static string Hotspots(CaptureSnapshot main, CaptureSnapshot background, long frequency, int limit = 50)
        {
            var json = new StringBuilder(512);
            json.Append("{\"type\":\"hotspots\",\"ranking\":\"inclusive_time\",\"thread\":\"main\",\"by_total\":[");
            AppendMethods(json, main, Rank(main, false, limit), frequency);
            json.Append("],\"by_max_call\":[");
            AppendMethods(json, main, Rank(main, true, Math.Min(limit, 25)), frequency);
            json.Append("],\"background_by_total\":[");
            AppendMethods(json, background, Rank(background, false, Math.Min(limit, 25)), frequency);
            return json.Append("]}").ToString();
        }

        // Every stutter of the capture in the order it happened, each with the measured mod work inside it.
        internal static string SlowFrames(CaptureSnapshot main, FrameStats frames, long frequency)
        {
            var json = new StringBuilder(1024);
            json.Append("{\"type\":\"stutters\",\"median_frame_ms\":").Append(Milliseconds(frames.MedianTicks, frequency))
                .Append(",\"multiplier\":").Append(Number(frames.StutterMultiplier))
                .Append(",\"threshold_ms\":").Append(Milliseconds(frames.StutterThresholdTicks, frequency))
                .Append(",\"unrecorded\":").Append(frames.UnrecordedStutters)
                .Append(",\"frames\":[");
            for (int i = 0; i < frames.Stutters.Length; i++)
            {
                SlowFrame frame = frames.Stutters[i];
                if (i != 0) json.Append(',');
                json.Append("{\"frame\":").Append(frame.Frame)
                    .Append(",\"at_s\":").Append(Number(frame.StartTicks / (double)frequency))
                    .Append(",\"frame_ms\":").Append(Milliseconds(frame.Ticks, frequency))
                    .Append(",\"game_phase_ms\":").Append(Milliseconds(frame.GamePhaseTicks, frequency))
                    .Append(",\"owned_ms\":").Append(Milliseconds(frame.OwnedTicks, frequency))
                    .Append(",\"gc0\":").Append(frame.Collections)
                    .Append(",\"plugins\":[");
                for (int plugin = 0; plugin < frame.Plugins.Length; plugin++)
                {
                    if (plugin != 0) json.Append(',');
                    json.Append("{\"name\":\"").Append(Escape(main.PluginNames[frame.Plugins[plugin]]))
                        .Append("\",\"ms\":").Append(Milliseconds(frame.PluginTicks[plugin], frequency)).Append('}');
                }
                json.Append("],\"methods\":[");
                for (int method = 0; method < frame.Methods.Length; method++)
                {
                    if (method != 0) json.Append(',');
                    json.Append("{\"name\":\"").Append(Escape(main.MethodNames[frame.Methods[method]]))
                        .Append("\",\"ms\":").Append(Milliseconds(frame.MethodTicks[method], frequency)).Append('}');
                }
                json.Append("]}");
            }
            return json.Append("]}").ToString();
        }

        internal static int[] Rank(CaptureSnapshot capture, bool byMaximum, int limit)
        {
            var measured = Enumerable.Range(0, capture.Methods.Length)
                .Where(index => capture.Methods[index].Calls > 0);
            return (byMaximum
                    ? measured.OrderByDescending(index => capture.Methods[index].Maximum)
                        .ThenByDescending(index => capture.Methods[index].Ticks)
                    : measured.OrderByDescending(index => capture.NetTicks(index))
                        .ThenByDescending(index => capture.Methods[index].Maximum))
                .Take(limit)
                .ToArray();
        }

        private static void AppendMetrics(StringBuilder json, CaptureSnapshot capture, long frequency, FrameStats frames)
        {
            json.Append(",\"plugins\":[");
            bool comma = false;
            for (int i = 0; i < capture.Plugins.Length; i++)
            {
                MetricSnapshot metric = capture.Plugins[i];
                int sampledMethods = capture.SampledMethodsByPlugin[i];
                if (metric.Calls == 0 && sampledMethods == 0) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"guid\":\"").Append(Escape(capture.PluginGuids[i]))
                    .Append("\",\"name\":\"").Append(Escape(capture.PluginNames[i]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency))
                    .Append(",\"sampled_methods\":").Append(sampledMethods);
                if (frames != null && i < frames.PluginTicks.Length)
                    json.Append(",\"in_frames_ms\":").Append(Milliseconds(frames.PluginTicks[i], frequency))
                        .Append(",\"ms_per_frame\":").Append(Milliseconds(frames.PluginTicks[i], frequency,
                            Math.Max(1, frames.Frames)))
                        .Append(",\"net_ms_per_frame\":").Append(Milliseconds(frames.NetPluginTicks(i),
                            frequency, Math.Max(1, frames.Frames)))
                        .Append(",\"calls_per_frame\":").Append(Number(frames.PluginInvocations[i] /
                            (double)Math.Max(1, frames.Frames)))
                        .Append(",\"worst_timed_frame_ms\":").Append(Milliseconds(frames.PluginWorstTicks[i], frequency))
                        .Append(",\"active_frames\":").Append(frames.PluginFrames[i]);
                json.Append('}');
            }
            json.Append("],\"methods\":[");
            comma = false;
            for (int i = 0; i < capture.Methods.Length; i++)
            {
                MetricSnapshot metric = capture.Methods[i];
                if (metric.Invocations == 0) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"name\":\"").Append(Escape(capture.MethodNames[i]))
                    .Append("\",\"guid\":\"").Append(Escape(capture.PluginGuids[capture.MethodPlugins[i]]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"net_ms\":").Append(Milliseconds(capture.NetTicks(i), frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency));
                AppendSampling(json, metric, frequency);
                json.Append('}');
            }
            json.Append(']');
        }

        private static void AppendMethods(StringBuilder json, CaptureSnapshot capture, int[] methods, long frequency)
        {
            for (int position = 0; position < methods.Length; position++)
            {
                if (position != 0) json.Append(',');
                int index = methods[position];
                int plugin = capture.MethodPlugins[index];
                MetricSnapshot metric = capture.Methods[index];
                json.Append("{\"guid\":\"").Append(Escape(capture.PluginGuids[plugin]))
                    .Append("\",\"plugin\":\"").Append(Escape(capture.PluginNames[plugin]))
                    .Append("\",\"method\":\"").Append(Escape(capture.MethodNames[index]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"total_ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"average_us\":").Append(Milliseconds(metric.Ticks * 1000, frequency, metric.Calls))
                    .Append(",\"net_ms\":").Append(Milliseconds(capture.NetTicks(index), frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency));
                AppendSampling(json, metric, frequency);
                json.Append('}');
            }
        }

        internal const int MinimumSamples = 32;

        private static void AppendSampling(StringBuilder json, MetricSnapshot metric, long frequency)
        {
            json.Append(",\"invocations\":").Append(metric.Invocations);
            if (metric.SampledInvocations == 0) return;
            json.Append(",\"sampled_invocations\":").Append(metric.SampledInvocations)
                .Append(",\"timed_samples\":").Append(metric.Samples)
                .Append(",\"estimated_ms\":").Append(metric.Samples == 0 ? "null" :
                    Milliseconds(metric.EstimatedTicks, frequency))
                .Append(",\"low_sample_count\":").Append(metric.Samples < MinimumSamples ? "true" : "false");
        }

        private static string Milliseconds(double ticks, long frequency, long divisor = 1) =>
            Number(ticks * 1000.0 / frequency / divisor);

        private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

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
