#if EH_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class FrameCostProbe
    {
        private const string Tag = "EH_FRAMECOST ";

        private static readonly string[][] Timed =
        {
            new[] { "Verse.Map", "MapUpdate" },
            new[] { "Verse.MapDrawer", "MapMeshDrawerUpdate_First" },
            new[] { "Verse.MapDrawer", "DrawMapMesh" },
            new[] { "Verse.Section", "RegenerateDirtyLayers" },
            new[] { "Verse.Section", "RegenerateAllLayers" },
            new[] { "Verse.DynamicDrawManager", "DrawDynamicThings" },
            new[] { "Verse.TickManager", "DoSingleTick" },
            new[] { "EndlessHorizon.Patch_DrawClippers", "DrawExternallyLevel" },
            new[] { "EndlessHorizon.MapCover", "Apply" },
            new[] { "EndlessHorizon.MapCover", "Trimmed" },
            new[] { "EndlessHorizon.MapCover", "CoveredSections" },
            new[] { "Verse.SectionLayer_Terrain", "Regenerate" },
            new[] { "Verse.SectionLayer_Things", "Regenerate" },
            new[] { "Verse.SectionLayer_LightingOverlay", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowV2", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowLighting", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowSnow", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowShadows", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowEdgeShadows", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABBelowWatergen", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABMountainCap", "Regenerate" },
            new[] { "AsAboveSoBelow.SectionLayer_ABRockRootFill", "Regenerate" },
            new[] { "EndlessHorizon.Compat_AsAboveSoBelow", "Trim" },
            new[] { "EndlessHorizon.Compat_AsAboveSoBelow", "MarkPending" },
            new[] { "UnityEngine.Mesh", "GetVertices" },
            new[] { "UnityEngine.Mesh", "GetIndices" },
            new[] { "UnityEngine.Mesh", "SetTriangles" },
            new[] { "UnityEngine.Mesh", "GetIndexCount" },
            new[] { "EndlessHorizon.Compat_AsAboveSoBelow", "BelowLightingPrefix" },
            new[] { "EndlessHorizon.Compat_AsAboveSoBelow", "Changed" },
            new[] { "EndlessHorizon.Patch_MapMeshDirty", "Postfix" },
            new[] { "AsAboveSoBelow.ABBelowDynamicDraw", "*" },
            new[] { "AsAboveSoBelow.ABBelowRenderCache", "*" },
            new[] { "AsAboveSoBelow.ABFleckMirror", "*" },
            new[] { "AsAboveSoBelow.Patch_MapDrawer_ABMirrorDirtyUp", "*" },
            new[] { "AsAboveSoBelow.ABBandCurtain", "Draw" },
            new[] { "QuietWonders.Patch_MapUpdate", "Postfix" },
            new[] { "QuietWonders.Patch_MapPostTick", "Postfix" },
        };

        private sealed class Cost
        {
            internal string Name;
            internal int Index;
            internal long Total, Max, Frame;
            internal int Calls, Depth;
        }

        private sealed class Spike
        {
            internal double Ms;
            internal int Frame;
            internal string What;
        }

        private static readonly Dictionary<MethodBase, Cost> costs = new Dictionary<MethodBase, Cost>();
        private static readonly List<Cost> ordered = new List<Cost>();
        private static readonly List<double> frames = new List<double>();
        private static readonly List<Spike> worst = new List<Spike>();
        private static Harmony harmony;
        private static bool counting;
        private static int startFrame, lastFrame, startTick;
        private static float startTime;
        private static int gcAtFrame, gcCount;
        private static double pauseAtFrame, pauseMs;

        private static double PauseMs()
        {
            try { return GC.GetTotalPauseDuration().TotalMilliseconds; }
            catch (Exception ex)
            {
                Log.ErrorOnce(HorizonLog.Prefix + Tag + "garbage collection pauses cannot be read; they show as 0. " + ex, 0x45484643);
                return 0;
            }
        }

        private static string N(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

        private static void Patch()
        {
            if (harmony != null) return;
            var made = new Harmony("jongsh.endlesshorizon.dev.framecost");
            var before = new HarmonyMethod(typeof(FrameCostProbe), nameof(Before)) { priority = Priority.First };
            var after = new HarmonyMethod(typeof(FrameCostProbe), nameof(After)) { priority = Priority.Last };
            foreach (string[] t in Timed)
            {
                Type type = AccessTools.TypeByName(t[0]);
                if (type == null) continue;
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
                {
                    if (t[1] != "*" && m.Name != t[1]) continue;
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.GetMethodBody() == null || m.Name.StartsWith("<", StringComparison.Ordinal)) continue;
                    if (costs.ContainsKey(m)) continue;
                    try
                    {
                        made.Patch(m, prefix: before, postfix: after);
                        var c = new Cost { Name = type.Name + "." + m.Name, Index = ordered.Count };
                        costs[m] = c;
                        ordered.Add(c);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"{HorizonLog.Prefix}{Tag}{type.Name}.{m.Name} cannot be timed. {ex}");
                    }
                }
            }
            MethodInfo frame = AccessTools.Method("Verse.Root_Play:Update") ?? AccessTools.Method("Verse.Root:Update");
            made.Patch(frame, prefix: new HarmonyMethod(typeof(FrameCostProbe), nameof(FrameStart)));
            harmony = made;
        }

        private static void Before(MethodBase __originalMethod, out long __state)
        {
            __state = 0L;
            if (!counting || !costs.TryGetValue(__originalMethod, out Cost c)) return;
            if (c.Depth++ == 0) __state = Stopwatch.GetTimestamp();
        }

        private static void After(MethodBase __originalMethod, long __state)
        {
            if (!costs.TryGetValue(__originalMethod, out Cost c)) return;
            if (c.Depth > 0) c.Depth--;
            if (__state == 0L || !counting) return;
            long took = Stopwatch.GetTimestamp() - __state;
            c.Total += took;
            c.Frame += took;
            c.Calls++;
            if (took > c.Max) c.Max = took;
        }

        private static void FrameStart()
        {
            if (!counting) return;
            int now = Time.frameCount;
            if (now == lastFrame) return;
            int gc = GC.CollectionCount(0);
            double pause = PauseMs();
            int gcs = gc - gcAtFrame;
            double paused = pause - pauseAtFrame;
            gcAtFrame = gc;
            pauseAtFrame = pause;
            if (lastFrame > startFrame)
            {
                double ms = Time.unscaledDeltaTime * 1000.0;
                frames.Add(ms);
                gcCount += gcs;
                pauseMs += paused;
                if (worst.Count < 6 || ms > worst[worst.Count - 1].Ms)
                {
                    double tick = 1000.0 / Stopwatch.Frequency;
                    string what = (gcs > 0 ? $"GCx{gcs} pause={N(paused)} " : "") + string.Join(" ", ordered.Where(c => c.Frame * tick >= 0.05)
                        .OrderByDescending(c => c.Frame).Take(8).Select(c => c.Name + "=" + N(c.Frame * tick)));
                    worst.Add(new Spike { Ms = ms, Frame = lastFrame, What = what });
                    worst.Sort((a, b) => b.Ms.CompareTo(a.Ms));
                    if (worst.Count > 6) worst.RemoveAt(worst.Count - 1);
                }
            }
            foreach (Cost c in ordered) c.Frame = 0;
            lastFrame = now;
        }

        [DebugAction("Endless Horizon", "Frame cost: mark", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Mark()
        {
            try
            {
                Patch();
                if (counting) Report();
                foreach (Cost c in ordered)
                {
                    c.Total = c.Max = c.Frame = 0;
                    c.Calls = 0;
                }
                frames.Clear();
                worst.Clear();
                startFrame = lastFrame = Time.frameCount;
                startTick = Find.TickManager.TicksGame;
                startTime = Time.realtimeSinceStartup;
                gcAtFrame = GC.CollectionCount(0);
                pauseAtFrame = PauseMs();
                gcCount = 0;
                pauseMs = 0;
                counting = true;
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "mark failed. " + ex);
            }
        }

        private static void Report()
        {
            int n = Math.Max(1, frames.Count), ticks = Find.TickManager.TicksGame - startTick;
            float seconds = Time.realtimeSinceStartup - startTime;
            double tick = 1000.0 / Stopwatch.Frequency;
            List<double> sorted = frames.OrderBy(v => v).ToList();
            double P(double q) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
            var b = new StringBuilder();
            b.Append($"{HorizonLog.Prefix}{Tag}frames={frames.Count} seconds={N(seconds)} ticks={ticks} avgMs={N(frames.Count == 0 ? 0 : frames.Average())} ")
             .Append($"p50={N(P(0.5))} p95={N(P(0.95))} p99={N(P(0.99))} worstMs={N(sorted.Count == 0 ? 0 : sorted[sorted.Count - 1])} ")
             .Append($"over16={frames.Count(v => v > 16.7)} over33={frames.Count(v => v > 33.3)} over50={frames.Count(v => v > 50)} gc={gcCount} gcPauseMs={N(pauseMs)} hideRing={HorizonDebug.HideRing} |");
            foreach (Cost c in ordered.Where(c => c.Calls > 0).OrderByDescending(c => c.Total))
                b.Append($" {c.Name}:{c.Calls}/{N(c.Total * tick / n)}/{N(c.Max * tick)}");
            b.Append(" || worst:");
            foreach (Spike s in worst) b.Append($" [{N(s.Ms)}ms f{s.Frame}: {s.What}]");
            Log.Message(b.ToString());
            counting = false;
        }
    }
}
#endif
