using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_RealisticRainOutside
    {
        internal static bool Reflections { get; private set; }

        internal static bool ReflectionFeet { get; private set; }

        internal static string ReflectionDetail { get; private set; } = "not set up";

        private const int FeetReach = 8;

        private const float FeetEvery = 10f;

        private static Func<Texture> thingsTexOf;
        private static Func<bool> reflectionsOn;
        private static int settingsSeen;

        private static string EnableReflections(string modRoot)
        {
            Reflections = ReflectionFeet = false;
            Assembly rr = layerType.Assembly;
            Type capture = rr.GetType("RealisticRain.ReflectionCapture"), mod = rr.GetType("RealisticRain.RealisticRainMod");
            if (capture == null || mod == null) return ReflectionDetail = "its reflection types not found";
            FieldInfo tex = AccessTools.Field(capture, "tex"), settings = AccessTools.Field(mod, "Settings");
            if (tex == null || !tex.IsStatic || tex.FieldType != typeof(RenderTexture)) return ReflectionDetail = "ReflectionCapture.tex changed";
            FieldInfo puddles = settings == null ? null : AccessTools.Field(settings.FieldType, "puddles");
            FieldInfo reflections = settings == null ? null : AccessTools.Field(settings.FieldType, "reflections");
            if (settings == null || !settings.IsStatic || puddles?.FieldType != typeof(bool) || reflections?.FieldType != typeof(bool))
                return ReflectionDetail = "its reflection setting not found";
            string bad = RealisticRainRules.ReflectionProblem(ShaderText(modRoot, "RR_Puddle.frag.glsl"));
            if (bad != null) return ReflectionDetail = bad;
            thingsTexOf = Expression.Lambda<Func<Texture>>(Expression.Convert(Expression.Field(null, tex), typeof(Texture))).Compile();
            Expression s = Expression.Field(null, settings);
            reflectionsOn = Expression.Lambda<Func<bool>>(Expression.Condition(Expression.Equal(s, Expression.Constant(null, settings.FieldType)),
                Expression.Constant(false), Expression.AndAlso(Expression.Field(s, puddles), Expression.Field(s, reflections)))).Compile();
            Reflections = true;
            string feet = RealisticRainRules.BaseProblem(AccessTools.DeclaredMethod(capture, "UpdateBases", new[] { typeof(Map) }),
                AccessTools.DeclaredMethod(capture, "StampTall"));
            ReflectionFeet = feet == null;
            ReflectionDetail = ReflectionFeet ? "on (tree feet north and east)" : "on, without the outside's tree feet (" + feet + ")";
            return null;
        }

        private static Texture ThingsPicture()
        {
            if (!Reflections) return Empty();
            Texture t = thingsTexOf();
            return t != null ? t : Empty();
        }

        private static bool FeetCell(RainGrid g, int x, int z, float outside, float distance) =>
            x >= 0 && z >= 0 && outside == 1f && distance <= g.End + FeetReach;

        internal sealed partial class RainMap
        {
            internal Texture BoundThings;
            internal bool ThingsBound, ReflectionFailed;
            internal Texture2D Feet;
            internal Color32[] FeetPx, FeetNext;
            internal RainGrid FeetGrid;
            internal bool FeetShown;
            internal int FeetCell = -1, FeetCheck, FeetSettings = -1;
            internal float FeetDue;
            internal int FeetScans, FeetUploads, FeetTrees, FeetTreesNext;
            internal double FeetMs, FeetRunMs, FeetFrameMs, FeetUploadMs;
            internal string FeetState = "not yet";

            internal void FreeFeet()
            {
                if (Feet != null) UnityEngine.Object.Destroy(Feet);
                Feet = null;
                FeetPx = FeetNext = null;
                FeetGrid = null;
                FeetShown = false;
                FeetCell = -1;
            }
        }

        private static Texture2D FeetFor(RainMap st, int q) =>
            q == RealisticRainRules.NorthEast && st.FeetShown && st.Feet != null ? st.Feet : st.Black;

        private static void BindFeet(RainMap st)
        {
            Material m = st.Mats[RealisticRainRules.NorthEast];
            if (m == null || st.Bound != 1 || st.Black == null) return;
            m.SetTexture(baseTexId, FeetFor(st, RealisticRainRules.NorthEast));
        }

        private static void ReflectionsBeforeDraw(Map map, CellRect view, RainGrid g, RainMap st)
        {
            try { ReflectionBeforeDraw(map, view, g, st); }
            catch (Exception ex)
            {
                st.ReflectionFailed = true;
                st.FeetShown = false;
                st.FeetCell = -1;
                st.FeetState = "failed";
                for (int q = 0; q < 4; q++)
                {
                    if (st.Mats[q] == null) continue;
                    st.Mats[q].SetTexture(thingsTexId, Empty());
                    st.Mats[q].SetVector(reflId, Vector4.zero);
                }
                BindFeet(st);
                HorizonInfo.Report(Owner, "reflections outside", "off: drawing failed (see the log)");
                Log.Error(IntegrationLog.Prefix + "Realistic Rain's puddle reflections outside failed and are off for this map. " + ex);
            }
        }

        private static void ReflectionBeforeDraw(Map map, CellRect view, RainGrid g, RainMap st)
        {
            Texture things = thingsTexOf();
            if (!st.ThingsBound || !ReferenceEquals(things, st.BoundThings))
            {
                Texture bind = things != null ? things : Empty();
                for (int q = 0; q < 4; q++)
                    if (st.Mats[q] != null) st.Mats[q].SetTexture(thingsTexId, bind);
                st.BoundThings = things;
                st.ThingsBound = true;
            }
            if (!ReflectionFeet) return;
            if (st.FeetCell < 0 && st.FeetGrid == g && st.FeetSettings == settingsSeen && Time.frameCount < st.FeetCheck) return;
            st.FeetCheck = Time.frameCount + 30;
            if (st.FeetSettings != settingsSeen)
            {
                st.FeetSettings = settingsSeen;
                st.FeetDue = 0f;
            }
            string not = !reflectionsOn() ? "its reflections are off" : !HorizonInfo.ThingsShown(map) ? "no things shown outside"
                : g.FeetCells == null || g.FeetCells.Length == 0 ? "no cells" : null;
            if (not != null)
            {
                st.FeetState = not;
                st.FeetCell = -1;
                st.FeetDue = 0f;
                if (st.FeetShown)
                {
                    st.FeetShown = false;
                    BindFeet(st);
                }
                return;
            }
            if (st.FeetGrid != g)
            {
                st.FeetGrid = g;
                st.FeetCell = -1;
                st.FeetDue = 0f;
                if (st.Feet != null && (st.Feet.width != g.East || st.Feet.height != g.North) && st.FeetShown)
                {
                    st.FeetShown = false;
                    BindFeet(st);
                }
            }
            if (st.FeetCell < 0)
            {
                bool due = st.FeetDue == 0f || !Find.TickManager.Paused && Time.realtimeSinceStartup >= st.FeetDue;
                if (!due || !NorthEastSeen(g, view)) return;
                int n = g.East * g.North;
                if (st.FeetNext == null || st.FeetNext.Length != n) st.FeetNext = new Color32[n];
                else Array.Clear(st.FeetNext, 0, n);
                st.FeetCell = 0;
                st.FeetTreesNext = 0;
                st.FeetRunMs = 0;
                st.FeetState = "stamping";
            }
            StampFeet(map, st, g);
        }

        private static bool NorthEastSeen(RainGrid g, CellRect view)
        {
            if (view.Width <= 0 || view.Height <= 0) return true;
            CellRect r = view.ExpandedBy(2);
            foreach (CellRect strip in g.Strips)
                if (strip.minX >= 0 && strip.minZ >= 0 && strip.Overlaps(r)) return true;
            return false;
        }

        private static void StampFeet(Map map, RainMap st, RainGrid g)
        {
            long started = Stopwatch.GetTimestamp();
            int[] cells = g.FeetCells;
            int i = st.FeetCell;
            if (i < cells.Length)
            {
                for (; i < cells.Length; i++)
                {
                    int cell = cells[i], x = cell % g.GW - g.West, z = cell / g.GW - g.South;
                    Plant plant = HorizonWorld.PlantAt(map, new IntVec3(x, 0, z));
                    if (plant != null && plant.Spawned && Stamp(st.FeetNext, g, plant, x, z)) st.FeetTreesNext++;
                    if ((i & 31) == 31 && Stopwatch.GetTimestamp() - started >= SnowBudget)
                    {
                        i++;
                        break;
                    }
                }
                st.FeetCell = i;
                FeetSpent(st, started);
                return;
            }
            bool same = st.Feet != null && st.FeetShown && st.FeetPx != null && st.FeetPx.Length == st.FeetNext.Length
                && MemoryMarshal.AsBytes(st.FeetPx.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(st.FeetNext.AsSpan()));
            if (!same)
            {
                (st.FeetPx, st.FeetNext) = (st.FeetNext, st.FeetPx ?? new Color32[st.FeetNext.Length]);
                if (st.Feet == null || st.Feet.width != g.East || st.Feet.height != g.North)
                {
                    if (st.Feet != null) UnityEngine.Object.Destroy(st.Feet);
                    st.Feet = NewTexture(g.East, g.North, "EndlessHorizon_RealisticRain_TreeFeet", FilterMode.Point);
                }
                long before = Stopwatch.GetTimestamp();
                Upload(st.Feet, st.FeetPx, ref st.FeetUploads);
                st.FeetUploadMs = Math.Max(st.FeetUploadMs, (Stopwatch.GetTimestamp() - before) * 1000.0 / Stopwatch.Frequency);
                st.FeetShown = true;
                BindFeet(st);
            }
            st.FeetTrees = st.FeetTreesNext;
            st.FeetCell = -1;
            st.FeetDue = Time.realtimeSinceStartup + FeetEvery;
            st.FeetScans++;
            FeetSpent(st, started);
            st.FeetMs = st.FeetRunMs;
            st.FeetState = same ? "unchanged" : "stamped";
        }

        private static bool Stamp(Color32[] dst, RainGrid g, Plant plant, int x, int z)
        {
            PlantProperties p = plant.def?.plant;
            GraphicData gd = plant.def?.graphicData;
            if (p == null || gd == null) return false;
            return RealisticRainRules.StampPlant(dst, g.East, g.North, x, z, p.IsTree, p.maxMeshCount, p.visualSizeRange, plant.Growth, gd.drawSize, gd.drawOffset);
        }

        private static void FeetSpent(RainMap st, long started)
        {
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            st.FeetRunMs += ms;
            st.FeetFrameMs = Math.Max(st.FeetFrameMs, ms);
        }

        private static string ReflectionSummary(RainGrid g, RainMap st)
        {
            bool bound = st != null && st.ThingsBound && st.BoundThings != null;
            return $" refl={ReflectionDetail} rrReflects={(Reflections && reflectionsOn())} thingsBound={bound} feetCells={g?.FeetCells?.Length ?? 0}"
                + $" feet={st?.FeetState ?? "none"} feetShown={st?.FeetShown ?? false} feetTrees={st?.FeetTrees ?? 0} feetScans={st?.FeetScans ?? 0}"
                + $" feetMs={N(st?.FeetMs ?? 0)} feetLongestFrameMs={N(st?.FeetFrameMs ?? 0)} feetUploads={st?.FeetUploads ?? 0} feetUploadMs={N(st?.FeetUploadMs ?? 0)}";
        }

#if EH_DEV
        internal static void StampFeetNow(Map map)
        {
            if (map != null && maps.TryGetValue(map, out RainMap st))
            {
                st.FeetDue = 0f;
                st.FeetCheck = 0;
            }
        }

        internal static string FeetTexels(Map map)
        {
            if (map == null || !maps.TryGetValue(map, out RainMap st) || st.FeetPx == null) return "feetTexels=none";
            int feet = 0, crowns = 0, tallest = 0;
            foreach (Color32 c in st.FeetPx)
            {
                if (c.r > 0) feet++;
                if (c.a > 0) crowns++;
                tallest = Math.Max(tallest, c.b & 0xF);
            }
            return $"feetTexels={feet} crownTexels={crowns} tallest={tallest * 0.4f:0.0}";
        }
#endif
    }
}
