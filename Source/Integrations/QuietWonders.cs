using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_QuietWonders
    {
        private sealed class Group
        {
            public string Name;
            public bool On;
            public string Reason = "";
            public readonly List<MethodInfo> Entries = new List<MethodInfo>();
            public readonly List<MethodInfo> ViewEntries = new List<MethodInfo>();
            public readonly List<MethodInfo> Transpiled = new List<MethodInfo>();
        }

        private static readonly Dictionary<MethodBase, MethodInfo> swaps = new Dictionary<MethodBase, MethodInfo>();
        private static readonly List<Group> groups = new List<Group>();
        private static FieldInfo dropField;
        private static Assembly qwAssembly;
        private static bool levels;
        private static string levelsDetail;
        private static Func<CellRect> qwViewRect;
        private static MethodInfo seenMethod, liftMethod;
        private static Func<IntVec3, Map, float> qwWetFrom;
        private static MethodInfo drawFog, drawFrost, chunkWater;

        private const string Owner = "quietwonders";

        public static string Detail { get; private set; }

        private static readonly Type[] CellTypes =
        {
            typeof(GenGrid), typeof(GridsUtility), typeof(TerrainGrid), typeof(GlowGrid), typeof(RoofGrid), typeof(FogGrid),
            typeof(ThingGrid), typeof(EdificeGrid), typeof(CellIndices), typeof(WaterInfo), typeof(SnowGrid),
        };

        private static readonly Type[] CellCallTypes = { typeof(FishingUtility), typeof(Area), typeof(GenTemperature), typeof(VacuumUtility) };

        private static readonly string[] PlaceMembers =
        {
            "get_Position", "get_PositionHeld", "get_DrawPos", "get_DrawPosHeld", "get_InteractionCell", "get_InteractionCells",
        };

        private static readonly string[] SafeTypes =
        {
            "QWBands", "QWSpawn", "QWSound", "QWCounts", "QWLedger", "QWRand", "QWTime", "QWSeasons", "QWFleckSystem",
            "QWPuddles", "QWGust", "QWStir", "QWDefOf", "QWSettings", "QuietWondersMod", "QWTerrain",
        };

        public static string Enable(Harmony harmony)
        {
            Type sky = T("QWSky"), mesh = T("QWCellMesh"), classics = T("QWClassics"), effects = T("QWEffects"), land = T("QWLandscape"), bands = T("QWBands");
            Type places = T("QWPlaces"), pond = T("QWPond");
            if (sky == null || mesh == null) return "QWSky/QWCellMesh not found";
            qwAssembly = sky.Assembly;
            dropField = bands != null ? AccessTools.Field(bands, "Drop") : null;
            if (dropField == null || dropField.FieldType != typeof(int) || !dropField.IsStatic) return "QWBands.Drop not found";

            Swap(AccessTools.Method(typeof(GenGrid), nameof(GenGrid.InBounds), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_InBounds));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.Fogged), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_Fogged));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.Roofed), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_Roofed));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetTerrain), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_GetTerrain));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetEdifice), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_GetEdifice));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetPlant), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_GetPlant));
            Swap(AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.BaseTerrainAt), new[] { typeof(IntVec3) }), nameof(W_BaseTerrainAt));
            Swap(AccessTools.Method(typeof(GlowGrid), nameof(GlowGrid.GroundGlowAt), new[] { typeof(IntVec3), typeof(bool), typeof(bool) }), nameof(W_GroundGlowAt));
            Swap(AccessTools.Method(typeof(WaterInfo), nameof(WaterInfo.GetWaterMovement), new[] { typeof(Vector3) }), nameof(W_GetWaterMovement));
            Swap(AccessTools.Method(typeof(CellRect), nameof(CellRect.ClipInsideMap), new[] { typeof(Map) }), nameof(W_Clip));
            Swap(AccessTools.Method(typeof(SnowGrid), nameof(SnowGrid.GetDepth), new[] { typeof(IntVec3) }), nameof(W_SnowDepth));
            Swap(AccessTools.Method(typeof(GenGrid), nameof(GenGrid.Standable), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_Standable));
            Swap(AccessTools.Method(typeof(FishingUtility), nameof(FishingUtility.GetWaterBody), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_WaterBody));
            Swap(AccessTools.Method(typeof(CellIndices), nameof(CellIndices.CellToIndex), new[] { typeof(IntVec3) }), nameof(W_CellToIndex));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetRoof), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_GetRoof));
            Swap(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetTemperature), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_GetTemperature));
            Swap(AccessTools.Method(typeof(Area), "get_Item", new[] { typeof(IntVec3) }), nameof(W_AreaItem));
            Swap(AccessTools.Method(typeof(GenGrid), nameof(GenGrid.Impassable), new[] { typeof(IntVec3), typeof(Map) }), nameof(W_Impassable));
            levelsDetail = DropView(bands);
            chunksType = T("QWChunks`1");
            seenVersionField = AccessTools.Field(bands, "SeenVersion");
            if (seenVersionField != null && (seenVersionField.FieldType != typeof(int) || !seenVersionField.IsStatic)) seenVersionField = null;
            bool chunked = chunksType != null;
            if (chunked)
            {
                Swap(AccessTools.Method(typeof(CellIndices), nameof(CellIndices.CellToIndex), new[] { typeof(IntVec3) }), nameof(W_CellToIndexZone));
                Swap(AccessTools.PropertyGetter(typeof(CellIndices), nameof(CellIndices.NumGridCells)), nameof(W_NumGridCells));
            }

            MethodInfo ensure = AccessTools.Method(mesh, "Ensure", new[] { typeof(Map), typeof(CellRect), typeof(float) });
            if (chunked)
            {
                MethodInfo scanOpen = M(mesh, "ScanOpen", ChunkScan);
                AddChunkGroup("cloud shadows", new[] { M(sky, "DrawClouds", MapFirst(2)) }, null, new[] { M(sky, "DrawClouds", MapFirst(2)), ensure, scanOpen }, scanOpen);
                drawFog = M(sky, "DrawFog", MapFirst(2));
                MethodInfo fogScan = M(sky, "FogScan", ChunkScan), fogRow = M(sky, "FogRow", p => p.Length == 5 && p[0].ParameterType == typeof(Map));
                MethodInfo wrapU = M(mesh, "WrapU", p => p.Length == 2 && p[0].ParameterType == typeof(int)), wrapV = M(mesh, "WrapV", p => p.Length == 2 && p[0].ParameterType == typeof(int));
                chunkWater = M(sky, "ChunkWater", p => p.Length == 4 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(int));
                AddChunkGroup("fog banks", new[] { drawFog }, null, new[]
                {
                    drawFog, M(sky, "FitFogCells", MapFirst(1)), fogScan, chunkWater, M(sky, "FogKeep", MapCell), fogRow, ensure, wrapU, wrapV,
                }, fogScan, FogPace);
                CellGroup(FogCells(sky, fogScan, fogRow, ensure, wrapU, wrapV));
            }
            else
            {
                AddGroup("cloud shadows", new[] { M(sky, "DrawClouds", MapFirst(2)) }, null, new[] { M(sky, "DrawClouds", MapFirst(2)), ensure });
                AddGroup("fog banks", new[] { M(sky, "DrawFog", MapFirst(2)) }, null,
                    new[] { M(sky, "DrawFog", MapFirst(2)), M(sky, "BuildFogBase", p => p.Length == 2 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(CellRect)), ensure });
            }
            MethodInfo open = M(classics, "Open", CellMap);
            AddGroup("rain splashes and rings", null, new[] { M(classics, "Rain", ViewFirst) }, new[] { M(classics, "Rain", ViewFirst), open });
            AddGroup("snowflakes", null, new[] { M(classics, "Snow", ViewFirst) }, new[] { M(classics, "Snow", ViewFirst), open });
            AddGroup("water mist", null, new[] { M(effects, "Mist", ViewFirst) },
                new[] { M(effects, "Mist", ViewFirst), M(effects, "Outdoor", CellMap), M(effects, "NearWater", CellMap) });
            MethodInfo visible = M(land, "Visible", CellMap), landDir = M(land, "LandDirection", CellMap);
            AddGroup("glow tide", null, new[] { M(land, "GlowTide", ViewFirst) }, new[] { M(land, "GlowTide", ViewFirst), visible, landDir });
            AddGroup("moon path", null, new[] { M(land, "MoonPath", ViewFirst) }, new[] { M(land, "MoonPath", ViewFirst), visible });
            AddGroup("marsh wisps", null, new[] { M(land, "Marsh", ViewFirst) }, new[] { M(land, "Marsh", ViewFirst), visible });
            AddGroup("river flotsam", null, new[] { M(land, "River", ViewFirst) }, new[] { M(land, "River", ViewFirst), visible });
            AddGroup("drifting snow", null, new[] { M(places, "GroundDrift", ViewFirst) }, new[] { M(places, "GroundDrift", ViewFirst) });
            MethodInfo outdoor = M(effects, "Outdoor", CellMap), nearWater = M(effects, "NearWater", CellMap);
            AddGroup("butterflies and bees", null, new[] { M(effects, "Butterflies", ViewFirst) }, new[] { M(effects, "Butterflies", ViewFirst), outdoor });
            AddGroup("fireflies", null, new[] { M(classics, "Fireflies", ViewFirst) },
                new[] { M(classics, "Fireflies", ViewFirst), M(classics, "GoodFireflyCell", MapCell), open, nearWater });
            AddGroup("dragonflies", null, new[] { M(pond, "Dragonflies", ViewFirst) }, new[] { M(pond, "Dragonflies", ViewFirst), M(pond, "Shore", CellMap) });
            if (chunked)
            {
                MethodInfo scanBanks = M(pond, "ScanBanks", ChunkScan), scanWater = M(pond, "ScanWater", ChunkScan);
                AddChunkGroup("frogs", null, new[] { M(pond, "Frogs", ViewFirst) }, new[] { M(pond, "Frogs", ViewFirst), M(pond, "PickBanks", ViewFirst), scanBanks }, scanBanks);
                AddChunkGroup("leaping fish", null, new[] { M(pond, "Fish", ViewFirst) }, new[] { M(pond, "Fish", ViewFirst), M(pond, "PickWater", ViewFirst), scanWater }, scanWater);
                drawFrost = M(land, "DrawFrost", ViewFirst);
                MethodInfo scanFrost = M(land, "ScanFrostChunk", ChunkScan);
                MethodInfo blocksPass = M(land, "FrostBlocksPass", p => p.Length == 3 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(CellRect));
                AddChunkGroup("ground frost", null, new[] { drawFrost }, new[]
                {
                    drawFrost, blocksPass, M(land, "BuildFrostBlock", MapFirst(3)), M(land, "FrostColorStep", MapFirst(3)),
                    M(land, "Shaded", p => p.Length == 3 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(IntVec3)),
                    M(land, "ClearFrostDay", MapFirst(1)), scanFrost,
                }, scanFrost);
                CellGroup(FrostCells(land, blocksPass));
            }
            else
            {
                AddGroup("frogs", null, new[] { M(pond, "Frogs", ViewFirst) }, new[] { M(pond, "Frogs", ViewFirst), M(pond, "FindBanks", ViewFirst) });
                AddGroup("leaping fish", null, new[] { M(pond, "Fish", ViewFirst) }, new[] { M(pond, "Fish", ViewFirst), M(pond, "FindWater", ViewFirst) });
                AddGroup("ground frost", null, new[] { M(land, "DrawFrost", ViewFirst) }, new[]
                {
                    M(land, "DrawFrost", ViewFirst), M(land, "ScanFrost", ViewFirst), M(land, "FilterFrost", MapFirst(3)),
                    M(land, "Shaded", p => p.Length == 3 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(IntVec3)),
                });
            }
            Type floors = T("QWFloors");
            MethodInfo buildWet = M(floors, "BuildWet", p => p.Length == 3 && p[0].ParameterType == typeof(Map)
                && p[1].ParameterType == typeof(CellRect) && p[2].ParameterType == typeof(float));
            if (chunked)
            {
                MethodInfo scanWet = M(floors, "ScanWet", ChunkScan);
                AddChunkGroup("wet floors", null, new[] { M(floors, "DrawWet", ViewFirst) }, new[] { M(floors, "DrawWet", ViewFirst), buildWet, scanWet }, scanWet);
            }
            else AddGroup("wet floors", null, new[] { M(floors, "DrawWet", ViewFirst) }, new[] { M(floors, "DrawWet", ViewFirst), buildWet });
            MethodInfo wetFrom = M(floors, "WetFrom", CellMap);
            if (wetFrom != null && wetFrom.ReturnType == typeof(float) && wetFrom.IsStatic)
            {
                qwWetFrom = AccessTools.MethodDelegate<Func<IntVec3, Map, float>>(wetFrom);
                Swap(wetFrom, nameof(W_WetFrom));
            }
            Type traces = T("QWTraces"), extra = T("QWExtra");
            AddGroup("pollen and seeds", null, new[] { M(effects, "Pollen", ViewFirst) }, new[] { M(effects, "Pollen", ViewFirst), outdoor });
            AddGroup("dew", null, new[] { M(traces, "Dew", ViewFirst) }, new[] { M(traces, "Dew", ViewFirst) });
            AddGroup("dust devils", null, new[] { M(extra, "DustDevils", ViewFirst) }, new[] { M(extra, "DustDevils", ViewFirst), M(extra, "Outdoor", CellMap) });
            Type puddles = T("QWPuddles");
            MethodInfo rebuildPuddles = M(puddles, "Rebuild", p => p.Length == 2 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(CellRect));
            MethodInfo scanPuddles = chunked ? M(puddles, "ScanPuddles", ChunkScan) : null;
            if (chunked) AddChunkGroup("puddles", new[] { M(puddles, "Draw", MapFirst(1)) }, null, new[] { M(puddles, "Draw", MapFirst(1)), rebuildPuddles, scanPuddles }, scanPuddles);
            else AddGroup("puddles", new[] { M(puddles, "Draw", MapFirst(1)) }, null, new[] { M(puddles, "Draw", MapFirst(1)), rebuildPuddles });
            MethodInfo flushPlaces = M(places, "Flush", MapFirst(2)), wetMark = M(places, "WetMark", MapFirst(2));
            MethodInfo findShore = M(places, "FindShore", ViewFirst), findSeeps = M(places, "FindSeeps", ViewFirst);
            MethodInfo openToSea = M(places, "OpenToSea", p => p.Length == 3 && p[0].ParameterType == typeof(IntVec3) && p[2].ParameterType == typeof(Map));
            MethodInfo surf = M(places, "Surf", ViewFirst), caveDrips = M(places, "CaveDrips", ViewFirst);
            AddGroup("surf", new[] { flushPlaces }, new[] { surf }, new[] { surf, findShore, openToSea, flushPlaces, wetMark });
            Type qwTerrain = T("QWTerrain");
            qwIsOcean = TerrainTest(qwTerrain, "IsOcean");
            qwIsLand = TerrainTest(qwTerrain, "IsLand");
            MethodInfo fogged = AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.Fogged), new[] { typeof(IntVec3), typeof(Map) });
            shoreSkips = CallsOf(findShore, fogged) == 1 && CallsOf(openToSea, fogged) == 0;
            AddGroup("cave drips", new[] { flushPlaces }, new[] { caveDrips }, new[]
            {
                caveDrips, findSeeps, M(places, "Settled", MapCell), flushPlaces, wetMark,
            });
            Type wild = T("QWWild");
            MethodInfo drawWild = M(wild, "Draw", MapFirst(1));
            AddGroup("tumbleweeds", new[] { drawWild }, new[] { M(wild, "Tumbleweeds", ViewFirst) }, new[]
            {
                M(wild, "Tumbleweeds", ViewFirst), M(wild, "Spawn", ViewFirst), M(wild, "Rollable", MapCell),
                drawWild, M(wild, "Roll", MapFirst(4)), M(wild, "Blocker", MapCell),
            });

            foreach (Group g in groups)
            {
                g.Reason = g.Reason.Length > 0 ? g.Reason : Check(g);
                g.On = g.Reason.Length == 0;
            }
            if (groups.FirstOrDefault(g => g.Name == "surf")?.On == false)
            {
                AddGroup("surf (playable area only)", null, null, new[] { findShore, openToSea });
                Group kept = groups[groups.Count - 1];
                kept.Reason = kept.Reason.Length > 0 ? kept.Reason : Check(kept);
                kept.On = kept.Reason.Length == 0;
            }

            var transpiled = new HashSet<MethodInfo>();
            foreach (Group g in groups)
                if (g.On) transpiled.UnionWith(g.Transpiled);
            if (transpiled.Count == 0) return "no effect group recognised (" + groups[0].Reason + ")";

            var transpiler = new HarmonyMethod(typeof(Compat_QuietWonders), nameof(Transpiler)) { priority = Priority.Last };
            foreach (MethodInfo m in transpiled) harmony.Patch(m, transpiler: transpiler);
            foreach (Group g in groups)
            {
                if (!g.On || !cellsFailed.TryGetValue(g.Name, out string failed)) continue;
                g.On = false;
                g.Reason = failed;
            }
            var entered = new HashSet<MethodInfo>();
            var widened = new HashSet<MethodInfo>();
            foreach (Group g in groups)
            {
                if (!g.On) continue;
                entered.UnionWith(g.Entries);
                widened.UnionWith(g.ViewEntries);
            }
            var exit = new HarmonyMethod(typeof(Compat_QuietWonders), nameof(ExitFinalizer));
            foreach (MethodInfo m in entered)
            {
                string enter = m == drawFog ? nameof(FogPrefix) : nameof(EnterPrefix);
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), enter), finalizer: exit);
            }
            foreach (MethodInfo m in widened)
            {
                string enter = m == surf && qwIsOcean != null ? nameof(SurfPrefix) : m == caveDrips ? nameof(DripsPrefix)
                    : m == drawFrost ? nameof(FrostPrefix) : nameof(EnterViewPrefix);
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), enter), finalizer: exit);
            }
            if (chunkWater != null && groups.Any(g => g.On && g.Transpiled.Contains(chunkWater)))
                harmony.Patch(chunkWater, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), nameof(ChunkWaterPrefix)));
            IEnumerable<MethodInfo> scans = chunked
                ? new[]
                {
                    M(mesh, "ScanOpen", ChunkScan), M(pond, "ScanBanks", ChunkScan), M(pond, "ScanWater", ChunkScan), M(floors, "ScanWet", ChunkScan), scanPuddles, findShore, findSeeps,
                    M(sky, "FogScan", ChunkScan), M(land, "ScanFrostChunk", ChunkScan),
                }
                : new[] { M(pond, "FindBanks", ViewFirst), M(pond, "FindWater", ViewFirst), M(land, "ScanFrost", ViewFirst), buildWet, rebuildPuddles, findShore, findSeeps };
            foreach (MethodInfo m in scans)
            {
                if (m == null || !transpiled.Contains(m)) continue;
                bool shore = m == findShore && qwIsLand != null;
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), shore ? nameof(ShorePrefix) : nameof(ScanPrefix)),
                    finalizer: new HarmonyMethod(typeof(Compat_QuietWonders), shore ? nameof(ShoreFinalizer) : nameof(ScanFinalizer)));
            }
            if (levels)
            {
                try
                {
                    harmony.Patch(seenMethod, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), nameof(SeenPrefix)));
                    harmony.Patch(liftMethod, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), nameof(LiftPrefix)));
                    MethodInfo fleck = M(T("QWSpawn"), "Fleck", p => p.Length >= 3 && p[0].ParameterType == typeof(Map)
                        && p[1].ParameterType == typeof(FleckDef) && p[2].ParameterType == typeof(Vector3));
                    if (fleck != null)
                        harmony.Patch(fleck, prefix: new HarmonyMethod(typeof(Compat_QuietWonders), nameof(FleckPrefix)),
                            finalizer: new HarmonyMethod(typeof(Compat_QuietWonders), nameof(FleckFinalizer)));
                    else levelsDetail = "on (QWSpawn.Fleck not found: a level may show copies of the flecks outside)";
                }
                catch (Exception ex)
                {
                    levels = false;
                    levelsDetail = "off (setup failed: " + ex.GetType().Name + ")";
                    Log.Error(IntegrationLog.Prefix + "Quiet Wonders: answering in its view of a lower level could not be set up; its effects stay on the map there. " + ex);
                }
            }

            Detail = "on: " + string.Join(", ", groups.Where(g => g.On).Select(g => g.Name))
                + (groups.Any(g => !g.On) ? "\noff: " + string.Join("; ", groups.Where(g => !g.On).Select(g => g.Name + " (" + g.Reason + ")")) : "")
                + (standIns.Count > 0 ? "\nanswered in place of another mod's call: " + string.Join(", ", standIns.Select(e => e.Name + " as " + e.Kind)) : "")
                + (levelsDetail != null ? "\nlevels in one map: " + levelsDetail : "");
            HorizonInfo.Report(Owner, "effects", Detail);
            Log.Message(IntegrationLog.Prefix + "Quiet Wonders " + Detail.Replace('\n', ' '));
            return null;
        }

        private static Type T(string name) => AccessTools.TypeByName("QuietWonders." + name) ?? AccessTools.TypeByName(name);

        private static int CallsOf(MethodBase m, MethodBase target)
        {
            if (m == null || target == null) return -1;
            try { return PatchProcessor.GetOriginalInstructions(m).Count(i => i.operand is MethodBase called && called == target); }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading " + m.DeclaringType?.Name + "." + m.Name + " failed; its shore scan reads every sea cell's neighbours. " + ex);
                return -1;
            }
        }

        private static Func<TerrainDef, bool> TerrainTest(Type terrain, string name)
        {
            MethodInfo m = terrain == null ? null : AccessTools.Method(terrain, name, new[] { typeof(TerrainDef) });
            return m != null && m.IsStatic && m.ReturnType == typeof(bool) ? AccessTools.MethodDelegate<Func<TerrainDef, bool>>(m) : null;
        }

        private static string DropView(Type bands)
        {
            levels = false;
            try
            {
                PropertyInfo stacked = AccessTools.Property(bands, "On");
                if (stacked?.PropertyType != typeof(bool) || stacked.GetGetMethod()?.IsStatic != true) return "off (QWBands changed)";
                if (!(bool)stacked.GetValue(null)) return null;
                MethodInfo viewGet = AccessTools.Property(bands, "ViewRect")?.GetGetMethod();
                seenMethod = AccessTools.Method(bands, "Seen", new[] { typeof(Map), typeof(IntVec3) });
                liftMethod = AccessTools.Method(bands, "Lift", new[] { typeof(Map), typeof(Vector3).MakeByRefType() });
                if (viewGet == null || !viewGet.IsStatic || viewGet.ReturnType != typeof(CellRect)
                    || seenMethod?.ReturnType != typeof(bool) || liftMethod?.ReturnType != typeof(bool))
                    return "off (QWBands changed)";
                qwViewRect = (Func<CellRect>)Delegate.CreateDelegate(typeof(Func<CellRect>), viewGet);
                Swap(viewGet, nameof(W_ViewRect));
                levels = true;
                return "on";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading how it shows lower levels failed; its effects stay on the map in that view. " + ex);
                return "off (could not read: " + ex.GetType().Name + ")";
            }
        }

        private static Func<ParameterInfo[], bool> MapFirst(int count) => p => p.Length == count && p[0].ParameterType == typeof(Map);

        private static bool ViewFirst(ParameterInfo[] p) => p.Length >= 2 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(CellRect);

        private static bool CellMap(ParameterInfo[] p) => p.Length == 2 && p[0].ParameterType == typeof(IntVec3) && p[1].ParameterType == typeof(Map);

        private static bool MapCell(ParameterInfo[] p) => p.Length == 2 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(IntVec3);

        private static MethodInfo M(Type t, string name, Func<ParameterInfo[], bool> ok) =>
            t == null ? null : AccessTools.GetDeclaredMethods(t).FirstOrDefault(m => m.Name == name && ok(m.GetParameters()));

        private static void Swap(MethodInfo from, string to)
        {
            if (from != null) swaps[from] = AccessTools.Method(typeof(Compat_QuietWonders), to);
        }

        private static void AddGroup(string name, MethodInfo[] entries, MethodInfo[] viewEntries, MethodInfo[] transpiled)
        {
            var g = new Group { Name = name };
            groups.Add(g);
            foreach (MethodInfo m in (entries ?? new MethodInfo[0]).Concat(viewEntries ?? new MethodInfo[0]).Concat(transpiled))
            {
                if (m == null)
                {
                    g.Reason = "method not found";
                    return;
                }
            }
            if (entries != null) g.Entries.AddRange(entries);
            if (viewEntries != null) g.ViewEntries.AddRange(viewEntries);
            g.Transpiled.AddRange(transpiled.Distinct());
        }

        private static void AddChunkGroup(string name, MethodInfo[] entries, MethodInfo[] viewEntries, MethodInfo[] transpiled, MethodInfo scanner, ChunkPace pace = null)
        {
            AddGroup(name, entries, viewEntries, transpiled);
            Group g = groups[groups.Count - 1];
            if (g.Reason.Length == 0) g.Reason = ChunkSwaps(scanner, pace);
        }

        private static void CellGroup(string why)
        {
            Group g = groups[groups.Count - 1];
            if (g.Reason.Length == 0) g.Reason = why;
        }

        private static bool Sensitive(MethodBase callee)
        {
            Type t = callee.DeclaringType;
            if (t == null) return false;
            if (Array.IndexOf(CellTypes, t) >= 0) return true;
            if (Array.IndexOf(CellCallTypes, t) >= 0) return callee.GetParameters().Any(p => p.ParameterType == typeof(IntVec3));
            return t == typeof(CellRect) && callee.GetParameters().Any(p => p.ParameterType == typeof(Map));
        }

        private static bool ReadsPlant(MethodBase callee) => swaps.TryGetValue(callee, out MethodInfo to) && to.Name == nameof(W_GetPlant);

        private static bool FitsPlant(Type t)
        {
            if (t == null) return false;
            if (t.IsByRef) t = t.GetElementType();
            return t != typeof(object) && t.IsAssignableFrom(typeof(Plant));
        }

        private static string PlantLeaves(MethodBase m, List<CodeInstruction> code)
        {
            if (m is MethodInfo mi && FitsPlant(mi.ReturnType) || m.GetParameters().Any(p => p.ParameterType.IsByRef && FitsPlant(p.ParameterType)))
                return "gives a plant back: " + m.Name;
            foreach (CodeInstruction ins in code)
            {
                if (ins.operand is FieldInfo field)
                {
                    bool store = ins.opcode == OpCodes.Stfld || ins.opcode == OpCodes.Stsfld;
                    if (store && FitsPlant(field.FieldType)) return "keeps a plant: " + m.Name + " -> " + field.DeclaringType?.Name + "." + field.Name;
                    bool place = field.FieldType == typeof(IntVec3) || field.FieldType == typeof(Vector3);
                    if (!store && !field.IsStatic && place && FitsPlant(field.DeclaringType))
                        return "asks where a plant is: " + m.Name + " -> " + field.DeclaringType.Name + "." + field.Name;
                    continue;
                }
                if (!(ins.operand is MethodBase callee) || ReadsPlant(callee)) continue;
                if (ins.opcode != OpCodes.Call && ins.opcode != OpCodes.Callvirt && ins.opcode != OpCodes.Newobj) continue;
                string name = callee.DeclaringType?.Name + "." + callee.Name;
                if (!callee.IsStatic && FitsPlant(callee.DeclaringType) && Array.IndexOf(PlaceMembers, callee.Name) >= 0)
                    return "asks where a plant is: " + m.Name + " -> " + name;
                if (callee.GetParameters().Any(p => FitsPlant(p.ParameterType))) return "hands a plant on: " + m.Name + " -> " + name;
            }
            return null;
        }

        private static string Check(Group g)
        {
            try
            {
                var seen = new HashSet<MethodBase>();
                foreach (MethodInfo m in g.Transpiled)
                {
                    string bad = Unsafe(m, g.Transpiled, 0, seen);
                    if (bad != null) return bad;
                }
                return "";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading the code of '" + g.Name + "' failed; that effect group stays off. " + ex);
                return "could not read: " + ex.GetType().Name;
            }
        }

        private static string Unsafe(MethodBase m, List<MethodInfo> transpiled, int depth, HashSet<MethodBase> seen)
        {
            if (!seen.Add(m)) return null;
            bool swapped = m is MethodInfo mi && transpiled.Contains(mi);
            List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(m);
            if (swapped && code.Any(i => i.operand is MethodBase read && ReadsPlant(read)))
            {
                string leaves = PlantLeaves(m, code);
                if (leaves != null) return leaves;
            }
            foreach (CodeInstruction ins in code)
            {
                if (!(ins.operand is MethodBase callee) || (ins.opcode != OpCodes.Call && ins.opcode != OpCodes.Callvirt)) continue;
                if (Sensitive(callee))
                {
                    if (!swapped || !swaps.ContainsKey(callee)) return "asks the map: " + m.Name + " -> " + callee.DeclaringType.Name + "." + callee.Name;
                    continue;
                }
                if (swapped && swaps.ContainsKey(callee)) continue;
                Type ct = callee.DeclaringType;
                if (ct == null || ct.Assembly != qwAssembly || depth >= 3) continue;
                Type outer = ct;
                while (outer.DeclaringType != null) outer = outer.DeclaringType;
                if (Array.IndexOf(SafeTypes, outer.Name) >= 0) continue;
                if (callee.IsAbstract || callee.GetMethodBody() == null) continue;
                string bad = Unsafe(callee, transpiled, depth + 1, seen);
                if (bad != null) return bad;
            }
            return null;
        }

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original = null)
        {
            var code = new List<CodeInstruction>(instructions);
            EditOnPatch(code, original);
            foreach (CodeInstruction i in code)
            {
                if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && i.operand is MethodBase callee && swaps.TryGetValue(callee, out MethodInfo to))
                {
                    yield return new CodeInstruction(OpCodes.Call, to) { labels = i.labels, blocks = i.blocks };
                }
                else if (i.opcode == OpCodes.Call && i.operand is MethodInfo other && StandIn(other) is int id)
                {
                    yield return new CodeInstruction(OpCodes.Ldc_I4, id) { labels = i.labels, blocks = i.blocks };
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Compat_QuietWonders), nameof(W_StandIn)));
                }
                else
                {
                    yield return i;
                }
            }
        }

        internal sealed class StandInCall
        {
            internal string Name;
            internal string Kind;
            internal Func<IntVec3, Map, bool> Inner;
        }

        internal static readonly List<StandInCall> standIns = new List<StandInCall>();
        private static readonly Dictionary<MethodInfo, int> standInIds = new Dictionary<MethodInfo, int>();

        private static readonly string[] StandInKinds = { nameof(W_InBounds), nameof(W_Fogged), nameof(W_Roofed), nameof(W_Standable) };

        internal static int? StandIn(MethodInfo m)
        {
            if (standInIds.TryGetValue(m, out int known)) return known < 0 ? (int?)null : known;
            int id = -1;
            try
            {
                ParameterInfo[] p = m.GetParameters();
                Assembly from = m.DeclaringType?.Assembly;
                bool foreign = from != null && from != qwAssembly && from != typeof(Map).Assembly && from != typeof(Compat_QuietWonders).Assembly
                               && from != typeof(object).Assembly && from != typeof(Harmony).Assembly;
                if (foreign && m.IsStatic && m.ReturnType == typeof(bool) && p.Length == 2 && p[0].ParameterType == typeof(IntVec3)
                    && p[1].ParameterType == typeof(Map) && m.GetMethodBody() != null)
                {
                    var asks = new HashSet<string>();
                    bool asksMap = false;
                    foreach (CodeInstruction ins in PatchProcessor.GetOriginalInstructions(m))
                    {
                        if (!(ins.operand is MethodBase callee) || (ins.opcode != OpCodes.Call && ins.opcode != OpCodes.Callvirt)) continue;
                        if (swaps.TryGetValue(callee, out MethodInfo to))
                        {
                            asksMap = true;
                            if (Array.IndexOf(StandInKinds, to.Name) >= 0) asks.Add(to.Name);
                        }
                        else if (Sensitive(callee)) asksMap = true;
                    }
                    if (asksMap)
                    {
                        id = standIns.Count;
                        standIns.Add(new StandInCall
                        {
                            Name = m.DeclaringType.FullName + "." + m.Name,
                            Kind = asks.Count == 1 ? asks.First().Substring(2) : "",
                            Inner = (Func<IntVec3, Map, bool>)Delegate.CreateDelegate(typeof(Func<IntVec3, Map, bool>), m),
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading " + m.DeclaringType?.Name + "." + m.Name + ", which another mod put into Quiet Wonders, failed; it stays as it is. " + ex);
                id = -1;
            }
            standInIds[m] = id;
            return id < 0 ? (int?)null : id;
        }

        public static bool W_StandIn(IntVec3 c, Map map, int id)
        {
            StandInCall call = standIns[id];
            if (!Off(c, map, out Ctx k)) return call.Inner(c, map);
            switch (call.Kind)
            {
                case "InBounds": return InZone(k, c);
                case "Fogged": return FoggedOut(k, c);
                case "Roofed": return RoofedOut(k, c);
                case "Standable": return StandableOut(k, c);
                default: return false;
            }
        }

        private sealed class Ctx
        {
            public Map Map;
            public int W, H, L;
            public int Drop;
            public Memo Scan;
        }

        [ThreadStatic] private static Ctx ctx;
        [ThreadStatic] private static int depth;
        private static int open;

        private static Ctx Current => open == 0 ? null : ctx;
        [ThreadStatic] private static int[] scanStamp;

        private static bool Enter(Map map)
        {
            depth++;
            if (depth > 1) return ctx != null && ctx.Map == map;
            ctx = Decide(map);
            if (ctx == null) return false;
            Interlocked.Increment(ref open);
            return true;
        }

        internal const int ViewMargin = 8;

        private static Map decidedMap;
        private static int decidedFrame = -1;
        private static Ctx decided;
        private static CellRect plain;
        private static bool hasPlain;

        private static Ctx Decide(Map map)
        {
            int frame = Time.frameCount;
            if (map == decidedMap && frame == decidedFrame) return decided;
            decidedMap = map;
            decidedFrame = frame;
            decided = null;
            hasPlain = false;
#if EH_DEV
            if (DevOff) return null;
#endif
            int drop = (int)dropField.GetValue(null);
            if (map == null || drop != 0 && !levels || !HorizonInfo.IsActive(map) || !HorizonInfo.IsBuilt(map)) return null;
            if (HorizonExtensions.StateOf(Owner) != "active") return null;
            FieldShape shape = FieldShape.Of(map);
            CellRect view = HorizonView.ViewOf(map);
            if (levels && !(map == Find.CurrentMap ? Follows(view, IntegrationCamera.View(), drop) : drop == 0)) return null;
            if (!Shows(map, shape, view))
            {
                if (view.Width > 0 && view.Height > 0)
                {
                    plain = view.ExpandedBy(ViewMargin);
                    hasPlain = true;
                }
                return null;
            }
            int ring = HorizonInfo.RingWidth(map), fogStart = HorizonInfo.FogStart(map);
            int l = Mathf.Clamp(fogStart + (ring - fogStart) / 2, 0, ring);
            if (l <= 0) return null;
            decided = new Ctx { Map = map, W = shape.W, H = shape.H, L = l, Drop = drop };
            return decided;
        }

        internal const int FollowMargin = 2 * ViewMargin;

        internal static bool Follows(CellRect drawn, CellRect camera, int drop)
        {
            if (drawn.Width <= 0 || drawn.Height <= 0) return drop == 0;
            IntVec3 a = drawn.CenterCell, b = camera.CenterCell;
            return Math.Abs(b.x - a.x) <= FollowMargin && Math.Abs(b.z - drop - a.z) <= FollowMargin;
        }

        internal static bool Shows(Map map, FieldShape shape, CellRect view)
        {
            if (view.Width <= 0 || view.Height <= 0) return false;
            CellRect r = view.ExpandedBy(ViewMargin);
            if (r.minX < 0 || r.minZ < 0 || r.maxX >= shape.W || r.maxZ >= shape.H) return true;
            if (!HorizonSpace.IsPlayable(map, view.CenterCell)) return true;
            foreach (IntVec3 c in HorizonSpace.BoundaryCells(map))
                if (r.Contains(c)) return true;
            return false;
        }

        public static void EnterPrefix(Map __0) => Enter(__0);

        public static void EnterViewPrefix(Map __0, ref CellRect __1)
        {
            if (!Enter(__0) || depth > 1) return;
            CellRect seen = HorizonView.ViewOf(__0);
            if (seen.Width <= 0 || seen.Height <= 0) return;
            __1 = Zone(ctx, seen.ExpandedBy(2));
#if EH_DEV
            DevWidened++;
            DevLastWidened = __1;
#endif
        }

        public static Exception ExitFinalizer(Exception __exception)
        {
            if (--depth <= 0)
            {
                depth = 0;
                if (ctx != null) Interlocked.Decrement(ref open);
                ctx = null;
            }
            return __exception;
        }

        private static CellRect Zone(Ctx k, CellRect r) => CellRect.FromLimits(
            Math.Max(r.minX, -k.L), Math.Max(r.minZ, -k.L), Math.Min(r.maxX, k.W + k.L - 1), Math.Min(r.maxZ, k.H + k.L - 1));

        internal sealed class Memo
        {
            internal const ushort SideAsked = 1, IsPlayable = 2, ZoneAsked = 4, IsInZone = 8, TerrainAsked = 16,
                FogAsked = 32, IsFogged = 64, RoofAsked = 128, IsRoofed = 256, StandAsked = 512, CanStand = 1024,
                RoofDefAsked = 2048,
                Filled = 16384;

            private const int MaxCells = 1 << 21;
            private const int RoofShift = 12, RoofMask = 3;

            private int minX, minZ, width, height;
            private int[] stamp = new int[0];
            private ushort[] known = new ushort[0];
            private TerrainDef[] terrain = new TerrainDef[0];
            private readonly RoofDef[] roofDefs = new RoofDef[RoofMask + 1];
            private int roofCount = 1;

            internal bool Start(int minX, int minZ, int width, int height, int[] stamp)
            {
                if (width <= 0 || height <= 0 || (long)width * height > MaxCells)
                {
                    this.width = this.height = 0;
                    return false;
                }
                if (minX == this.minX && minZ == this.minZ && width == this.width && height == this.height && Same(stamp)) return true;
                int cells = width * height;
                if (known.Length < cells)
                {
                    known = new ushort[cells];
                    terrain = new TerrainDef[cells];
                }
                else
                {
                    Array.Clear(known, 0, cells);
                }
                this.minX = minX;
                this.minZ = minZ;
                this.width = width;
                this.height = height;
                this.stamp = (int[])stamp.Clone();
                return true;
            }

            private bool Same(int[] other)
            {
                if (other.Length != stamp.Length) return false;
                for (int i = 0; i < other.Length; i++)
                    if (other[i] != stamp[i]) return false;
                return true;
            }

            internal int Slot(int x, int z)
            {
                x -= minX;
                z -= minZ;
                return (uint)x < (uint)width && (uint)z < (uint)height ? z * width + x : -1;
            }

            internal ushort Known(int slot) => known[slot];

            internal void Keep(int slot, ushort bits) => known[slot] |= bits;

            internal TerrainDef Terrain(int slot) => terrain[slot];

            internal void Keep(int slot, TerrainDef shown)
            {
                terrain[slot] = shown;
                known[slot] |= TerrainAsked;
            }

            internal bool Unfilled(CellRect r, out CellRect missing)
            {
                int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
                for (int z = r.minZ; z <= r.maxZ; z++)
                {
                    int row = (z - minZ) * width - minX;
                    for (int x = r.minX; x <= r.maxX; x++)
                    {
                        if ((known[row + x] & Filled) != 0) continue;
                        if (x < x0) x0 = x;
                        if (x > x1) x1 = x;
                        if (z < z0) z0 = z;
                        z1 = z;
                    }
                }
                bool any = x1 >= x0;
                missing = any ? CellRect.FromLimits(x0, z0, x1, z1) : default;
                return any;
            }

            internal bool Covers(CellRect r) =>
                r.Width > 0 && r.Height > 0 && r.minX >= minX && r.minZ >= minZ && r.maxX < minX + width && r.maxZ < minZ + height;

            internal bool KeptRoof(int slot, out RoofDef roof)
            {
                ushort bits = known[slot];
                roof = (bits & RoofDefAsked) != 0 ? roofDefs[(bits >> RoofShift) & RoofMask] : null;
                return (bits & RoofDefAsked) != 0;
            }

            internal bool KeepRoof(int slot, RoofDef roof)
            {
                int code = 0;
                if (roof != null)
                {
                    code = Array.IndexOf(roofDefs, roof, 1, roofCount - 1);
                    if (code < 0)
                    {
                        if (roofCount > RoofMask) return false;
                        code = roofCount++;
                        roofDefs[code] = roof;
                    }
                }
                known[slot] |= (ushort)(RoofDefAsked | code << RoofShift);
                return true;
            }
        }

        private static readonly ConditionalWeakTable<Map, Memo> memos = new ConditionalWeakTable<Map, Memo>();

        private static readonly string[] MemoChannels = { "space.outside", "terrain.top", "surface.rock", "surface.roof", "surface.fogged" };

        public static void ScanPrefix(Map __0)
        {
            Ctx k = Current;
            if (k == null || k.Map != __0 || k.Scan != null) return;
            int[] stamp = scanStamp ??= new int[MemoChannels.Length];
            for (int i = 0; i < stamp.Length; i++) stamp[i] = HorizonInfo.Revision(__0, MemoChannels[i]);
            Memo memo = memos.GetValue(__0, _ => new Memo());
            if (memo.Start(-k.L, -k.L, k.W + 2 * k.L, k.H + 2 * k.L, stamp)) k.Scan = memo;
        }

        public static Exception ScanFinalizer(Exception __exception)
        {
            Ctx k = Current;
            if (k != null) k.Scan = null;
            return __exception;
        }

        private static Func<TerrainDef, bool> qwIsOcean, qwIsLand;

        private static readonly string[] SeaChannels = { "space.outside", "terrain.top" };
        private static readonly string[] SeepChannels = { "space.outside", "surface.roof", "surface.fogged", "surface.rock" };
        private static readonly int[] seaStamp = new int[2], seepStamp = new int[4];
        private static readonly ConditionalWeakTable<Map, Lookout> seaLooks = new ConditionalWeakTable<Map, Lookout>();
        private static readonly ConditionalWeakTable<Map, Lookout> seepLooks = new ConditionalWeakTable<Map, Lookout>();
        private const int BlockCells = Lookout.Block * Lookout.Block;
        private static readonly float[] lookDrawn = new float[BlockCells], lookRoof = new float[BlockCells],
            lookFog = new float[BlockCells], lookRock = new float[BlockCells];
        private static readonly TerrainDef[] lookTerrain = new TerrainDef[BlockCells];
#if EH_DEV
        internal static int DevSurfAlone, DevDripsAlone, DevBlocksRead, DevShoreSlices, DevShoreFilled, DevShoreOpenSea, DevShoreCells;
#endif

        internal sealed class Lookout
        {
            internal const int Block = 16;
            internal const byte NotAsked = 0, Nothing = 1, Something = 2;

            private int minX, minZ, width, height, across;
            private int[] stamp = new int[0];
            private byte[] found = new byte[0];

            internal void Start(int minX, int minZ, int width, int height, int[] stamp)
            {
                if (minX == this.minX && minZ == this.minZ && width == this.width && height == this.height && Same(stamp)) return;
                width = Math.Max(width, 0);
                height = Math.Max(height, 0);
                across = (width + Block - 1) / Block;
                int blocks = across * ((height + Block - 1) / Block);
                if (found.Length < blocks) found = new byte[blocks];
                else Array.Clear(found, 0, blocks);
                this.minX = minX;
                this.minZ = minZ;
                this.width = width;
                this.height = height;
                if (this.stamp.Length != stamp.Length) this.stamp = new int[stamp.Length];
                Array.Copy(stamp, this.stamp, stamp.Length);
            }

            private bool Same(int[] other)
            {
                if (other.Length != stamp.Length) return false;
                for (int i = 0; i < other.Length; i++)
                    if (other[i] != stamp[i]) return false;
                return true;
            }

            internal bool Blocks(CellRect r, out int bx0, out int bz0, out int bx1, out int bz1)
            {
                bx0 = bz0 = 0;
                bx1 = bz1 = -1;
                if (r.Width <= 0 || r.Height <= 0 || r.minX < minX || r.minZ < minZ || r.maxX >= minX + width || r.maxZ >= minZ + height) return false;
                bx0 = (r.minX - minX) / Block;
                bz0 = (r.minZ - minZ) / Block;
                bx1 = (r.maxX - minX) / Block;
                bz1 = (r.maxZ - minZ) / Block;
                return true;
            }

            internal CellRect Cells(int bx, int bz) => CellRect.FromLimits(minX + bx * Block, minZ + bz * Block,
                Math.Min(minX + (bx + 1) * Block, minX + width) - 1, Math.Min(minZ + (bz + 1) * Block, minZ + height) - 1);

            internal byte Found(int bx, int bz) => found[bz * across + bx];

            internal void Keep(int bx, int bz, bool something) => found[bz * across + bx] = something ? Something : Nothing;
        }

        public static void SurfPrefix(Map __0, ref CellRect __1)
        {
            if (!Alone(__0, true)) EnterViewPrefix(__0, ref __1);
        }

        public static void DripsPrefix(Map __0, ref CellRect __1)
        {
            if (!Alone(__0, false)) EnterViewPrefix(__0, ref __1);
        }

        private static bool Alone(Map map, bool sea)
        {
            if (depth > 0) return false;
            try
            {
                Ctx k = Decide(map);
                if (k == null) return false;
                CellRect seen = HorizonView.ViewOf(map);
                if (seen.Width <= 0 || seen.Height <= 0) return false;
                CellRect scanned = Zone(k, Zone(k, seen.ExpandedBy(2)).ExpandedBy(8));
                string[] channels = sea ? SeaChannels : SeepChannels;
                int[] stamp = sea ? seaStamp : seepStamp;
                for (int i = 0; i < channels.Length; i++) stamp[i] = HorizonInfo.Revision(map, channels[i]);
                Lookout look = (sea ? seaLooks : seepLooks).GetValue(map, _ => new Lookout());
                look.Start(-k.L, -k.L, k.W + 2 * k.L, k.H + 2 * k.L, stamp);
                if (!look.Blocks(scanned, out int bx0, out int bz0, out int bx1, out int bz1)) return false;
                for (int bz = bz0; bz <= bz1; bz++)
                    for (int bx = bx0; bx <= bx1; bx++)
                    {
                        byte found = look.Found(bx, bz);
                        if (found == Lookout.NotAsked)
                        {
                            bool some = sea ? SeaIn(map, look.Cells(bx, bz)) : SeepIn(map, look.Cells(bx, bz));
                            look.Keep(bx, bz, some);
                            found = some ? Lookout.Something : Lookout.Nothing;
#if EH_DEV
                            DevBlocksRead++;
#endif
                        }
                        if (found == Lookout.Something) return false;
                    }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Quiet Wonders: looking outside for " + (sea ? "sea (surf)" : "cave roofs (cave drips)")
                    + " failed; that effect scans the zone as before. " + ex, sea ? 0x45485153 : 0x45485144);
                return false;
            }
#if EH_DEV
            if (sea) DevSurfAlone++;
            else DevDripsAlone++;
#endif
            depth++;
            ctx = null;
            return true;
        }

        private static bool SeaIn(Map map, CellRect r)
        {
            int n = r.Area;
            if (!HorizonWorld.Copy(map, "space.outside", r, lookDrawn)) return true;
            if (!AnyDrawn(n)) return false;
            if (!HorizonWorld.CopyTerrain(map, "terrain.top", r, lookTerrain)) return true;
            TerrainDef last = null;
            bool sea = false;
            for (int i = 0; i < n; i++)
            {
                if (lookDrawn[i] != 1f) continue;
                TerrainDef t = lookTerrain[i];
                if (t != last)
                {
                    last = t;
                    sea = t != null && qwIsOcean(t);
                }
                if (sea) return true;
            }
            return false;
        }

        private static bool SeepIn(Map map, CellRect r)
        {
            int n = r.Area;
            if (!HorizonWorld.Copy(map, "space.outside", r, lookDrawn)) return true;
            if (!AnyDrawn(n)) return false;
            if (!HorizonWorld.Copy(map, "surface.roof", r, lookRoof)) return true;
            bool roofed = false;
            for (int i = 0; i < n && !roofed; i++) roofed = lookDrawn[i] == 1f && lookRoof[i] >= 1f;
            if (!roofed) return false;
            if (!HorizonWorld.Copy(map, "surface.fogged", r, lookFog) || !HorizonWorld.Copy(map, "surface.rock", r, lookRock)) return true;
            for (int i = 0; i < n; i++)
                if (lookDrawn[i] == 1f && lookRoof[i] >= 1f && lookFog[i] == 0f && lookRock[i] == 0f) return true;
            return false;
        }

        private static bool AnyDrawn(int n)
        {
            for (int i = 0; i < n; i++)
                if (lookDrawn[i] == 1f) return true;
            return false;
        }

        private static Map shoreMap;
        private static int shoreX, shoreZ, shoreW, shoreH;
        private static TerrainDef[] shoreTerrain = new TerrainDef[0];
        private static byte[] shoreBits = new byte[0];
        internal const byte ShoreInBounds = 1, ShoreFogged = 2, ShoreLand = 4;
        private static bool shoreSkips;
        private static float[] fillDistance = new float[0], fillDrawn = new float[0], fillFog = new float[0];
        private static TerrainDef[] fillTop = new TerrainDef[0];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ShoreSlot(Map map, IntVec3 c)
        {
            if (map != shoreMap || map == null) return -1;
            int x = c.x - shoreX, z = c.z - shoreZ;
            return (uint)x < (uint)shoreW && (uint)z < (uint)shoreH ? z * shoreW + x : -1;
        }

        public static void ShorePrefix(Map __0, CellRect __1)
        {
            ScanPrefix(__0);
            Ctx k = Current;
            if (k == null || k.Map != __0 || k.Scan == null) return;
            try
            {
                Slice(k, Zone(k, __1.ExpandedBy(8)));
            }
            catch (Exception ex)
            {
                shoreMap = null;
                Log.ErrorOnce(IntegrationLog.Prefix + "Quiet Wonders: preparing its shore scan failed; the scan asks cell by cell. " + ex, 0x45485158);
            }
        }

        public static Exception ShoreFinalizer(Exception __exception)
        {
            shoreMap = null;
            return ScanFinalizer(__exception);
        }

        private static void Slice(Ctx k, CellRect r)
        {
            Memo memo = k.Scan;
            if (r.Width <= 0 || r.Height <= 0) return;
            CellRect s = Zone(k, r.ExpandedBy(1));
            if (!memo.Covers(s) || !Fill(k, memo, s)) return;
            Map map = k.Map;
            int w = s.Width, h = s.Height, n = w * h;
            if (shoreBits.Length < n)
            {
                shoreBits = new byte[n];
                shoreTerrain = new TerrainDef[n];
            }
            TerrainGrid grid = map.terrainGrid;
            FogGrid fog = map.fogGrid;
            CellIndices cells = map.cellIndices;
            TerrainDef last = null;
            bool land = false;
            int i = 0;
            for (int z = s.minZ; z <= s.maxZ; z++)
                for (int x = s.minX; x <= s.maxX; x++, i++)
                {
                    int slot = memo.Slot(x, z);
                    ushort known = memo.Known(slot);
                    TerrainDef t;
                    int bits;
                    if ((known & Memo.IsPlayable) != 0)
                    {
                        int index = cells.CellToIndex(x, z);
                        t = grid.TerrainAt(index) ?? TerrainDefOf.Soil;
                        bits = ShoreInBounds | (fog.IsFogged(index) ? ShoreFogged : 0);
                    }
                    else
                    {
                        t = memo.Terrain(slot);
                        bits = ((known & Memo.IsInZone) != 0 ? ShoreInBounds : 0) | ((known & Memo.IsFogged) != 0 ? ShoreFogged : 0);
                    }
                    if (t != last)
                    {
                        last = t;
                        land = t != null && qwIsLand(t);
                    }
                    if (land && (bits & ShoreInBounds) != 0) bits |= ShoreLand;
                    shoreTerrain[i] = t;
                    shoreBits[i] = (byte)bits;
                }
            int openSea = shoreSkips ? OpenSea(shoreBits, w, h, r.minX - s.minX, r.minZ - s.minZ, r.Width, r.Height) : 0;
            shoreX = s.minX;
            shoreZ = s.minZ;
            shoreW = w;
            shoreH = h;
            shoreMap = map;
#if EH_DEV
            DevShoreSlices++;
            DevShoreOpenSea += openSea;
            DevShoreCells = n;
#endif
        }

        internal static int OpenSea(byte[] bits, int w, int h, int x0, int z0, int width, int height)
        {
            int marked = 0;
            for (int z = z0; z < z0 + height; z++)
            {
                int south = Math.Max(z - 1, 0), north = Math.Min(z + 1, h - 1);
                for (int x = x0; x < x0 + width; x++)
                {
                    int i = z * w + x;
                    if ((bits[i] & (ShoreLand | ShoreFogged)) != 0) continue;
                    int west = Math.Max(x - 1, 0), east = Math.Min(x + 1, w - 1);
                    bool land = false;
                    for (int zz = south; zz <= north && !land; zz++)
                    {
                        int row = zz * w;
                        for (int xx = west; xx <= east; xx++)
                        {
                            if ((bits[row + xx] & ShoreLand) == 0) continue;
                            land = true;
                            break;
                        }
                    }
                    if (land) continue;
                    bits[i] |= ShoreFogged;
                    marked++;
                }
            }
            return marked;
        }

        private static bool Fill(Ctx k, Memo memo, CellRect r)
        {
            if (!memo.Unfilled(r, out CellRect m)) return true;
            Map map = k.Map;
            int n = m.Area;
            if (fillDistance.Length < n) fillDistance = new float[n];
            if (!HorizonWorld.Copy(map, "space.distance", m, fillDistance)) return false;
            int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue, i = 0;
            for (int z = m.minZ; z <= m.maxZ; z++)
                for (int x = m.minX; x <= m.maxX; x++, i++)
                {
                    if (fillDistance[i] == 0f) continue;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (z < z0) z0 = z;
                    z1 = z;
                }
            CellRect o = x1 >= x0 ? CellRect.FromLimits(x0, z0, x1, z1) : default;
            if (x1 >= x0)
            {
                int on = o.Area;
                if (fillDrawn.Length < on)
                {
                    fillDrawn = new float[on];
                    fillFog = new float[on];
                    fillTop = new TerrainDef[on];
                }
                if (!HorizonWorld.Copy(map, "space.outside", o, fillDrawn) || !HorizonWorld.Copy(map, "surface.fogged", o, fillFog)
                    || !HorizonWorld.CopyTerrain(map, "terrain.top", o, fillTop)) return false;
            }
            i = 0;
            for (int z = m.minZ; z <= m.maxZ; z++)
                for (int x = m.minX; x <= m.maxX; x++, i++)
                {
                    int slot = memo.Slot(x, z);
                    if (slot < 0 || (memo.Known(slot) & Memo.Filled) != 0) continue;
                    float distance = fillDistance[i];
                    if (distance == 0f)
                    {
                        memo.Keep(slot, (ushort)(Memo.SideAsked | Memo.IsPlayable | Memo.Filled));
                        continue;
                    }
                    int j = (z - o.minZ) * o.Width + (x - o.minX);
                    var c = new IntVec3(x, 0, z);
                    int zone = ZoneFrom(fillDrawn[j] == 1f, distance, k.L);
                    bool inZone = zone > 0 || zone < 0 && Reach(k, c) <= k.L;
                    bool fogged = !inZone || fillFog[j] == 1f;
                    memo.Keep(slot, (ushort)(Memo.SideAsked | Memo.ZoneAsked | Memo.FogAsked | Memo.Filled
                        | (inZone ? Memo.IsInZone : 0) | (fogged ? Memo.IsFogged : 0)));
                    if ((memo.Known(slot) & Memo.TerrainAsked) == 0) memo.Keep(slot, fillTop[j] ?? AskTerrain(k, c));
#if EH_DEV
                    DevShoreFilled++;
#endif
                }
            return true;
        }

        internal static int ZoneFrom(bool drawn, float distance, int l)
        {
            if (!drawn || !(distance > 0f)) return 0;
            if (distance <= l) return 1;
            return distance <= l * 1.4143f ? -1 : 0;
        }

        private static bool Kept(Ctx k, IntVec3 c, ushort asked, ushort yes, out bool answer, out int slot)
        {
            Memo memo = k.Scan;
            slot = memo == null ? -1 : memo.Slot(c.x, c.z);
            if (slot >= 0)
            {
                ushort known = memo.Known(slot);
                if ((known & asked) != 0)
                {
                    answer = (known & yes) != 0;
                    return true;
                }
            }
            answer = false;
            return false;
        }

        private static bool Keep(Ctx k, int slot, ushort asked, ushort yes, bool answer)
        {
            if (slot >= 0) k.Scan.Keep(slot, answer ? (ushort)(asked | yes) : asked);
            return answer;
        }

        private static bool Outside(Ctx k, IntVec3 c) =>
            Kept(k, c, Memo.SideAsked, Memo.IsPlayable, out bool playable, out int slot)
                ? !playable
                : !Keep(k, slot, Memo.SideAsked, Memo.IsPlayable, HorizonSpace.IsPlayable(k.Map, c));

        private static bool Off(IntVec3 c, Map map, out Ctx k)
        {
            k = Current;
            return k != null && map == k.Map && Outside(k, c);
        }

        private static bool InZone(Ctx k, IntVec3 c) =>
            Kept(k, c, Memo.ZoneAsked, Memo.IsInZone, out bool inZone, out int slot) ? inZone : Keep(k, slot, Memo.ZoneAsked, Memo.IsInZone, AskZone(k, c));

        private static bool AskZone(Ctx k, IntVec3 c)
        {
            if (c.x < -k.L || c.z < -k.L || c.x >= k.W + k.L || c.z >= k.H + k.L) return false;
            if (!HorizonSpace.IsOutside(k.Map, c)) return false;
            return Reach(k, c) <= k.L;
        }

        private static TerrainDef TerrainOut(Ctx k, IntVec3 c)
        {
            Memo memo = k.Scan;
            int slot = memo == null ? -1 : memo.Slot(c.x, c.z);
            if (slot < 0) return AskTerrain(k, c);
            if ((memo.Known(slot) & Memo.TerrainAsked) != 0) return memo.Terrain(slot);
            TerrainDef shown = AskTerrain(k, c);
            memo.Keep(slot, shown);
            return shown;
        }

        private static TerrainDef AskTerrain(Ctx k, IntVec3 c)
        {
            TerrainDef t = HorizonWorld.TerrainAt(k.Map, c);
            if (t != null) return t;
            return k.Map.terrainGrid.BaseTerrainAt(HorizonSpace.NearestPlayable(k.Map, c)) ?? TerrainDefOf.Soil;
        }

        private static bool Rock(Ctx k, IntVec3 c) => HorizonWorld.RockAt(k.Map, c) != null;

        public static bool W_InBounds(IntVec3 c, Map map)
        {
            int shore = ShoreSlot(map, c);
            if (shore >= 0) return (shoreBits[shore] & ShoreInBounds) != 0;
            Ctx k = Current;
            if (k == null || map != k.Map)
            {
                if (hasPlain && map == decidedMap && plain.Contains(c) && decidedFrame == Time.frameCount) return true;
                return HorizonSpace.IsPlayable(map, c);
            }
            Memo memo = k.Scan;
            int slot = memo == null ? -1 : memo.Slot(c.x, c.z);
            if (slot >= 0)
            {
                ushort known = memo.Known(slot);
                if ((known & Memo.IsPlayable) != 0) return true;
                if ((known & Memo.SideAsked) != 0 && (known & Memo.ZoneAsked) != 0) return (known & Memo.IsInZone) != 0;
            }
            return !Outside(k, c) || InZone(k, c);
        }

        public static bool W_Fogged(IntVec3 c, Map map)
        {
            int shore = ShoreSlot(map, c);
            if (shore >= 0) return (shoreBits[shore] & ShoreFogged) != 0;
            return Off(c, map, out Ctx k) ? FoggedOut(k, c) : c.Fogged(map);
        }

        private static bool FoggedOut(Ctx k, IntVec3 c) =>
            Kept(k, c, Memo.FogAsked, Memo.IsFogged, out bool fogged, out int slot)
                ? fogged
                : Keep(k, slot, Memo.FogAsked, Memo.IsFogged, !InZone(k, c) || HorizonWorld.FoggedAt(k.Map, c));

        public static bool W_Roofed(IntVec3 c, Map map) => Off(c, map, out Ctx k) ? RoofedOut(k, c) : c.Roofed(map);

        private static bool RoofedOut(Ctx k, IntVec3 c) =>
            Kept(k, c, Memo.RoofAsked, Memo.IsRoofed, out bool roofed, out int slot)
                ? roofed
                : Keep(k, slot, Memo.RoofAsked, Memo.IsRoofed, !InZone(k, c) || Rock(k, c) || HorizonWorld.RoofAt(k.Map, c) != null);

        public static RoofDef W_GetRoof(IntVec3 c, Map map) => Off(c, map, out Ctx k) ? RoofOut(k, c) : c.GetRoof(map);

        private static RoofDef RoofOut(Ctx k, IntVec3 c)
        {
            Memo memo = k.Scan;
            int slot = memo == null ? -1 : memo.Slot(c.x, c.z);
            if (slot >= 0 && memo.KeptRoof(slot, out RoofDef kept)) return kept;
            RoofDef roof = HorizonWorld.RoofAt(k.Map, c);
            if (slot >= 0) memo.KeepRoof(slot, roof);
            return roof;
        }

        public static float W_GetTemperature(IntVec3 c, Map map) => Off(c, map, out Ctx k) ? k.Map.mapTemperature.OutdoorTemp : c.GetTemperature(map);

        public static bool W_AreaItem(Area area, IntVec3 c) => !Off(c, area.Map, out _) && area[c];

        public static bool W_Impassable(IntVec3 c, Map map)
        {
            if (!Off(c, map, out Ctx k)) return c.Impassable(map);
            if (!InZone(k, c)) return true;
            return Rock(k, c) || BlocksOut(false, HorizonWorld.PlantAt(k.Map, c)?.def);
        }

        internal static bool BlocksOut(bool rock, ThingDef plant) => rock || plant != null && plant.passability == Traversability.Impassable;

        public static TerrainDef W_GetTerrain(IntVec3 c, Map map)
        {
            int shore = ShoreSlot(map, c);
            if (shore >= 0) return shoreTerrain[shore];
            Ctx k = Current;
            if (k == null || map != k.Map) return c.GetTerrain(map);
            Memo memo = k.Scan;
            int slot = memo == null ? -1 : memo.Slot(c.x, c.z);
            if (slot >= 0)
            {
                ushort known = memo.Known(slot);
                if ((known & Memo.IsPlayable) != 0) return c.GetTerrain(map);
                if ((known & Memo.TerrainAsked) != 0) return memo.Terrain(slot);
            }
            return Outside(k, c) ? TerrainOut(k, c) : c.GetTerrain(map);
        }

        internal const int WetFadeCells = 6;

        public static float W_WetFrom(IntVec3 c, Map map)
        {
            float from = qwWetFrom(c, map);
            if (!Off(c, map, out Ctx k)) return from;
            return WetFromOutside(from, Reach(k, c), k.L);
        }

        internal static float WetFromOutside(float from, int reach, int zone)
        {
            float keep = (zone - reach + 1f) / (WetFadeCells + 1f);
            if (keep >= 1f) return from;
            float share = Mathf.InverseLerp(0.05f, 0.40f, from);
            return share < keep ? from : float.PositiveInfinity;
        }

        private static int Reach(Ctx k, IntVec3 c)
        {
            IntVec3 near = HorizonSpace.NearestPlayable(k.Map, c);
            return Math.Max(Math.Abs(c.x - near.x), Math.Abs(c.z - near.z));
        }

        public static Building W_GetEdifice(IntVec3 c, Map map) => Off(c, map, out _) ? null : c.GetEdifice(map);

        public static Plant W_GetPlant(IntVec3 c, Map map) => Off(c, map, out Ctx k) ? PlantOut(k, c) : c.GetPlant(map);

        private static Plant PlantOut(Ctx k, IntVec3 c) => InZone(k, c) ? HorizonWorld.PlantAt(k.Map, c) : null;

        public static TerrainDef W_BaseTerrainAt(TerrainGrid grid, IntVec3 c)
        {
            Ctx k = Current;
            if (k != null && grid == k.Map.terrainGrid && Outside(k, c)) return TerrainOut(k, c);
            return grid.BaseTerrainAt(c);
        }

        public static float W_GroundGlowAt(GlowGrid grid, IntVec3 c, bool ignoreCavePlants, bool ignoreSky)
        {
            Ctx k = Current;
            if (k != null && grid == k.Map.glowGrid && Outside(k, c))
            {
                return ignoreSky ? 0f : k.Map.skyManager.CurSkyGlow;
            }
            return grid.GroundGlowAt(c, ignoreCavePlants, ignoreSky);
        }

        public static Vector3 W_GetWaterMovement(WaterInfo info, Vector3 at)
        {
            Ctx k = Current;
            IntVec3 c = at.ToIntVec3();
            if (k != null && info == k.Map.waterInfo && Outside(k, c)) return FlowOut(k, c);
            return info.GetWaterMovement(at);
        }

        public static CellRect W_Clip(ref CellRect rect, Map map)
        {
            Ctx k = Current;
            if (k != null && map == k.Map) return Zone(k, rect);
            FieldShape shape = FieldShape.Of(map);
            rect.minX = Math.Max(rect.minX, 0);
            rect.minZ = Math.Max(rect.minZ, 0);
            rect.maxX = Math.Min(rect.maxX, shape.W - 1);
            rect.maxZ = Math.Min(rect.maxZ, shape.H - 1);
            return rect;
        }

        public static CellRect W_ViewRect()
        {
            Ctx k = Current;
            if (k != null)
            {
                CellRect seen = HorizonView.ViewOf(k.Map);
                if (seen.Width > 0 && seen.Height > 0) return seen;
            }
            return qwViewRect();
        }

#if EH_DEV
        internal static int DevLiftCalls, DevLiftCtx, DevLiftOurs, DevLiftRaised, DevSeenCalls, DevSeenOurs, DevWidened;
        internal static CellRect DevLastWidened;
        internal static int DevLiftMinZ = int.MaxValue, DevLiftMaxZ = int.MinValue;
        internal static bool DevOff;
#endif

        public static bool SeenPrefix(Map __0, IntVec3 __1, ref bool __result)
        {
#if EH_DEV
            DevSeenCalls++;
#endif
            Ctx k = Current;
            if (k == null || k.Drop == 0 || __0 != k.Map || !Outside(k, __1)) return true;
            __result = InZone(k, __1);
#if EH_DEV
            DevSeenOurs++;
#endif
            return false;
        }

        public static bool LiftPrefix(Map __0, ref Vector3 __1, ref bool __result)
        {
#if EH_DEV
            DevLiftCalls++;
            if (Current != null) DevLiftCtx++;
#endif
            Ctx k = Current;
            if (k == null || k.Drop == 0 || __0 != k.Map) return true;
            IntVec3 c = __1.ToIntVec3();
            if (!Outside(k, c)) return true;
            __result = InZone(k, c);
            if (__result) __1.z += k.Drop;
#if EH_DEV
            DevLiftOurs++;
            if (__result)
            {
                DevLiftRaised++;
                int z = Mathf.FloorToInt(__1.z);
                if (z < DevLiftMinZ) DevLiftMinZ = z;
                if (z > DevLiftMaxZ) DevLiftMaxZ = z;
            }
#endif
            return false;
        }

        public static void FleckPrefix(Map __0, Vector3 __2, out bool __state)
        {
            __state = false;
            Ctx k = Current;
            if (k == null || __0 != k.Map || !Outside(k, new IntVec3(Mathf.FloorToInt(__2.x), 0, Mathf.FloorToInt(__2.z)))) return;
            IntegrationFlecks.Outside++;
            __state = true;
        }

        public static Exception FleckFinalizer(Exception __exception, bool __state)
        {
            if (__state && IntegrationFlecks.Outside > 0) IntegrationFlecks.Outside--;
            return __exception;
        }

        private static Vector3 FlowOut(Ctx k, IntVec3 c) => HorizonWorld.WaterFlowAt(k.Map, c);

        public static float W_SnowDepth(SnowGrid grid, IntVec3 c)
        {
            Ctx k = Current;
            if (k != null && grid == k.Map.snowGrid && Outside(k, c)) return SnowOut(HorizonWorld.Value(k.Map, "surface.snow", c));
            return grid.GetDepth(c);
        }

        internal static float SnowOut(float shown) => float.IsNaN(shown) ? 0f : shown;

        public static bool W_Standable(IntVec3 c, Map map) => Off(c, map, out Ctx k) ? StandableOut(k, c) : c.Standable(map);

        private static bool StandableOut(Ctx k, IntVec3 c) =>
            Kept(k, c, Memo.StandAsked, Memo.CanStand, out bool stands, out int slot)
                ? stands
                : Keep(k, slot, Memo.StandAsked, Memo.CanStand,
                    InZone(k, c) && StandsOut(Rock(k, c), TerrainOut(k, c), HorizonWorld.PlantAt(k.Map, c)?.def));

        internal static bool StandsOut(bool rock, TerrainDef shown, ThingDef plant) =>
            !rock && shown != null && shown.passability != Traversability.Impassable && (plant == null || plant.passability == Traversability.Standable);

        public static int W_CellToIndex(in CellIndices indices, IntVec3 c) => OffIndex(indices.SizeX, indices.SizeZ, c) ?? indices.CellToIndex(c);

        internal static int? OffIndex(int sizeX, int sizeZ, IntVec3 c)
        {
            if (c.x >= 0 && c.z >= 0 && c.x < sizeX && c.z < sizeZ) return null;
            return sizeX * sizeZ + (((c.z + 2048) & 0xFFF) << 12 | ((c.x + 2048) & 0xFFF));
        }

        public static WaterBody W_WaterBody(IntVec3 c, Map map) => Off(c, map, out _) ? null : c.GetWaterBody(map);
    }
}
