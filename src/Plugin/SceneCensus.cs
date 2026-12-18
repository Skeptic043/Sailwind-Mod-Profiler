using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using SailwindModProfiler.Runtime;
using UnityEngine;

namespace SailwindModProfiler
{
    // One-shot count of active sails/cloth, rigidbodies, lights and audio sources, taken once when a capture ends.
    internal static class SceneCensus
    {
        private const int TopRootLimit = 5;

        internal static SceneCensusSnapshot Capture()
        {
            var snapshot = new SceneCensusSnapshot();
            CaptureCloth(snapshot);
            CaptureRigidbodies(snapshot);
            CaptureLights(snapshot);
            CaptureAudio(snapshot);
            return snapshot;
        }

        private static void CaptureCloth(SceneCensusSnapshot snapshot)
        {
            try
            {
                Cloth[] cloths = UnityEngine.Object.FindObjectsOfType<Cloth>();
                snapshot.TotalCloth = cloths.Length;
                int active = 0;
                for (int i = 0; i < cloths.Length; i++)
                {
                    Cloth cloth = cloths[i];
                    if (cloth != null && cloth.enabled && cloth.gameObject.activeInHierarchy) active++;
                }
                snapshot.ActiveCloth = active;
            }
            catch (Exception)
            {
                // Cloth module unavailable or scene mid-unload; leave cloth counts at zero.
            }
        }

        private static void CaptureRigidbodies(SceneCensusSnapshot snapshot)
        {
            try
            {
                Rigidbody[] bodies = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
                snapshot.TotalRigidbodies = bodies.Length;
                int awake = 0;
                var roots = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < bodies.Length; i++)
                {
                    Rigidbody body = bodies[i];
                    if (body == null) continue;
                    if (!body.IsSleeping()) awake++;
                    Transform root = body.transform.root;
                    string name = root != null && !string.IsNullOrEmpty(root.name) ? root.name : "(unnamed)";
                    roots.TryGetValue(name, out int count);
                    roots[name] = count + 1;
                }
                snapshot.AwakeRigidbodies = awake;
                snapshot.TopPhysicsRoots = roots
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(TopRootLimit)
                    .Select(pair => new SceneRootCount { Name = pair.Key, Rigidbodies = pair.Value })
                    .ToArray();
            }
            catch (Exception)
            {
                // Physics module unavailable or scene mid-unload; leave rigidbody counts at zero.
            }
        }

        private static void CaptureLights(SceneCensusSnapshot snapshot)
        {
            try
            {
                Light[] lights = UnityEngine.Object.FindObjectsOfType<Light>();
                int active = 0;
                for (int i = 0; i < lights.Length; i++)
                {
                    Light light = lights[i];
                    if (light != null && light.enabled && light.gameObject.activeInHierarchy) active++;
                }
                snapshot.ActiveLights = active;
            }
            catch (Exception)
            {
                // Leave light count at zero.
            }
        }

        private static void CaptureAudio(SceneCensusSnapshot snapshot)
        {
            try
            {
                AudioSource[] sources = UnityEngine.Object.FindObjectsOfType<AudioSource>();
                int playing = 0;
                for (int i = 0; i < sources.Length; i++)
                {
                    AudioSource source = sources[i];
                    if (source != null && source.isPlaying) playing++;
                }
                snapshot.PlayingAudio = playing;
            }
            catch (Exception)
            {
                // Audio module unavailable; leave playing audio count at zero.
            }
        }

        internal static string Json(SceneCensusSnapshot census, Func<string, string> escape)
        {
            var json = new StringBuilder(256);
            json.Append("{\"type\":\"census\",\"cloth_active\":").Append(census.ActiveCloth.ToString(CultureInfo.InvariantCulture))
                .Append(",\"cloth_total\":").Append(census.TotalCloth.ToString(CultureInfo.InvariantCulture))
                .Append(",\"rb_awake\":").Append(census.AwakeRigidbodies.ToString(CultureInfo.InvariantCulture))
                .Append(",\"rb_total\":").Append(census.TotalRigidbodies.ToString(CultureInfo.InvariantCulture))
                .Append(",\"lights\":").Append(census.ActiveLights.ToString(CultureInfo.InvariantCulture))
                .Append(",\"audio\":").Append(census.PlayingAudio.ToString(CultureInfo.InvariantCulture))
                .Append(",\"top_physics_roots\":[");
            if (census.TopPhysicsRoots != null)
            {
                for (int i = 0; i < census.TopPhysicsRoots.Length; i++)
                {
                    if (i != 0) json.Append(',');
                    json.Append("{\"name\":\"").Append(escape(census.TopPhysicsRoots[i].Name))
                        .Append("\",\"rigidbodies\":").Append(census.TopPhysicsRoots[i].Rigidbodies.ToString(CultureInfo.InvariantCulture))
                        .Append('}');
                }
            }
            return json.Append("]}").ToString();
        }
    }
}
