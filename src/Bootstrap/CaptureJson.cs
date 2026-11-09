using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SailwindModProfiler.Runtime
{
    internal static class CaptureJson
    {
        internal static bool HasData(FrameCapture frame)
        {
            if (frame.OwnedTicks != 0) return true;
            for (int i = 0; i < frame.Methods.Length; i++)
                if (frame.Methods[i].Calls != 0) return true;
            return false;
        }

        internal static string Frame(FrameCapture frame, long frequency)
            => Frame(frame, frequency, double.NaN, -1, -1);

        internal static string Frame(FrameCapture frame, long frequency, double frameMilliseconds,
            long monoUsedBytes, int generationZeroCollections)
        {
            var json = new StringBuilder(256);
            json.Append("{\"type\":\"frame\",\"frame\":").Append(frame.Frame)
                .Append(",\"owned_ms\":").Append(Milliseconds(frame.OwnedTicks, frequency));
            if (!double.IsNaN(frameMilliseconds))
                json.Append(",\"frame_ms\":").Append(frameMilliseconds.ToString("0.######", CultureInfo.InvariantCulture));
            if (monoUsedBytes >= 0) json.Append(",\"mono_used_bytes\":").Append(monoUsedBytes);
            if (generationZeroCollections >= 0) json.Append(",\"gc0\":").Append(generationZeroCollections);
            AppendMetrics(json, frame, frequency);
            return json.Append('}').ToString();
        }

        // Main-thread totals are frame cost. Background totals are wall time on audio and worker threads,
        // so a long-running loop reports its whole lifetime there.
        internal static string Summary(FrameCapture main, FrameCapture background, long frequency)
        {
            var json = new StringBuilder(1024);
            json.Append("{\"type\":\"summary\",\"frame\":-1,\"thread\":\"main\",\"owned_ms\":")
                .Append(Milliseconds(main.OwnedTicks, frequency));
            AppendMetrics(json, main, frequency);
            json.Append(",\"background\":{\"owned_ms\":").Append(Milliseconds(background.OwnedTicks, frequency));
            AppendMetrics(json, background, frequency);
            json.Append("},\"unhooked\":[");
            bool comma = false;
            for (int i = 0; i < main.Methods.Length; i++)
            {
                if (!main.Unhooked[i]) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"plugin\":\"").Append(Escape(main.PluginNames[main.MethodPlugins[i]]))
                    .Append("\",\"method\":\"").Append(Escape(main.MethodNames[i]))
                    .Append("\",\"calls_before_unhook\":").Append(main.Methods[i].Calls + background.Methods[i].Calls)
                    .Append('}');
            }
            return json.Append("]}").ToString();
        }

        internal static string Hotspots(FrameCapture main, FrameCapture background, long frequency, int limit = 50)
        {
            var json = new StringBuilder(512);
            json.Append("{\"type\":\"hotspots\",\"method_detail\":true,\"ranking\":\"inclusive_time\",\"thread\":\"main\",\"by_total\":[");
            AppendMethods(json, main, Rank(main, false, limit), frequency);
            json.Append("],\"by_max_call\":[");
            AppendMethods(json, main, Rank(main, true, Math.Min(limit, 25)), frequency);
            json.Append("],\"background_by_total\":[");
            AppendMethods(json, background, Rank(background, false, Math.Min(limit, 25)), frequency);
            return json.Append("]}").ToString();
        }

        private static int[] Rank(FrameCapture capture, bool byMaximum, int limit)
        {
            var measured = Enumerable.Range(0, capture.Methods.Length)
                .Where(index => capture.Methods[index].Calls > 0 && !capture.Unhooked[index]);
            return (byMaximum
                    ? measured.OrderByDescending(index => capture.Methods[index].Maximum)
                        .ThenByDescending(index => capture.Methods[index].Ticks)
                    : measured.OrderByDescending(index => capture.Methods[index].Ticks)
                        .ThenByDescending(index => capture.Methods[index].Maximum))
                .Take(limit)
                .ToArray();
        }

        private static void AppendMetrics(StringBuilder json, FrameCapture frame, long frequency)
        {
            json.Append(",\"plugins\":[");
            bool comma = false;
            for (int i = 0; i < frame.Plugins.Length; i++)
            {
                MetricSnapshot metric = frame.Plugins[i];
                if (metric.Calls == 0) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"guid\":\"").Append(Escape(frame.PluginGuids[i]))
                    .Append("\",\"name\":\"").Append(Escape(frame.PluginNames[i]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency)).Append('}');
            }
            json.Append("],\"methods\":[");
            comma = false;
            for (int i = 0; i < frame.Methods.Length; i++)
            {
                MetricSnapshot metric = frame.Methods[i];
                if (metric.Calls == 0 || frame.Unhooked[i]) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"name\":\"").Append(Escape(frame.MethodNames[i]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency)).Append('}');
            }
            json.Append(']');
        }

        private static void AppendMethods(StringBuilder json, FrameCapture frame, int[] methods, long frequency)
        {
            for (int position = 0; position < methods.Length; position++)
            {
                if (position != 0) json.Append(',');
                int index = methods[position];
                int plugin = frame.MethodPlugins[index];
                MetricSnapshot metric = frame.Methods[index];
                json.Append("{\"guid\":\"").Append(Escape(frame.PluginGuids[plugin]))
                    .Append("\",\"plugin\":\"").Append(Escape(frame.PluginNames[plugin]))
                    .Append("\",\"method\":\"").Append(Escape(frame.MethodNames[index]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"total_ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"average_us\":").Append(Microseconds(metric.Ticks, metric.Calls, frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency)).Append('}');
            }
        }

        private static string Milliseconds(long ticks, long frequency) =>
            (ticks * 1000.0 / frequency).ToString("0.######", CultureInfo.InvariantCulture);

        private static string Microseconds(long ticks, long calls, long frequency) =>
            (ticks * 1000000.0 / frequency / calls).ToString("0.######", CultureInfo.InvariantCulture);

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
