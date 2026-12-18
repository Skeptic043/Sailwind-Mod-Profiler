using System;
using System.Collections.Generic;
using System.Globalization;
using SailwindModProfiler.Runtime;
using UnityEngine;

namespace SailwindModProfiler
{
    // IMGUI renderer for the stacked breakdown bars, post-capture timeline strip, and mod filter pills.
    internal sealed class ResultsVisuals
    {
        private static readonly Color[] ModPalette =
        {
            new Color(0.90f, 0.58f, 0.20f, 1f), // amber
            new Color(0.84f, 0.37f, 0.34f, 1f), // coral
            new Color(0.76f, 0.68f, 0.24f, 1f), // gold
            new Color(0.45f, 0.72f, 0.36f, 1f), // olive green
            new Color(0.68f, 0.44f, 0.80f, 1f), // orchid
            new Color(0.32f, 0.68f, 0.88f, 1f), // sky
            new Color(0.82f, 0.46f, 0.62f, 1f), // rose
            new Color(0.34f, 0.74f, 0.62f, 1f), // mint
            new Color(0.56f, 0.56f, 0.88f, 1f), // periwinkle
            new Color(0.86f, 0.66f, 0.46f, 1f)  // sand
        };

        private static readonly Color GameColor = new Color(0.27f, 0.44f, 0.62f, 1f);
        private static readonly Color RenderColor = new Color(0.22f, 0.56f, 0.54f, 1f);
        private static readonly Color HooksColor = new Color(0.48f, 0.50f, 0.54f, 1f);
        private static readonly Color OtherColor = new Color(0.44f, 0.41f, 0.39f, 1f);
        private static readonly Color TrackColor = new Color(0.14f, 0.16f, 0.20f, 1f);
        private static readonly Color HoverTint = new Color(1f, 1f, 1f, 0.18f);
        private static readonly Color SelectedTint = new Color(1f, 1f, 1f, 0.28f);
        private static readonly Color NormalBarColor = new Color(0.38f, 0.48f, 0.60f, 0.92f);
        private static readonly Color ModStutterColor = new Color(0.92f, 0.60f, 0.18f, 1f);
        private static readonly Color GcStutterColor = new Color(0.88f, 0.32f, 0.48f, 1f);
        private static readonly Color GameStutterColor = new Color(0.36f, 0.72f, 0.96f, 1f);
        private static readonly Color MedianLineColor = new Color(1f, 1f, 1f, 0.30f);
        private static readonly Color SixtyFpsLineColor = new Color(0.45f, 0.85f, 0.55f, 0.35f);

        private readonly Dictionary<uint, Texture2D> textures = new Dictionary<uint, Texture2D>();
        private CaptureResult currentResult;
        private BreakdownBar frameBar;
        private BreakdownBar methodBar;
        private TimelineView timeline;
        private BreakdownBar[] compareBars = new BreakdownBar[0];
        private bool[] compareHooked = new bool[0];
        private BreakdownSegment[] compareLegend = new BreakdownSegment[0];
        private int selectedPlugin = -1;
        private bool timelinePeak = true;
        private bool timelineAutoScale = true;

        private float styledScale;
        private GUIStyle headerStyle;
        private GUIStyle legendStyle;
        private GUIStyle legendButtonStyle;
        private GUIStyle smallButtonStyle;

        internal int SelectedPlugin => selectedPlugin;

        internal void SetCapture(CaptureResult result, ReportOptions options, bool resetSelection)
        {
            currentResult = result;
            if (resetSelection) selectedPlugin = -1;
            if (result == null)
            {
                frameBar = null;
                methodBar = null;
                timeline = null;
                selectedPlugin = -1;
                return;
            }
            frameBar = CaptureVisuals.BuildFrameBar(result, options);
            timeline = CaptureVisuals.BuildTimeline(result);
            if (selectedPlugin >= 0 && (result.Main == null || selectedPlugin >= result.Main.Plugins.Length))
                selectedPlugin = -1;
            methodBar = selectedPlugin >= 0 ? CaptureVisuals.BuildModMethodBar(result, selectedPlugin) : null;
        }

        internal void ClearSelection()
        {
            selectedPlugin = -1;
            methodBar = null;
        }

