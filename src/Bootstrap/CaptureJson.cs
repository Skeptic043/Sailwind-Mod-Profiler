using System.Globalization;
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
                if (metric.Calls == 0) continue;
                if (comma) json.Append(',');
                comma = true;
                json.Append("{\"name\":\"").Append(Escape(frame.MethodNames[i]))
                    .Append("\",\"calls\":").Append(metric.Calls)
                    .Append(",\"ms\":").Append(Milliseconds(metric.Ticks, frequency))
                    .Append(",\"max_ms\":").Append(Milliseconds(metric.Maximum, frequency)).Append('}');
            }
            return json.Append("]}").ToString();
        }

        internal static string Summary(FrameCapture frame, long frequency)
        {
            string json = Frame(frame, frequency);
            return "{\"type\":\"summary\"" + json.Substring("{\"type\":\"frame\"".Length);
        }

        private static string Milliseconds(long ticks, long frequency) =>
            (ticks * 1000.0 / frequency).ToString("0.######", CultureInfo.InvariantCulture);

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
