using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_WavesSeaLife
    {
        private const string Owner = "waves";

        internal const float SeaFog = 0.5f;

        internal static string Detail { get; private set; } = "off";
        private static bool on;

        private delegate CellRect ClipCall(ref CellRect rect, Map map);
        private static Func<IntVec3, Map, bool> inBounds;
        private static ClipCall clipToMap;

        private static Func<int> surfFrame;
        private static Action<Map, int> surfReport;
        private static Func<int> seaLifeLevel;

        private static readonly Dictionary<MethodBase, MethodInfo> swaps = new Dictionary<MethodBase, MethodInfo>();
        private static int swapped;

        internal static int Asked, Allowed, SpawnedOutside, SplashesOutside, Driven;
        internal static double DriveMs, DriveMaxMs;
        private static int nextReport;

        private sealed class Gate
        {
            internal int Frame = -1;
            internal Compat_Waves.OutsideShore Field;
            internal bool FogShown;
            internal Compat_Waves.OutsideShore SeaField;
            internal CellRect SeaView;
            internal bool SeesSea;
        }

        private static readonly ConditionalWeakTable<Map, Gate> gates = new ConditionalWeakTable<Map, Gate>();

        internal static void Enable(Harmony harmony, bool provider)
        {
            if (!provider)
            {
                SetDetail("off: legacy mode, Waves never asks about the sea past the map edge");
                return;
            }
            try
            {
                string why = Bind(harmony);
                if (why != null)
                {
                    SetDetail("not recognised (" + why + "): sea life stays on the map");
                    return;
                }
                on = true;
                SetDetail("on: sea life swims where EH draws the sea, up to the edge fog");
            }
            catch (Exception ex)
            {
                on = false;
                Log.Error(IntegrationLog.Prefix + "Waves sea life outside: setting up failed; sea life stays on the map. " + ex);
                SetDetail("off: setting up failed (see the log)");
            }
        }

        private static void SetDetail(string detail)
        {
            Detail = detail;
            HorizonInfo.Report(Owner, "sea life outside", detail);
#if EH_DEV
            Log.Message(IntegrationLog.Prefix + "EH_SEALIFE " + detail);
#endif
        }

        private static string Bind(Harmony harmony)
        {
            Type seaLife = AccessTools.TypeByName("RimWorldWaves.SeaLife");
            Type surf = AccessTools.TypeByName("RimWorldWaves.SurfSound");
            Type api = AccessTools.TypeByName("RimWorldWaves.WavesApi");
            Type shore = AccessTools.TypeByName("RimWorldWaves.ShoreField"), def = AccessTools.TypeByName("RimWorldWaves.SeaLifeDef");
            if (seaLife == null || surf == null || api == null || shore == null || def == null) return "SeaLife/SurfSound missing";
            MethodInfo spawn = AccessTools.DeclaredMethod(seaLife, "Spawn", new[] { typeof(Map), shore, typeof(CellRect), typeof(float) });
            MethodInfo suits = AccessTools.DeclaredMethod(seaLife, "Suits", new[] { typeof(Map), shore, def, typeof(IntVec3) });
            MethodInfo splash = AccessTools.DeclaredMethod(seaLife, "Splash", new[] { typeof(Map), typeof(Vector2), typeof(FleckDef), typeof(float) });
            MethodInfo report = AccessTools.Method(surf, "Report", new[] { typeof(Map), typeof(int) });
            FieldInfo frame = AccessTools.Field(surf, "frame");
            MethodInfo level = AccessTools.PropertyGetter(api, "SeaLifeLevel");
            if (spawn == null || suits == null || splash == null) return "SeaLife.Spawn/Suits/Splash missing";
            if (report == null || !report.IsStatic || frame == null || !frame.IsStatic || frame.FieldType != typeof(int)
                || level == null || !level.IsStatic || level.ReturnType != typeof(int)) return "SurfSound.Report/frame or WavesApi.SeaLifeLevel missing";

            MethodInfo bounds = AccessTools.Method(typeof(GenGrid), nameof(GenGrid.InBounds), new[] { typeof(IntVec3), typeof(Map) });
            MethodInfo clip = AccessTools.Method(typeof(CellRect), nameof(CellRect.ClipInsideMap), new[] { typeof(Map) });
            MethodInfo fogged = AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.Fogged), new[] { typeof(IntVec3), typeof(Map) });
            MethodInfo terrain = AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetTerrain), new[] { typeof(IntVec3), typeof(Map) });
            MethodInfo motes = AccessTools.Method(typeof(GenView), nameof(GenView.ShouldSpawnMotesAt), new[] { typeof(Vector3), typeof(Map), typeof(bool) });
            MethodInfo fleck = AccessTools.Method(typeof(FleckManager), nameof(FleckManager.CreateFleck), new[] { typeof(FleckCreationData) });
            if (bounds == null || clip == null || fogged == null || terrain == null || motes == null || fleck == null) return "a game method changed";
            swaps.Clear();
            swaps[bounds] = Wrapper(nameof(S_InBounds));
            swaps[clip] = Wrapper(nameof(S_Clip));
            swaps[fogged] = Wrapper(nameof(S_Fogged));
            swaps[terrain] = Wrapper(nameof(S_GetTerrain));
            swaps[motes] = Wrapper(nameof(S_MotesAt));
            swaps[fleck] = Wrapper(nameof(S_CreateFleck));

            string odd = Calls(spawn, (clip, 1), (fogged, 1)) ?? Calls(suits, (bounds, 1))
                ?? Calls(splash, (bounds, 1), (terrain, 1), (motes, 1), (fleck, 1));
            if (odd != null) return odd;

            inBounds = (Func<IntVec3, Map, bool>)Delegate.CreateDelegate(typeof(Func<IntVec3, Map, bool>), bounds);
            clipToMap = (ClipCall)Delegate.CreateDelegate(typeof(ClipCall), clip);
            surfReport = (Action<Map, int>)Delegate.CreateDelegate(typeof(Action<Map, int>), report);
            surfFrame = Expression.Lambda<Func<int>>(Expression.Field(null, frame)).Compile();
            seaLifeLevel = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), level);

            var transpiler = new HarmonyMethod(typeof(Compat_WavesSeaLife), nameof(Transpiler)) { priority = Priority.Last };
            swapped = 0;
            foreach (MethodInfo target in new[] { spawn, suits, splash }) harmony.Patch(target, transpiler: transpiler);
            if (swapped != 7)
            {
                foreach (MethodInfo target in new[] { spawn, suits, splash }) harmony.Unpatch(target, HarmonyPatchType.Transpiler, harmony.Id);
                return "replaced " + swapped + " of 7 calls";
            }
            return null;
        }

        private static MethodInfo Wrapper(string name) => AccessTools.Method(typeof(Compat_WavesSeaLife), name);

        private static string Calls(MethodInfo method, params (MethodBase callee, int count)[] wanted)
        {
            var found = new Dictionary<MethodBase, int>();
            foreach (CodeInstruction i in PatchProcessor.GetOriginalInstructions(method))
            {
                if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase callee && swaps.ContainsKey(callee))
                    found[callee] = found.TryGetValue(callee, out int n) ? n + 1 : 1;
            }
            foreach ((MethodBase callee, int count) in wanted)
            {
                found.TryGetValue(callee, out int n);
                if (n != count) return method.Name + " calls " + callee.Name + " " + n + " times, not " + count;
            }
            return found.Count == wanted.Length ? null : method.Name + " makes other map calls";
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction i in instructions)
            {
                if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase callee && swaps.TryGetValue(callee, out MethodInfo to))
                {
                    swapped++;
                    yield return new CodeInstruction(OpCodes.Call, to) { labels = i.labels, blocks = i.blocks };
                }
                else yield return i;
            }
        }

        private static Gate Decided(Map map)
        {
            if (!on || map == null) return null;
            Gate g = gates.GetOrCreateValue(map);
            int frame = Time.frameCount;
            if (g.Frame == frame) return g.Field != null ? g : null;
            g.Frame = frame;
            g.Field = null;
            try
            {
                if (map != Find.CurrentMap || HorizonInfo.LevelCount(map) != 0) return null;
                Compat_Waves.OutsideShore o = Compat_Waves.SeaLifeField(map);
                if (o == null) return null;
                g.FogShown = HorizonInfo.FogShown(map);
                g.Field = o;
                return g;
            }
            catch (Exception ex)
            {
                Fail("deciding whether sea life may swim past the map edge", ex);
                return null;
            }
        }

        private static bool Open(Map map, Gate g, IntVec3 c)
        {
            try
            {
                Compat_Waves.OutsideShore o = g.Field;
                if (!o.InGrid(c.x, c.z) || o.Frozen[o.Idx(c.x, c.z)] || !HorizonSpace.IsOutside(map, c)) return false;
                return !g.FogShown || HorizonWorld.Value(map, "fog.opacity", c) < SeaFog;
            }
            catch (Exception ex)
            {
                Fail("deciding whether sea life may swim past the map edge", ex);
                return false;
            }
        }

        public static bool S_InBounds(IntVec3 c, Map map)
        {
            if (inBounds(c, map)) return true;
            Gate g = Decided(map);
            if (g == null) return false;
            Asked++;
            if (!Open(map, g, c)) return false;
            Allowed++;
            return true;
        }

        public static CellRect S_Clip(ref CellRect rect, Map map)
        {
            if (Decided(map) == null) return clipToMap(ref rect, map);
            return rect.ClipInsideRect(HorizonSpace.Bounds(map));
        }

        public static bool S_Fogged(IntVec3 c, Map map)
        {
            if (inBounds(c, map)) return c.Fogged(map);
            if (Decided(map) == null) return true;
            bool fogged = HorizonWorld.FoggedAt(map, c);
            if (!fogged) SpawnedOutside++;
            return fogged;
        }

        public static TerrainDef S_GetTerrain(IntVec3 c, Map map)
        {
            if (inBounds(c, map)) return c.GetTerrain(map);
            TerrainDef t = Decided(map) != null ? HorizonWorld.TerrainAt(map, c) : null;
            return t ?? RimWorld.TerrainDefOf.Soil;
        }

        public static bool S_MotesAt(Vector3 loc, Map map, bool drawOffscreen)
        {
            IntVec3 c = loc.ToIntVec3();
            if (inBounds(c, map)) return loc.ShouldSpawnMotesAt(map, drawOffscreen);
            Gate g = Decided(map);
            if (g == null || !Open(map, g, c)) return false;
            return drawOffscreen || Find.CameraDriver.CurrentViewRect.ExpandedBy(5).Contains(c);
        }

        public static void S_CreateFleck(FleckManager manager, FleckCreationData data)
        {
            Map map = manager.parent;
            if (map == null || inBounds(new IntVec3(Mathf.FloorToInt(data.spawnPosition.x), 0, Mathf.FloorToInt(data.spawnPosition.z)), map))
            {
                manager.CreateFleck(data);
                return;
            }
            SplashesOutside++;
            IntegrationFlecks.Outside++;
            try { manager.CreateFleck(data); }
            finally { if (IntegrationFlecks.Outside > 0) IntegrationFlecks.Outside--; }
        }

        internal static void Frame(Map map, CellRect view)
        {
            if (!on) return;
            if (Time.frameCount >= nextReport)
            {
                nextReport = Time.frameCount + 600;
                HorizonInfo.Report(Owner, "sea life outside, counts", Counts());
            }
            if (surfFrame() == Time.frameCount || HorizonView.DrawingLevel != 0) return;
            try
            {
                if (seaLifeLevel() <= 0) return;
            }
            catch (Exception ex)
            {
                Fail("reading Waves' sea life setting", ex);
                return;
            }
            Gate g = Decided(map);
            if (g == null || !SeesSea(g, view)) return;
            long started = Stopwatch.GetTimestamp();
            try { surfReport(map, 0); }
            catch (Exception ex)
            {
                Fail("moving Waves' sea life", ex);
                return;
            }
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            Driven++;
            DriveMs += ms;
            if (ms > DriveMaxMs) DriveMaxMs = ms;
        }

        internal static string Counts() =>
            $"cells asked off the map {Asked}, open {Allowed}; spawned outside {SpawnedOutside}; splashes outside {SplashesOutside}; "
            + $"frames moved by EH {Driven}, {(Driven > 0 ? DriveMs / Driven : 0):F3} ms avg, {DriveMaxMs:F3} ms max";

        private static bool SeesSea(Gate g, CellRect view)
        {
            Compat_Waves.OutsideShore o = g.Field;
            if (o == g.SeaField && view == g.SeaView) return g.SeesSea;
            g.SeaField = o;
            g.SeaView = view;
            g.SeesSea = false;
            if (view.minX >= 0 && view.minZ >= 0 && view.maxX < o.W && view.maxZ < o.H) return false;
            for (int z = view.minZ; z <= view.maxZ; z += 2)
            {
                for (int x = view.minX; x <= view.maxX; x += 2)
                {
                    if (x >= 0 && z >= 0 && x < o.W && z < o.H || !o.InGrid(x, z)) continue;
                    if (o.Kind[o.Idx(x, z)] == 0) continue;
                    g.SeesSea = true;
                    return true;
                }
            }
            return false;
        }

        private static void Fail(string what, Exception ex)
        {
            if (!on) return;
            on = false;
            Log.Error(IntegrationLog.Prefix + "Waves sea life outside: " + what + " failed; sea life stays on the map from now on. " + ex);
            SetDetail("off: " + what + " failed (see the log)");
        }
    }
}