        // Returns true when the selected mod filter changed so the caller can refresh filtered details text.
        internal bool Draw(float width, float scale, bool showDetails)
        {
            if (currentResult == null || frameBar == null || frameBar.Segments.Length == 0) return false;
            EnsureStyles(scale);
            int previousSelection = selectedPlugin;

            DrawBreakdownSection(frameBar, width, scale, Mathf.Round(22f * scale), true);
            if (selectedPlugin >= 0 && methodBar != null && methodBar.Segments.Length > 0)
            {
                GUILayout.Space(Mathf.Round(4f * scale));
                DrawBreakdownSection(methodBar, width, scale, Mathf.Round(17f * scale), false);
            }
            if (timeline != null && timeline.Buckets.Length > 0)
            {
                GUILayout.Space(Mathf.Round(6f * scale));
                DrawTimeline(width, scale);
            }
            if (showDetails)
            {
                DrawModFilterPills(width, scale);
            }

            if (selectedPlugin != previousSelection)
            {
                methodBar = selectedPlugin >= 0 ? CaptureVisuals.BuildModMethodBar(currentResult, selectedPlugin) : null;
                return true;
            }
            return false;
        }

        private void DrawBreakdownSection(BreakdownBar bar, float width, float scale, float barHeight, bool isFrameBar)
        {
            Event current = Event.current;
            float headerHeight = Mathf.Round(20f * scale);
            Rect headerRect = GUILayoutUtility.GetRect(width, headerHeight);
            Rect barRect = GUILayoutUtility.GetRect(width, barHeight);

            if (current.type == EventType.Repaint)
                GUI.DrawTexture(barRect, Swatch(TrackColor));

            int hoveredIndex = -1;
            float x = barRect.x;
            float remaining = barRect.width;
            for (int i = 0; i < bar.Segments.Length; i++)
            {
                BreakdownSegment seg = bar.Segments[i];
                float segWidth = i == bar.Segments.Length - 1
                    ? remaining
                    : Mathf.Min(remaining, Mathf.Max(2f, (float)(barRect.width * seg.Share)));
                if (segWidth <= 0f) continue;
                var segRect = new Rect(x, barRect.y, segWidth, barRect.height);
                x += segWidth;
                remaining = Mathf.Max(0f, remaining - segWidth);

                bool hovered = segRect.Contains(current.mousePosition);
                if (hovered) hoveredIndex = i;
                bool selected = isFrameBar && seg.Kind == BreakdownKind.Mod && seg.PluginIndex == selectedPlugin;

                if (current.type == EventType.Repaint)
                {
                    GUI.DrawTexture(segRect, Swatch(SegmentColor(seg, i)));
                    if (selected) GUI.DrawTexture(segRect, Swatch(SelectedTint));
                    else if (hovered) GUI.DrawTexture(segRect, Swatch(HoverTint));
                }
                else if (isFrameBar && seg.Kind == BreakdownKind.Mod && hovered &&
                    current.type == EventType.MouseDown && current.button == 0)
                {
                    selectedPlugin = selectedPlugin == seg.PluginIndex ? -1 : seg.PluginIndex;
                    current.Use();
                }
            }

            string headerText;
            if (hoveredIndex >= 0)
            {
                BreakdownSegment seg = bar.Segments[hoveredIndex];
                string hint = SegmentHint(seg.Kind);
                headerText = string.Format(CultureInfo.InvariantCulture, "{0}: {1} ms/frame ({2:0.0}%){3}",
                    seg.Label, FormatMs(seg.MsPerFrame), seg.Share * 100.0,
                    hint.Length > 0 ? " \u00b7 " + hint : "");
            }
            else
            {
                headerText = bar.Title;
            }

            float clearWidth = Mathf.Round(64f * scale);
            bool showClear = !isFrameBar || (isFrameBar && selectedPlugin >= 0);
            GUI.Label(new Rect(headerRect.x, headerRect.y, headerRect.width - (showClear ? clearWidth + 6f : 0f), headerRect.height),
                headerText, headerStyle);
            if (!isFrameBar && GUI.Button(new Rect(headerRect.xMax - clearWidth, headerRect.y, clearWidth, headerRect.height),
                "Clear", smallButtonStyle))
            {
                selectedPlugin = -1;
            }

            DrawLegend(bar, width, scale, isFrameBar);
        }

