using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SailwindModProfiler.Runtime
{
    internal sealed class SceneRootCount
    {
        internal string Name = "";
        internal int Rigidbodies;
    }

    // One-shot snapshot of active scene objects taken when a capture stops.
    internal sealed class SceneCensusSnapshot
    {
        internal int ActiveCloth;
        internal int TotalCloth;
        internal int AwakeRigidbodies;
        internal int TotalRigidbodies;
        internal int ActiveLights;
        internal int PlayingAudio;
        internal SceneRootCount[] TopPhysicsRoots = new SceneRootCount[0];

        internal string SummaryLine() => string.Format(CultureInfo.InvariantCulture,
            "{0}/{1} cloth \u00b7 {2}/{3} awake rigidbodies \u00b7 {4} lights \u00b7 {5} audio",
            ActiveCloth, TotalCloth, AwakeRigidbodies, TotalRigidbodies, ActiveLights, PlayingAudio);
    }

    internal enum BreakdownKind
    {
        Mod,
        OtherMods,
        Hooks,
        Game,
        Render,
        Method,
        OtherMethods
    }

    internal sealed class BreakdownSegment
    {
        internal string Label = "";
        internal string Key = "";
        internal double MsPerFrame;
        internal double Share;
        internal int PluginIndex = -1;
        internal BreakdownKind Kind;
    }

    internal sealed class BreakdownBar
    {
        internal string Title = "";
        internal double TotalMs;
        internal BreakdownSegment[] Segments = new BreakdownSegment[0];
    }

    internal sealed class TimelineView
    {
        internal TimelineBucket[] Buckets = new TimelineBucket[0];
        internal double MedianMs;
        internal double MaxPeakMs;
        internal double MaxAverageMs;
        internal long Frequency;
        internal bool Hooked;
        internal string[] PluginNames = new string[0];
    }

    // Pure-C# view models for the stacked breakdown bars and post-capture timeline strip.
    internal static class CaptureVisuals
    {
        internal static BreakdownBar BuildFrameBar(CaptureResult result, ReportOptions options)
        {
            var empty = new BreakdownBar { Title = "Frame breakdown", TotalMs = 0 };
            if (result?.Frames == null || result.Frames.Frames <= 0 || result.Frequency <= 0) return empty;

            FrameStats frames = result.Frames;
            CaptureSnapshot main = result.Main;
            double count = Math.Max(1, frames.Frames);
            double Ms(double ticks) => ticks * 1000.0 / result.Frequency;

            double frameMs = Ms(frames.TotalTicks) / count;
            if (frameMs <= 0) return empty;
            double gamePhaseMs = frames.GamePhase.Count > 0 ? Ms(frames.GamePhase.TotalTicks) / frames.GamePhase.Count : 0;
            bool hasGamePhase = gamePhaseMs > 0;
            double renderMs = hasGamePhase ? Math.Max(0, frameMs - gamePhaseMs) : 0;

            bool hooked = main != null && (main.Cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0));
            var segments = new List<BreakdownSegment>();
            double listedModMs = 0;
            double otherModMs = 0;
            double hookMs = 0;

            if (hooked)
            {
                double threshold = options?.ThresholdMs ?? 0.1;
                var listed = Enumerable.Range(0, main.Plugins.Length)
                    .Where(plugin => Ms(frames.NetPluginTicks(plugin)) / count > threshold)
                    .OrderByDescending(plugin => frames.NetPluginTicks(plugin))
                    .ToArray();
                var listedSet = new HashSet<int>(listed);

                foreach (int plugin in listed)
                {
                    double modMs = Ms(frames.NetPluginTicks(plugin)) / count;
                    listedModMs += modMs;
                    segments.Add(new BreakdownSegment
                    {
                        Label = main.PluginNames[plugin],
                        Key = main.PluginGuids[plugin],
                        MsPerFrame = modMs,
                        PluginIndex = plugin,
                        Kind = BreakdownKind.Mod
                    });
                }

                for (int plugin = 0; plugin < main.Plugins.Length; plugin++)
                {
                    if (listedSet.Contains(plugin)) continue;
                    if (result.ProfiledGuids.Count > 0 && !result.ProfiledGuids.Contains(main.PluginGuids[plugin])) continue;
                    otherModMs += Ms(frames.NetPluginTicks(plugin)) / count;
                }
                if (otherModMs >= 0.0005)
                {
                    segments.Add(new BreakdownSegment
                    {
                        Label = "Other mods",
                        Key = "__other_mods__",
                        MsPerFrame = otherModMs,
                        Kind = BreakdownKind.OtherMods
                    });
                }

                if (main.Cost.Measured)
                {
                    hookMs = CaptureReport.HookMs(result) / count;
                    if (hookMs >= 0.0005)
                    {
                        segments.Add(new BreakdownSegment
                        {
                            Label = "Profiler hooks",
                            Key = "__hooks__",
                            MsPerFrame = hookMs,
                            Kind = BreakdownKind.Hooks
                        });
                    }
                }
            }

            double accountedModAndHooks = listedModMs + otherModMs + hookMs;
            double gameRemainderMs = hasGamePhase
                ? Math.Max(0, gamePhaseMs - accountedModAndHooks)
                : Math.Max(0, frameMs - accountedModAndHooks);

            if (gameRemainderMs >= 0.0005 || segments.Count == 0)
            {
                segments.Add(new BreakdownSegment
                {
                    Label = hooked ? "Game (other)" : "Game",
                    Key = "__game__",
                    MsPerFrame = gameRemainderMs,
                    Kind = BreakdownKind.Game
                });
            }

            if (hasGamePhase && renderMs >= 0.0005)
            {
                segments.Add(new BreakdownSegment
                {
                    Label = "Render",
                    Key = "__render__",
                    MsPerFrame = renderMs,
                    Kind = BreakdownKind.Render
                });
            }

            double sum = segments.Sum(segment => segment.MsPerFrame);
            if (sum <= 0) sum = frameMs;
            foreach (BreakdownSegment segment in segments) segment.Share = segment.MsPerFrame / sum;

            return new BreakdownBar
            {
                Title = string.Format(CultureInfo.InvariantCulture, "Frame breakdown ({0:0.0} ms avg)", frameMs),
                TotalMs = frameMs,
                Segments = segments.ToArray()
            };
        }

        internal static BreakdownBar BuildModMethodBar(CaptureResult result, int pluginIndex, int maxMethods = 6)
        {
            var empty = new BreakdownBar();
            if (result?.Main == null || result.Frames == null || result.Frames.Frames <= 0 || result.Frequency <= 0)
                return empty;
            CaptureSnapshot main = result.Main;
            if (pluginIndex < 0 || pluginIndex >= main.Plugins.Length) return empty;

            double count = Math.Max(1, result.Frames.Frames);
            double Ms(double ticks) => ticks * 1000.0 / result.Frequency;

            int[] methods = Enumerable.Range(0, main.Methods.Length)
                .Where(m => main.MethodPlugins[m] == pluginIndex && main.Methods[m].Calls > 0 && main.NetTicks(m) > 0)
                .OrderByDescending(m => main.NetTicks(m))
                .ToArray();
            if (methods.Length == 0)
            {
                return new BreakdownBar
                {
                    Title = main.PluginNames[pluginIndex] + " methods (none timed)",
                    TotalMs = 0
                };
            }

            var segments = new List<BreakdownSegment>();
            double otherMs = 0;
            for (int i = 0; i < methods.Length; i++)
            {
                int m = methods[i];
                double ms = Ms(main.NetTicks(m)) / count;
                if (i < maxMethods)
                {
                    segments.Add(new BreakdownSegment
                    {
                        Label = CaptureReport.ShortMethod(main.MethodNames[m]),
                        Key = main.MethodNames[m],
                        MsPerFrame = ms,
                        PluginIndex = pluginIndex,
                        Kind = BreakdownKind.Method
                    });
                }
                else otherMs += ms;
            }
            if (otherMs >= 0.0005)
            {
                segments.Add(new BreakdownSegment
                {
                    Label = "Other methods",
                    Key = "__other_methods__",
                    MsPerFrame = otherMs,
                    PluginIndex = pluginIndex,
                    Kind = BreakdownKind.OtherMethods
                });
            }

            double total = segments.Sum(segment => segment.MsPerFrame);
            if (total > 0)
                foreach (BreakdownSegment segment in segments) segment.Share = segment.MsPerFrame / total;

            double netModMs = Ms(result.Frames.NetPluginTicks(pluginIndex)) / count;
            return new BreakdownBar
            {
                Title = string.Format(CultureInfo.InvariantCulture, "{0} methods (inclusive, {1:0.00} ms/frame net)",
                    main.PluginNames[pluginIndex], netModMs),
                TotalMs = total,
                Segments = segments.ToArray()
            };
        }

        internal static TimelineView BuildTimeline(CaptureResult result)
        {
            if (result?.Frames == null || result.Frequency <= 0)
                return new TimelineView();
            FrameStats frames = result.Frames;
            CaptureSnapshot main = result.Main;
            double Ms(long ticks) => ticks * 1000.0 / result.Frequency;
            bool hooked = main != null && (main.Cost.Measured || main.Plugins.Any(plugin => plugin.Calls > 0));
            TimelineBucket[] buckets = frames.Timeline ?? new TimelineBucket[0];
            double maxPeak = 0;
            double maxAvg = 0;
            for (int i = 0; i < buckets.Length; i++)
            {
                double peak = Ms(buckets[i].PeakTicks);
                double avg = Ms(buckets[i].AverageTicks);
                if (peak > maxPeak) maxPeak = peak;
                if (avg > maxAvg) maxAvg = avg;
            }
            return new TimelineView
            {
                Buckets = buckets,
                MedianMs = Ms(frames.MedianTicks),
                MaxPeakMs = maxPeak,
                MaxAverageMs = maxAvg,
                Frequency = result.Frequency,
                Hooked = hooked,
                PluginNames = main?.PluginNames ?? new string[0]
            };
        }
    }
}