        private void DrawLegend(BreakdownBar bar, float width, float scale, bool isFrameBar)
        {
            float swatchSize = Mathf.Round(10f * scale);
            float rowHeight = Mathf.Round(18f * scale);
            float gap = Mathf.Round(10f * scale);
            float pad = Mathf.Round(4f * scale);

            var items = new List<LegendItem>(bar.Segments.Length);
            for (int i = 0; i < bar.Segments.Length; i++)
            {
                BreakdownSegment seg = bar.Segments[i];
                string text = string.Format(CultureInfo.InvariantCulture, "{0} {1} ms ({2:0}%)",
                    seg.Label, FormatMs(seg.MsPerFrame), seg.Share * 100.0);
                float textWidth = legendStyle.CalcSize(new GUIContent(text)).x;
                items.Add(new LegendItem
                {
                    Segment = seg,
                    Index = i,
                    Text = text,
                    Width = swatchSize + pad + textWidth + gap
                });
            }

            int rowStart = 0;
            while (rowStart < items.Count)
            {
                float used = 0f;
                int rowEnd = rowStart;
                while (rowEnd < items.Count)
                {
                    if (rowEnd > rowStart && used + items[rowEnd].Width > width) break;
                    used += items[rowEnd].Width;
                    rowEnd++;
                }

                Rect rowRect = GUILayoutUtility.GetRect(width, rowHeight);
                float cursor = rowRect.x;
                for (int i = rowStart; i < rowEnd; i++)
                {
                    LegendItem item = items[i];
                    float itemWidth = Mathf.Min(item.Width - gap * 0.5f, rowRect.xMax - cursor);
                    var itemRect = new Rect(cursor, rowRect.y, itemWidth, rowHeight);
                    var swatchRect = new Rect(cursor, rowRect.y + (rowHeight - swatchSize) * 0.5f, swatchSize, swatchSize);
                    var textRect = new Rect(swatchRect.xMax + pad, rowRect.y, Mathf.Max(0f, itemWidth - swatchSize - pad), rowHeight);

                    bool clickable = isFrameBar && item.Segment.Kind == BreakdownKind.Mod;
                    bool selected = clickable && item.Segment.PluginIndex == selectedPlugin;
                    bool hovered = clickable && itemRect.Contains(Event.current.mousePosition);

                    if (Event.current.type == EventType.Repaint)
                    {
                        if (selected) GUI.DrawTexture(itemRect, Swatch(SelectedTint));
                        else if (hovered) GUI.DrawTexture(itemRect, Swatch(HoverTint));
                        GUI.DrawTexture(swatchRect, Swatch(SegmentColor(item.Segment, item.Index)));
                    }

                    if (clickable)
                    {
                        GUI.Label(textRect, item.Text, legendButtonStyle);
                        if (hovered && Event.current.type == EventType.MouseDown && Event.current.button == 0)
                        {
                            selectedPlugin = selectedPlugin == item.Segment.PluginIndex ? -1 : item.Segment.PluginIndex;
                            Event.current.Use();
                        }
                    }
                    else
                    {
                        GUI.Label(textRect, item.Text, legendStyle);
                    }

                    cursor += item.Width;
                }
                rowStart = rowEnd;
            }
        }

        private void DrawTimeline(float width, float scale)
        {
            Event current = Event.current;
            float headerHeight = Mathf.Round(20f * scale);
            float chartHeight = Mathf.Round(48f * scale);
            float buttonWidth = Mathf.Round(76f * scale);
            float buttonGap = Mathf.Round(4f * scale);

            Rect headerRect = GUILayoutUtility.GetRect(width, headerHeight);
            Rect chartRect = GUILayoutUtility.GetRect(width, chartHeight);

            if (current.type == EventType.Repaint)
                GUI.DrawTexture(chartRect, Swatch(TrackColor));

            TimelineBucket[] buckets = timeline.Buckets;
            double maxObserved = timelinePeak ? timeline.MaxPeakMs : timeline.MaxAverageMs;
            double ceilingMs = timelineAutoScale ? Math.Max(20.0, maxObserved * 1.1) : 40.0;

            int hoveredBucket = -1;
            if (chartRect.Contains(current.mousePosition))
            {
                float rel = (current.mousePosition.x - chartRect.x) / Mathf.Max(1f, chartRect.width);
                hoveredBucket = Mathf.Clamp(Mathf.FloorToInt(rel * buckets.Length), 0, buckets.Length - 1);
            }

            if (current.type == EventType.Repaint)
            {
                float colWidth = chartRect.width / buckets.Length;
                for (int i = 0; i < buckets.Length; i++)
                {
                    TimelineBucket bucket = buckets[i];
                    double ms = (timelinePeak ? bucket.PeakTicks : bucket.AverageTicks) * 1000.0 / timeline.Frequency;
                    float frac = Mathf.Clamp01((float)(ms / ceilingMs));
                    float h = Mathf.Max(1f, frac * (chartRect.height - 2f));
                    float bx = chartRect.x + i * colWidth;
                    float bw = Mathf.Max(1f, colWidth - (colWidth > 3f ? 1f : 0f));
                    var rect = new Rect(bx, chartRect.yMax - h, bw, h);
                    Color color = BucketColor(bucket.StutterCause);
                    GUI.DrawTexture(rect, Swatch(color));
                    if (i == hoveredBucket)
                        GUI.DrawTexture(new Rect(bx, chartRect.y, Mathf.Max(1f, colWidth), chartRect.height), Swatch(HoverTint));
                }

                // Median guide line
                if (timeline.MedianMs > 0 && timeline.MedianMs < ceilingMs)
                {
                    float y = chartRect.yMax - (float)(timeline.MedianMs / ceilingMs) * chartRect.height;
                    GUI.DrawTexture(new Rect(chartRect.x, y, chartRect.width, 1f), Swatch(MedianLineColor));
                }
                // 60 fps (16.7 ms) guide line
                if (16.7 < ceilingMs)
                {
                    float y = chartRect.yMax - (float)(16.7 / ceilingMs) * chartRect.height;
                    GUI.DrawTexture(new Rect(chartRect.x, y, chartRect.width, 1f), Swatch(SixtyFpsLineColor));
                }
            }

            string headerText;
            if (hoveredBucket >= 0)
            {
                TimelineBucket b = buckets[hoveredBucket];
                double avgMs = b.AverageTicks * 1000.0 / timeline.Frequency;
                double peakMs = b.PeakTicks * 1000.0 / timeline.Frequency;
                string cause = FormatCause(b);
                headerText = string.Format(CultureInfo.InvariantCulture,
                    "Timeline {0}-{1} \u00b7 avg {2:0.0} ms \u00b7 peak {3:0.0} ms{4}",
                    CaptureReport.Clock(b.StartTicks, timeline.Frequency),
                    CaptureReport.Clock(b.EndTicks, timeline.Frequency),
                    avgMs, peakMs, cause.Length > 0 ? " \u00b7 " + cause : "");
            }
            else
            {
                headerText = string.Format(CultureInfo.InvariantCulture,
                    "Frame timeline \u00b7 median {0:0.0} ms \u00b7 peak {1:0.0} ms \u00b7 top {2:0} ms",
                    timeline.MedianMs, timeline.MaxPeakMs, ceilingMs);
            }

            float controlsWidth = buttonWidth * 2f + buttonGap + 6f;
            GUI.Label(new Rect(headerRect.x, headerRect.y, Mathf.Max(0f, headerRect.width - controlsWidth), headerRect.height),
                headerText, headerStyle);

            var modeRect = new Rect(headerRect.xMax - buttonWidth * 2f - buttonGap, headerRect.y, buttonWidth, headerRect.height);
            if (GUI.Button(modeRect, timelinePeak ? "Peak" : "Average", smallButtonStyle))
                timelinePeak = !timelinePeak;

            var scaleRect = new Rect(headerRect.xMax - buttonWidth, headerRect.y, buttonWidth, headerRect.height);
            if (GUI.Button(scaleRect, timelineAutoScale ? "Scale: Auto" : "Scale: 40ms", smallButtonStyle))
                timelineAutoScale = !timelineAutoScale;
        }

        private void DrawModFilterPills(float width, float scale)
        {
            var modSegments = new List<BreakdownSegment>();
            for (int i = 0; i < frameBar.Segments.Length; i++)
                if (frameBar.Segments[i].Kind == BreakdownKind.Mod) modSegments.Add(frameBar.Segments[i]);
            if (modSegments.Count == 0) return;

            GUILayout.Space(Mathf.Round(4f * scale));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter methods:", legendStyle, GUILayout.ExpandWidth(false));
            if (GUILayout.Toggle(selectedPlugin < 0, "All mods", smallButtonStyle, GUILayout.ExpandWidth(false)))
                selectedPlugin = -1;
            float used = Mathf.Round(170f * scale);
            for (int i = 0; i < modSegments.Count; i++)
            {
                BreakdownSegment seg = modSegments[i];
                float pillWidth = smallButtonStyle.CalcSize(new GUIContent(seg.Label)).x + Mathf.Round(12f * scale);
                if (used + pillWidth > width)
                {
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                    used = 0f;
                }
                bool active = selectedPlugin == seg.PluginIndex;
                bool wanted = GUILayout.Toggle(active, seg.Label, smallButtonStyle, GUILayout.ExpandWidth(false));
                if (wanted != active) selectedPlugin = wanted ? seg.PluginIndex : -1;
                used += pillWidth + 4f;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        internal void SetCompareRuns(List<RunSummary> runs, double thresholdMs)
        {
            if (runs == null || runs.Count == 0)
            {
                compareBars = new BreakdownBar[0];
                compareHooked = new bool[0];
                compareLegend = new BreakdownSegment[0];
                return;
            }
            compareBars = new BreakdownBar[runs.Count];
            compareHooked = new bool[runs.Count];
            var legendByKey = new Dictionary<string, BreakdownSegment>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < runs.Count; i++)
            {
                compareBars[i] = RunHistory.BuildBar(runs[i], thresholdMs);
                compareHooked[i] = runs[i].ModMs.HasValue;
                foreach (BreakdownSegment seg in compareBars[i].Segments)
                {
                    if (!legendByKey.TryGetValue(seg.Key, out BreakdownSegment existing) || seg.MsPerFrame > existing.MsPerFrame)
                        legendByKey[seg.Key] = seg;
                }
            }
            var ordered = new List<BreakdownSegment>();
            foreach (BreakdownSegment seg in legendByKey.Values)
                if (seg.Kind == BreakdownKind.Mod) ordered.Add(seg);
            ordered.Sort((a, b) => b.MsPerFrame.CompareTo(a.MsPerFrame));
            foreach (BreakdownKind kind in new[] { BreakdownKind.OtherMods, BreakdownKind.Hooks, BreakdownKind.Game, BreakdownKind.Render })
            {
                foreach (BreakdownSegment seg in legendByKey.Values)
                    if (seg.Kind == kind) ordered.Add(seg);
            }
            compareLegend = ordered.ToArray();
        }

        internal void DrawCompare(float width, float scale)
        {
            if (compareBars == null || compareBars.Length == 0) return;
            EnsureStyles(scale);

            double maxMs = 0;
            for (int i = 0; i < compareBars.Length; i++)
                if (compareBars[i].TotalMs > maxMs) maxMs = compareBars[i].TotalMs;
            if (maxMs <= 0) return;

            Event current = Event.current;
            float headerHeight = Mathf.Round(20f * scale);
            float rowHeight = Mathf.Round(18f * scale);
            float rowGap = Mathf.Round(3f * scale);
            float labelWidth = Mathf.Round(195f * scale);
            float valueWidth = Mathf.Round(66f * scale);
            float barAreaWidth = Mathf.Max(60f, width - labelWidth - valueWidth - 12f);

            Rect headerRect = GUILayoutUtility.GetRect(width, headerHeight);
            string hoveredReadout = null;

            for (int r = 0; r < compareBars.Length; r++)
            {
                BreakdownBar bar = compareBars[r];
                if (r > 0) GUILayout.Space(rowGap);
                Rect rowRect = GUILayoutUtility.GetRect(width, rowHeight);
                var labelRect = new Rect(rowRect.x, rowRect.y, labelWidth, rowHeight);
                var trackRect = new Rect(labelRect.xMax + 6f, rowRect.y + 1f, barAreaWidth, rowHeight - 2f);
                var valueRect = new Rect(trackRect.xMax + 6f, rowRect.y, valueWidth, rowHeight);

                GUI.Label(labelRect, bar.Title, legendStyle);
                string totalLabel = string.Format(CultureInfo.InvariantCulture, "{0:0.0} ms{1}",
                    bar.TotalMs, compareHooked[r] ? "*" : "");
                GUI.Label(valueRect, totalLabel, legendStyle);

                if (current.type == EventType.Repaint)
                    GUI.DrawTexture(trackRect, Swatch(TrackColor));

                float scaledWidth = Mathf.Max(2f, (float)(trackRect.width * (bar.TotalMs / maxMs)));
                float x = trackRect.x;
                float remaining = scaledWidth;
                for (int i = 0; i < bar.Segments.Length; i++)
                {
                    BreakdownSegment seg = bar.Segments[i];
                    float segWidth = i == bar.Segments.Length - 1
                        ? remaining
                        : Mathf.Min(remaining, Mathf.Max(2f, (float)(scaledWidth * seg.Share)));
                    if (segWidth <= 0f) continue;
                    var segRect = new Rect(x, trackRect.y, segWidth, trackRect.height);
                    x += segWidth;
                    remaining = Mathf.Max(0f, remaining - segWidth);

                    bool hovered = segRect.Contains(current.mousePosition);
                    if (hovered)
                    {
                        string hint = SegmentHint(seg.Kind);
                        hoveredReadout = string.Format(CultureInfo.InvariantCulture,
                            "{0} \u00b7 {1}: {2} ms/frame ({3:0.0}%){4}",
                            bar.Title, seg.Label, FormatMs(seg.MsPerFrame), seg.Share * 100.0,
                            hint.Length > 0 ? " \u00b7 " + hint : "");
                    }
                    if (current.type == EventType.Repaint)
                    {
                        GUI.DrawTexture(segRect, Swatch(SegmentColor(seg, i)));
                        if (hovered) GUI.DrawTexture(segRect, Swatch(HoverTint));
                    }
                }
            }

            string headerText = hoveredReadout ?? string.Format(CultureInfo.InvariantCulture,
                "Frame breakdown (scaled to {0:0.0} ms \u00b7 hover a slice for details)", maxMs);
            GUI.Label(headerRect, headerText, headerStyle);

            if (compareLegend.Length > 0)
            {
                GUILayout.Space(Mathf.Round(3f * scale));
                DrawCompareLegend(width, scale);
            }
        }

        private void DrawCompareLegend(float width, float scale)
        {
            float swatchSize = Mathf.Round(10f * scale);
            float rowHeight = Mathf.Round(18f * scale);
            float gap = Mathf.Round(10f * scale);
            float pad = Mathf.Round(4f * scale);

            var widths = new float[compareLegend.Length];
            for (int i = 0; i < compareLegend.Length; i++)
                widths[i] = swatchSize + pad + legendStyle.CalcSize(new GUIContent(compareLegend[i].Label)).x + gap;

            int rowStart = 0;
            while (rowStart < compareLegend.Length)
            {
                float used = 0f;
                int rowEnd = rowStart;
                while (rowEnd < compareLegend.Length)
                {
                    if (rowEnd > rowStart && used + widths[rowEnd] > width) break;
                    used += widths[rowEnd];
                    rowEnd++;
                }

                Rect rowRect = GUILayoutUtility.GetRect(width, rowHeight);
                float cursor = rowRect.x;
                for (int i = rowStart; i < rowEnd; i++)
                {
                    BreakdownSegment seg = compareLegend[i];
                    var swatchRect = new Rect(cursor, rowRect.y + (rowHeight - swatchSize) * 0.5f, swatchSize, swatchSize);
                    var textRect = new Rect(swatchRect.xMax + pad, rowRect.y,
                        Mathf.Max(0f, widths[i] - swatchSize - pad - gap * 0.5f), rowHeight);
                    if (Event.current.type == EventType.Repaint)
                        GUI.DrawTexture(swatchRect, Swatch(SegmentColor(seg, i)));
                    GUI.Label(textRect, seg.Label, legendStyle);
                    cursor += widths[i];
                }
                rowStart = rowEnd;
            }
        }

        private static string SegmentHint(BreakdownKind kind)
        {
            switch (kind)
            {
                case BreakdownKind.Game: return "physics, scripts and animation";
                case BreakdownKind.Render: return "drawing, UI and GPU/VSync wait";
                case BreakdownKind.Hooks: return "timing overhead while recording (not in normal play)";
                case BreakdownKind.OtherMods: return "mods under threshold";
                default: return "";
            }
        }

        private string FormatCause(TimelineBucket bucket)
        {
            switch (bucket.StutterCause)
            {
                case TimelineCause.Mod:
                    if (timeline.Hooked && bucket.CulpritPlugin >= 0 && bucket.CulpritPlugin < timeline.PluginNames.Length)
                        return "stutter: " + timeline.PluginNames[bucket.CulpritPlugin];
                    return "stutter";
                case TimelineCause.GarbageCollection:
                    return "stutter: garbage collection";
                case TimelineCause.GameOrRender:
                    return timeline.Hooked ? "stutter: game or rendering" : "stutter";
                default:
                    return "";
            }
        }

        private static Color BucketColor(TimelineCause cause)
        {
            switch (cause)
            {
                case TimelineCause.Mod: return ModStutterColor;
                case TimelineCause.GarbageCollection: return GcStutterColor;
                case TimelineCause.GameOrRender: return GameStutterColor;
                default: return NormalBarColor;
            }
        }

        private static Color SegmentColor(BreakdownSegment seg, int index)
        {
            switch (seg.Kind)
            {
                case BreakdownKind.Game: return GameColor;
                case BreakdownKind.Render: return RenderColor;
                case BreakdownKind.Hooks: return HooksColor;
                case BreakdownKind.OtherMods:
                case BreakdownKind.OtherMethods: return OtherColor;
                case BreakdownKind.Method: return ModPalette[index % ModPalette.Length];
                case BreakdownKind.Mod: return ModPalette[HashKey(seg.Key) % ModPalette.Length];
                default: return OtherColor;
            }
        }

        private static int HashKey(string key)
        {
            unchecked
            {
                uint hash = 2166136261u;
                string value = key ?? "";
                for (int i = 0; i < value.Length; i++)
                {
                    hash ^= char.ToLowerInvariant(value[i]);
                    hash *= 16777619u;
                }
                return (int)(hash & 0x7fffffff);
            }
        }

        private static string FormatMs(double ms) =>
            ms.ToString(ms < 0.1 ? "0.000" : ms < 10.0 ? "0.00" : "0.0", CultureInfo.InvariantCulture);

        private Texture2D Swatch(Color color)
        {
            Color32 c = color;
            uint key = ((uint)c.a << 24) | ((uint)c.r << 16) | ((uint)c.g << 8) | c.b;
            if (!textures.TryGetValue(key, out Texture2D tex) || tex == null)
            {
                tex = new Texture2D(1, 1);
                tex.SetPixel(0, 0, color);
                tex.Apply();
                textures[key] = tex;
            }
            return tex;
        }

        private void EnsureStyles(float scale)
        {
            if (headerStyle != null && Mathf.Abs(styledScale - scale) < 0.01f) return;
            styledScale = scale;
            int headerSize = Mathf.Max(10, Mathf.RoundToInt(13f * scale));
            int legendSize = Mathf.Max(10, Mathf.RoundToInt(12f * scale));
            headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = headerSize,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft,
                margin = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(0, 0, 0, 0)
            };
            headerStyle.normal.textColor = new Color(0.95f, 0.95f, 0.95f);

            legendStyle = new GUIStyle(headerStyle) { fontSize = legendSize };
            legendStyle.normal.textColor = new Color(0.86f, 0.88f, 0.90f);

            legendButtonStyle = new GUIStyle(legendStyle);
            legendButtonStyle.normal.textColor = new Color(0.96f, 0.96f, 0.98f);

            smallButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = legendSize,
                padding = new RectOffset(6, 6, 1, 1),
                margin = new RectOffset(2, 2, 0, 0)
            };
        }

        private struct LegendItem
        {
            internal BreakdownSegment Segment;
            internal int Index;
            internal string Text;
            internal float Width;
        }
    }
}
