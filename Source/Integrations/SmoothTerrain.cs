using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_SmoothTerrain
    {
        private const string Owner = "smoothterrain", Step = Owner + ".strips", Ground = "terrain.surface", Ours = "replaced:" + Owner;

        internal const int Reach = 6;

        internal static string Detail { get; private set; } = "off: not set up";
        internal static bool On { get; private set; }
        private static bool broken, shoreBroken;
        private static string shoreProblem = "not set up";

        private static Func<bool> shaderActive, rimIrisActive;
        private static FieldInfo smoothableField, seeThroughField;
        private static FieldInfo terrainsField, keysField, inBoundsField, coversFloorField, foundationField, snowDefsField, hardEdgesField;
        private static Type watergenType;
        private static AccessTools.FieldRef<SectionLayer, Section> layerSection;
        private static AccessTools.FieldRef<MapDrawer, Section[,]> drawerSections;

        private static readonly StepResult<SmoothTerrainGround> grounds = new StepResult<SmoothTerrainGround>();

        internal sealed class Members
        {
            internal MethodInfo ReadCells, VanillaCell, Quad, RedrawMaps, TerrainRegenerate;
            internal MethodInfo ShoreRedraw, ShoreEvaluate;
            internal string ShoreProblem;
        }

        internal static bool ShoreSnowOn { get; private set; }

        internal static string Enable(Harmony harmony)
        {
            On = false;
            string problem;
            try
            {
                problem = Bind(out Members m);
                if (problem == null)
                {
                    harmony.Patch(m.ReadCells, postfix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(ReadCellsPostfix)));
                    harmony.Patch(m.VanillaCell, prefix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(VanillaCellPrefix)));
                    harmony.Patch(m.Quad, prefix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(QuadPrefix)));
                    harmony.Patch(m.RedrawMaps, postfix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(RedrawMapsPostfix)));
                    harmony.Patch(m.TerrainRegenerate, prefix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(GuardPrefix)) { priority = Priority.Last },
                        finalizer: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(GuardFinalizer)));
                    ShoreSnowOn = false;
                    if (m.ShoreProblem == null)
                    {
                        harmony.Patch(m.ShoreRedraw, prefix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(ShoreRedrawPrefix)),
                            finalizer: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(ShoreRedrawFinalizer)));
                        harmony.Patch(m.ShoreEvaluate, prefix: new HarmonyMethod(typeof(Compat_SmoothTerrain), nameof(ShoreEvaluatePrefix)));
                        ShoreSnowOn = true;
                    }
                    if (!HorizonExtensions.RegisterLayer(Owner, typeof(SectionLayer_Terrain), null, WantedGround, joinMapEdge: true, callDrawLayer: false)
                        || !HorizonExtensions.RegisterLayer(Owner, watergenType, null, WantedDepth, joinMapEdge: true, callDrawLayer: true)
                        || !HorizonExtensions.RegisterBuildStep(Owner, Step, BuildSteps,
                            new[] { "terrain.top", "terrain.base", "surface.polluted", "surface.frozen", "water.covered" })
                        || !HorizonExtensions.Replace(Owner, Ground))
                        problem = "registration refused";
                    else
                    {
                        HorizonInfo.Observe(Owner, Changed);
                        if (ShoreSnowOn && !HorizonExtensions.RegisterDraw(Owner, "before", MarkEdgeSnow))
                        {
                            ShoreSnowOn = false;
                            shoreProblem = "its draw callback was refused";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Smooth Terrain outside the map could not be set up and stays off. " + ex);
                problem = "setup failed: " + ex.GetType().Name;
            }
            if (problem != null)
            {
                Detail = "off: " + problem;
                return problem;
            }
            broken = shoreBroken = false;
            On = true;
            Detail = "on: in its shader mode Smooth Terrain draws the outside ground and water depth where there is something to smooth; elsewhere Endless Horizon";
            HorizonInfo.Report(Owner, "outside", Detail);
            HorizonInfo.Report(Owner, "shoreline snow", ShoreSnowOn ? "on: at the edge it reads the outside's snow" : "off: " + shoreProblem);
            return null;
        }

        internal static string Bind(out Members m)
        {
            m = new Members();
            Type shader = AccessTools.TypeByName("ChaoticEnrico.SmoothTerrain.ShaderTerrain");
            Type mod = AccessTools.TypeByName("ChaoticEnrico.SmoothTerrain.SmoothTerrainMod");
            Type iris = AccessTools.TypeByName("ChaoticEnrico.SmoothTerrain.RimIrisWaterEffects");
            Type patch = AccessTools.TypeByName("ChaoticEnrico.SmoothTerrain.SectionLayer_Terrain_Regenerate_Patch");
            Type scratch = shader != null ? AccessTools.Inner(shader, "Scratch") : null;
            if (shader == null || mod == null || iris == null || patch == null || scratch == null) return "Smooth Terrain types not found";

            MethodInfo own = AccessTools.Method(patch, "Prefix");
            MethodInfo tryRegenerate = AccessTools.Method(shader, "TryRegenerate", new[] { typeof(SectionLayer_Terrain), typeof(Section) });
            if (own == null || own.ReturnType != typeof(bool) || tryRegenerate == null || !tryRegenerate.IsStatic || tryRegenerate.ReturnType != typeof(bool))
                return "Smooth Terrain's terrain prefix changed";
            m.TerrainRegenerate = AccessTools.DeclaredMethod(typeof(SectionLayer_Terrain), "Regenerate", Type.EmptyTypes);
            watergenType = AccessTools.TypeByName("Verse.SectionLayer_Watergen");
            if (m.TerrainRegenerate == null || watergenType == null || !typeof(SectionLayer_Terrain).IsAssignableFrom(watergenType)
                || watergenType.GetConstructor(new[] { typeof(Section) }) == null || AccessTools.DeclaredMethod(watergenType, "Regenerate", Type.EmptyTypes) != null)
                return "SectionLayer_Watergen changed";

            m.ReadCells = AccessTools.Method(shader, "ReadCells", new[] { scratch, typeof(Section), typeof(bool) });
            if (m.ReadCells == null || !m.ReadCells.IsStatic || !Named(m.ReadCells, "s", "section", "loadMaterials")) return "ShaderTerrain.ReadCells changed";
            if (WindowProblem(m.ReadCells) is string window) return window;
            FieldInfo radius = AccessTools.Field(shader, "DependencyRadius");
            if (radius == null || !radius.IsLiteral || !(radius.GetRawConstantValue() is int r) || r != Reach) return "Smooth Terrain's reach changed";
            m.VanillaCell = AccessTools.Method(shader, "DrawVanillaCell");
            if (m.VanillaCell == null || !Has(m.VanillaCell, "s", scratch) || !Has(m.VanillaCell, "x", typeof(int)) || !Has(m.VanillaCell, "z", typeof(int))
                || !Has(m.VanillaCell, "w", typeof(int)))
                return "ShaderTerrain.DrawVanillaCell changed";
            m.Quad = AccessTools.Method(shader, "DrawQuad", new[] { typeof(SectionLayer_Terrain), typeof(CellTerrain), typeof(IntVec3), typeof(float) });
            if (m.Quad == null || !Has(m.Quad, "terrain", typeof(CellTerrain))) return "ShaderTerrain.DrawQuad changed";
            m.RedrawMaps = AccessTools.Method(shader, "RedrawLoadedMaps", Type.EmptyTypes);
            if (m.RedrawMaps == null || !m.RedrawMaps.IsStatic) return "ShaderTerrain.RedrawLoadedMaps missing";
            shoreProblem = m.ShoreProblem = ShoreBind(shader, m);

            smoothableField = AccessTools.Field(shader, "smoothable");
            seeThroughField = AccessTools.Field(shader, "seeThrough");
            if (smoothableField?.FieldType != typeof(bool[]) || !smoothableField.IsStatic || seeThroughField?.FieldType != typeof(bool[]) || !seeThroughField.IsStatic)
                return "ShaderTerrain's terrain table changed";
            terrainsField = Field(scratch, "terrains", typeof(CellTerrain[]));
            snowDefsField = Field(scratch, "snowDefs", typeof(TerrainDef[]));
            keysField = Field(scratch, "keys", typeof(int[]));
            inBoundsField = Field(scratch, "inBounds", typeof(bool[]));
            coversFloorField = Field(scratch, "coversFloor", typeof(bool[]));
            foundationField = Field(scratch, "foundation", typeof(bool[]));
            hardEdgesField = AccessTools.Field(scratch, "hardEdges");
            if (terrainsField == null || snowDefsField == null || keysField == null || inBoundsField == null || coversFloorField == null
                || foundationField == null || hardEdgesField == null || hardEdgesField.FieldType.IsValueType)
                return "ShaderTerrain's scratch changed";

            MethodInfo active = AccessTools.PropertyGetter(mod, "ShaderActive"), irisActive = AccessTools.PropertyGetter(iris, "Active");
            if (active == null || !active.IsStatic || active.ReturnType != typeof(bool) || irisActive == null || !irisActive.IsStatic || irisActive.ReturnType != typeof(bool))
                return "Smooth Terrain's mode switch changed";
            shaderActive = (Func<bool>)active.CreateDelegate(typeof(Func<bool>));
            rimIrisActive = (Func<bool>)irisActive.CreateDelegate(typeof(Func<bool>));
            layerSection = AccessTools.FieldRefAccess<SectionLayer, Section>("section");
            drawerSections = AccessTools.FieldRefAccess<MapDrawer, Section[,]>("sections");
            return null;
        }

        private static string ShoreBind(Type shader, Members m)
        {
            m.ShoreRedraw = AccessTools.Method(shader, "RedrawShoreSnow", new[] { typeof(SectionLayer_Snow), typeof(Section) });
            if (m.ShoreRedraw == null || !m.ShoreRedraw.IsStatic || !Named(m.ShoreRedraw, "layer", "section")) return "ShaderTerrain.RedrawShoreSnow changed";
            Type shore = AccessTools.TypeByName("ChaoticEnrico.SmoothTerrain.ShoreSnow");
            m.ShoreEvaluate = shore == null ? null : AccessTools.Method(shore, "Evaluate", new[] { typeof(float[]), typeof(float[]), typeof(float[]), typeof(float[]) });
            if (m.ShoreEvaluate == null || m.ShoreEvaluate.IsStatic || !Named(m.ShoreEvaluate, "depth", "polluted", "opacity", "pollution"))
                return "ShoreSnow.Evaluate changed";
            FieldInfo margin = AccessTools.Field(shore, "Margin");
            if (margin == null || !margin.IsLiteral || !(margin.GetRawConstantValue() is int r) || r != ShoreMargin) return "ShoreSnow.Margin changed";
            bool reads = false, evaluates = false;
            foreach (CodeInstruction i in PatchProcessor.GetOriginalInstructions(m.ShoreRedraw))
            {
                if (i.operand is MethodInfo called && called.Name == "ReadCells") reads = true;
                if (reads && i.operand is MethodInfo get && get.Name == "GetDepth" && get.DeclaringType == typeof(SnowGrid)) evaluates = true;
                if (evaluates && i.operand is MethodInfo e && e == m.ShoreEvaluate) return null;
            }
            return "ShaderTerrain.RedrawShoreSnow reads the snow differently";
        }

        private static FieldInfo Field(Type type, string name, Type shape)
        {
            FieldInfo f = AccessTools.Field(type, name);
            return f != null && !f.IsStatic && f.FieldType == shape ? f : null;
        }

        private static bool Named(MethodInfo method, params string[] names)
        {
            ParameterInfo[] p = method.GetParameters();
            if (p.Length != names.Length) return false;
            for (int i = 0; i < p.Length; i++)
                if (p[i].Name != names[i]) return false;
            return true;
        }

        private static bool Has(MethodInfo method, string name, Type type) =>
            Array.Exists(method.GetParameters(), p => p.Name == name && p.ParameterType == type);

        internal static string WindowProblem(MethodInfo readCells)
        {
            int six = 0, twelve = 0;
            foreach (CodeInstruction i in PatchProcessor.GetOriginalInstructions(readCells))
            {
                if (i.opcode == OpCodes.Ldc_I4_6) six++;
                else if ((i.opcode == OpCodes.Ldc_I4_S || i.opcode == OpCodes.Ldc_I4) && Convert.ToInt32(i.operand) == 12) twelve++;
            }
            return six >= 2 && twelve >= 2 ? null : "ShaderTerrain.ReadCells reads another window";
        }

        private static bool Presenting() => On && !broken && shaderActive() && !rimIrisActive()
            && HorizonExtensions.StateOf(Owner) == "active" && HorizonExtensions.StateOf(Ground) == Ours;

        private static bool TakenOver(string id) => HorizonExtensions.StateOf(id).StartsWith("replaced:", StringComparison.Ordinal);

        private static bool[] Smoothable => (bool[])smoothableField.GetValue(null);
        private static bool[] SeeThrough => (bool[])seeThroughField.GetValue(null);

        private static IEnumerable<bool> BuildSteps(Map map)
        {
            if (!Presenting())
            {
                grounds.Made(map, null);
                yield break;
            }
            var g = new SmoothTerrainGround(HorizonSpace.Bounds(map));
            foreach (bool step in g.ReadSteps(map)) yield return step;
            grounds.Made(map, g);
        }

        private static void Changed(Map map, string id, CellRect area)
        {
            if (id == Step)
            {
                grounds.Shown(map);
                SmoothTerrainGround g = grounds.Current(map);
                HorizonInfo.Report(Owner, "strips", g == null ? "none" : g.Strips + " drawn by Smooth Terrain");
                RedrawEdgeSnow(map, true);
            }
            else if (id == "disposed")
            {
                grounds.Disposed(map);
                shoreSections.Remove(map);
                if (edgeQueues.TryGetValue(map, out EdgeQueue q))
                {
                    queued -= q.Count;
                    edgeQueues.Remove(map);
                }
            }
            else if (id == "surface.snow") RedrawEdgeSnow(map, false);
        }

        private static bool WantedGround(Map map, CellRect rect) => Wanted(map, rect, false);

        private static bool WantedDepth(Map map, CellRect rect) => Wanted(map, rect, true);

        private static bool Wanted(Map map, CellRect rect, bool depth)
        {
            if (!Presenting()) return false;
            SmoothTerrainGround g = grounds.Building(map);
            if (g == null) return false;
            if (g.Any(rect, SmoothTerrainGround.Playable)) return HorizonInfo.IsActive(map) && g.Any(rect.ExpandedBy(Reach), SmoothTerrainGround.Covered);
            if (!g.Decided.TryGetValue(rect, out byte d))
            {
                bool made = g.Decide(rect, Reach, Smoothable, SeeThrough, TakenOver("water.surface"), out bool water);
                d = (byte)((made ? 1 : 0) | (water ? 2 : 0));
                g.Decided[rect] = d;
                if (made)
                {
                    g.MarkCovered(rect);
                    g.Strips++;
                }
            }
            return depth ? d == 3 && !TakenOver("water.depth") : (d & 1) != 0;
        }

        private static CellTerrain[] stripCells;

        private static bool StripOf(Map map, Section section, out bool own)
        {
            own = OwnSection(map, section);
            return !own && HorizonInfo.IsBuilding(map);
        }

        private static bool OwnSection(Map map, Section section)
        {
            Section[,] own = map.mapDrawer == null ? null : drawerSections(map.mapDrawer);
            IntVec3 at = section.botLeft;
            if (own == null || at.x < 0 || at.z < 0) return false;
            int ix = at.x / Section.Size, iz = at.z / Section.Size;
            return ix < own.GetLength(0) && iz < own.GetLength(1) && own[ix, iz] == section;
        }

        public static void ReadCellsPostfix(object s, Section section, bool loadMaterials)
        {
            if (loadMaterials) stripCells = null;
            if (!On || broken || s == null || section?.map == null || !UnityData.IsInMainThread) return;
            Map map = section.map;
            bool strip = StripOf(map, section, out bool own);
            if (!strip && !own) return;
            try
            {
                if (strip) FillStrip(s, map, section.CellRect, loadMaterials);
                else if (!HorizonInfo.IsBuilding(map)) FillEdge(s, map, section, loadMaterials);
            }
            catch (Exception ex)
            {
                Break("filling Smooth Terrain's cells from the outside failed", ex);
                if (strip) throw;
            }
        }

        internal sealed class Cells
        {
            internal CellTerrain[] Terrains;
            internal int[] Keys;
            internal bool[] InBounds, CoversFloor, Foundation;
            internal TerrainDef[] SnowDefs;
        }

        internal static Cells Read(object s, bool loadMaterials, int n)
        {
            var c = new Cells
            {
                Terrains = (CellTerrain[])terrainsField.GetValue(s), Keys = (int[])keysField.GetValue(s), InBounds = (bool[])inBoundsField.GetValue(s),
                CoversFloor = (bool[])coversFloorField.GetValue(s), Foundation = (bool[])foundationField.GetValue(s),
                SnowDefs = loadMaterials ? null : (TerrainDef[])snowDefsField.GetValue(s),
            };
            if (c.Terrains == null || c.Keys == null || c.InBounds == null || c.CoversFloor == null || c.Foundation == null
                || c.Terrains.Length < n || c.Keys.Length < n || c.InBounds.Length < n || c.CoversFloor.Length < n || c.Foundation.Length < n
                || !loadMaterials && (c.SnowDefs == null || c.SnowDefs.Length < n))
                throw new InvalidOperationException("Smooth Terrain's scratch is smaller than its window");
            return c;
        }

        private static void FillStrip(object s, Map map, CellRect rect, bool loadMaterials)
        {
            SmoothTerrainGround g = grounds.Building(map) ?? throw new InvalidOperationException("no outside ground was read for this strip");
#if EH_DEV
            if (loadMaterials) CountWindow(g, grounds.Current(map), rect);
#endif
            Cells c = Read(s, loadMaterials, WindowCells(rect));
            FillWindow(g, c, rect, loadMaterials, false, Smoothable, SeeThrough);
            if (!loadMaterials) return;
            hardEdgesField.SetValue(s, null);
            stripCells = c.Terrains;
        }

#if EH_DEV
        private static int windowsSame, windowsChanged;

        private static void CountWindow(SmoothTerrainGround building, SmoothTerrainGround shown, CellRect rect)
        {
            bool same = shown != null && shown.Bounds == building.Bounds;
            if (same)
            {
                CellRect window = rect.ExpandedBy(Reach);
                const byte mask = unchecked((byte)~SmoothTerrainGround.Covered);
                for (int z = window.minZ; z <= window.maxZ && same; z++)
                    for (int x = window.minX; x <= window.maxX && same; x++)
                    {
                        int at = building.IndexOf(x, z);
                        if (at < 0) continue;
                        same = building.Top[at] == shown.Top[at] && (building.Flags[at] & mask) == (shown.Flags[at] & mask);
                    }
            }
            if (same) windowsSame++;
            else windowsChanged++;
            HorizonInfo.Report(Owner, "dev strip windows", $"changed={windowsChanged} same={windowsSame}");
        }
#endif

        private static void FillEdge(object s, Map map, Section section, bool loadMaterials)
        {
            if (!Presenting() || !HorizonInfo.IsActive(map)) return;
            SmoothTerrainGround g = grounds.Current(map);
            if (g == null) return;
            CellRect rect = section.CellRect;
            int n = WindowCells(rect);
            var inBounds = (bool[])inBoundsField.GetValue(s);
            if (inBounds == null || inBounds.Length < n) throw new InvalidOperationException("Smooth Terrain's scratch is smaller than its window");
            if (Array.IndexOf(inBounds, false, 0, n) < 0) return;
            bool shore = !loadMaterials && shoreSection == section && !shoreBroken;
            if (shore) OffMap(inBounds, n, shoreOff);
            FillWindow(g, Read(s, loadMaterials, n), rect, loadMaterials, true, Smoothable, SeeThrough);
            if (!shore) return;
            Filled(inBounds, shoreOff, shoreFilled);
            shoreMap = map;
            shoreX0 = rect.minX - Reach;
            shoreZ0 = rect.minZ - Reach;
            shoreW = rect.Width + 2 * Reach;
            shoreH = rect.Height + 2 * Reach;
        }

        internal const int ShoreMargin = 3;

        private static Section shoreSection;
        private static Map shoreMap;
        private static int shoreX0, shoreZ0, shoreW, shoreH;
        private static readonly List<int> shoreOff = new List<int>(), shoreFilled = new List<int>();

        internal static int ShoreRedraws, ShoreCellsFed;
        internal static IntVec3 ShoreLastCell = IntVec3.Invalid;
        internal static float ShoreLastDepth;

        public static void ShoreRedrawPrefix(Section section)
        {
            shoreSection = ShoreSnowOn && On && !broken && !shoreBroken ? section : null;
            shoreFilled.Clear();
            shoreMap = null;
#if EH_DEV
            shoreStarted = Stopwatch.GetTimestamp();
            shoreFedNow = false;
            shoreRedrawing = section;
            shoreGcBefore = GC.CollectionCount(0);
#endif
        }

        public static Exception ShoreRedrawFinalizer(Exception __exception)
        {
            shoreSection = null;
            shoreFilled.Clear();
            shoreMap = null;
#if EH_DEV
            if (shoreStarted != 0 && !ShoreFramePaused) ShoreTimed(Stopwatch.GetTimestamp() - shoreStarted, shoreFedNow);
            shoreStarted = 0;
            if (shoreRedrawing != null) devAsked.Remove(shoreRedrawing.botLeft);
            shoreRedrawing = null;
#endif
            return __exception;
        }

#if EH_DEV
        internal static double ShoreFrameMostMs;
        internal static int ShoreFrameMostRedraws, ShoreFrameMostFed, ShoreFrameMostAt = -1;
        internal static bool ShoreFramePaused;
        private static double shoreFrameMs;
        private static int shoreFrameRedraws, shoreFrameFed, shoreFrame = -1;
        private static long shoreStarted;
        private static bool shoreFedNow;

        internal static double ShoreRedrawMostMs;
        internal static IntVec3 ShoreRedrawMostAt = IntVec3.Invalid;
        internal static bool ShoreRedrawMostFed, ShoreRedrawMostAsked;
        internal static int ShoreRedrawMostGc;
        private static Section shoreRedrawing;
        private static int shoreGcBefore;
        private static readonly HashSet<IntVec3> devAsked = new HashSet<IntVec3>();

        private static void ShoreTimed(long ticks, bool fed)
        {
            int frame = Time.frameCount;
            if (frame != shoreFrame)
            {
                shoreFrame = frame;
                shoreFrameMs = 0;
                shoreFrameRedraws = shoreFrameFed = 0;
            }
            double one = ticks * 1000.0 / Stopwatch.Frequency;
            if (one > ShoreRedrawMostMs)
            {
                ShoreRedrawMostMs = one;
                ShoreRedrawMostAt = shoreRedrawing?.botLeft ?? IntVec3.Invalid;
                ShoreRedrawMostFed = fed;
                ShoreRedrawMostAsked = shoreRedrawing != null && devAsked.Contains(shoreRedrawing.botLeft);
                ShoreRedrawMostGc = GC.CollectionCount(0) - shoreGcBefore;
            }
            shoreFrameMs += one;
            shoreFrameRedraws++;
            if (fed) shoreFrameFed++;
            if (shoreFrameMs <= ShoreFrameMostMs) return;
            ShoreFrameMostMs = shoreFrameMs;
            ShoreFrameMostRedraws = shoreFrameRedraws;
            ShoreFrameMostFed = shoreFrameFed;
            ShoreFrameMostAt = frame;
        }

        internal static void ShoreFrameReset()
        {
            ShoreFrameMostMs = 0;
            ShoreFrameMostRedraws = ShoreFrameMostFed = 0;
            ShoreFrameMostAt = -1;
            ShoreRedrawMostMs = 0;
            ShoreRedrawMostAt = IntVec3.Invalid;
            ShoreRedrawMostFed = ShoreRedrawMostAsked = false;
            ShoreRedrawMostGc = 0;
            ShoreEdgeMostMarks = 0;
        }
#endif

        public static void ShoreEvaluatePrefix(float[] depth, float[] polluted)
        {
            Map map = shoreMap;
            if (map == null || shoreFilled.Count == 0 || depth == null || polluted == null) return;
            try
            {
                int fed = Feed(shoreFilled, shoreX0, shoreZ0, shoreW, shoreH, depth, polluted, map, SnowOutside, PollutedOutside);
                if (shoreSection != null)
                {
                    HashSet<IntVec3> fedHere = shoreSections.GetValue(map, NewSections);
                    if (fed > 0) fedHere.Add(shoreSection.botLeft);
                    else fedHere.Remove(shoreSection.botLeft);
                }
                if (fed > 0)
                {
                    ShoreRedraws++;
                    ShoreCellsFed += fed;
#if EH_DEV
                    shoreFedNow = true;
#endif
                }
            }
            catch (Exception ex)
            {
                shoreBroken = true;
                HorizonInfo.Report(Owner, "shoreline snow", "off: reading the outside's snow failed (see the log)");
                Log.Error(IntegrationLog.Prefix + "Smooth Terrain outside: its shoreline snow at the edge could not read the outside's snow; it fades at the edge again for this session. " + ex);
            }
            finally
            {
                shoreFilled.Clear();
                shoreMap = null;
            }
        }

        private static void RedrawEdgeSnow(Map map, bool everyEdge)
        {
            if (!ShoreSnowOn || shoreBroken || broken || !Presenting() || map?.snowGrid == null || map.snowGrid.TotalDepth <= 0f
                || !HorizonInfo.IsActive(map)) return;
            try
            {
                int size = Section.Size;
                edgeSections.Clear();
                if (everyEdge)
                {
                    foreach (IntVec3 c in HorizonSpace.BoundaryCells(map))
                        for (int dz = -ShoreMargin; dz <= ShoreMargin; dz += ShoreMargin)
                            for (int dx = -ShoreMargin; dx <= ShoreMargin; dx += ShoreMargin)
                            {
                                var near = new IntVec3(c.x + dx, 0, c.z + dz);
                                if (HorizonSpace.IsPlayable(map, near)) edgeSections.Add((FloorTo(near.x, size), FloorTo(near.z, size)));
                            }
                }
                else if (shoreSections.TryGetValue(map, out HashSet<IntVec3> fed))
                    foreach (IntVec3 c in fed) edgeSections.Add((c.x, c.z));
                if (edgeSections.Count == 0) return;
                EdgeQueue q = edgeQueues.GetValue(map, NewQueue);
                foreach ((int x, int z) in edgeSections)
                    if (q.Add(x, z)) queued++;
                ShoreEdgeRedraws++;
                ShoreEdgeSections = edgeSections.Count;
            }
            catch (Exception ex)
            {
                shoreBroken = true;
                HorizonInfo.Report(Owner, "shoreline snow", "off: redrawing the edge failed (see the log)");
                Log.Error(IntegrationLog.Prefix + "Smooth Terrain outside: the snow at the edge could not be drawn again for the outside's snow; its shoreline fades at the edge again for this session. " + ex);
            }
        }

        private static readonly HashSet<(int, int)> edgeSections = new HashSet<(int, int)>();

        internal const int MarksInView = 4, MarksElsewhere = 1;

        internal sealed class EdgeQueue
        {
            private readonly List<(int x, int z)> pending = new List<(int, int)>();
            private readonly HashSet<(int, int)> queuedHere = new HashSet<(int, int)>();

            internal int Count => pending.Count;

            internal bool Add(int x, int z)
            {
                if (!queuedHere.Add((x, z))) return false;
                pending.Add((x, z));
                return true;
            }

            internal void Take(CellRect view, int size, int inView, int elsewhere, List<(int x, int z)> into)
            {
                into.Clear();
                for (int i = 0; i < pending.Count && into.Count < inView; i++)
                    if (new CellRect(pending[i].x, pending[i].z, size, size).Overlaps(view)) into.Add(pending[i]);
                if (into.Count == 0)
                    for (int i = 0; i < pending.Count && into.Count < elsewhere; i++) into.Add(pending[i]);
                foreach ((int x, int z) s in into)
                {
                    pending.Remove(s);
                    queuedHere.Remove(s);
                }
            }

            internal void Clear()
            {
                pending.Clear();
                queuedHere.Clear();
            }
        }

        private static readonly ConditionalWeakTable<Map, EdgeQueue> edgeQueues = new ConditionalWeakTable<Map, EdgeQueue>();
        private static readonly ConditionalWeakTable<Map, EdgeQueue>.CreateValueCallback NewQueue = _ => new EdgeQueue();
        private static readonly List<(int x, int z)> marking = new List<(int, int)>();

        private static int queued;

        private static void MarkEdgeSnow(Map map, CellRect view)
        {
            if (queued <= 0 || map == null || !edgeQueues.TryGetValue(map, out EdgeQueue q) || q.Count == 0) return;
            try
            {
                if (!ShoreSnowOn || shoreBroken || broken || !Presenting() || map.snowGrid == null || map.snowGrid.TotalDepth <= 0f || !HorizonInfo.IsActive(map))
                {
                    queued -= q.Count;
                    q.Clear();
                    return;
                }
                int size = Section.Size;
                q.Take(view, size, MarksInView, MarksElsewhere, marking);
                queued -= marking.Count;
#if EH_DEV
                foreach ((int x, int z) in marking) devAsked.Add(new IntVec3(x, 0, z));
#endif
                foreach ((int x, int z) in marking)
                    HorizonInfo.RedrawMap(map, new CellRect(x, z, size, size), MapMeshFlagDefOf.Snow);
                ShoreEdgeMarked += marking.Count;
                ShoreEdgeMostMarks = Math.Max(ShoreEdgeMostMarks, marking.Count);
            }
            catch (Exception ex)
            {
                queued -= q.Count;
                q.Clear();
                shoreBroken = true;
                HorizonInfo.Report(Owner, "shoreline snow", "off: redrawing the edge failed (see the log)");
                Log.Error(IntegrationLog.Prefix + "Smooth Terrain outside: the snow at the edge could not be drawn again for the outside's snow; its shoreline fades at the edge again for this session. " + ex);
            }
        }

        internal static int ShoreEdgeMarked, ShoreEdgeMostMarks;

        internal static int ShoreEdgePending => queued;

        private static readonly ConditionalWeakTable<Map, HashSet<IntVec3>> shoreSections = new ConditionalWeakTable<Map, HashSet<IntVec3>>();

        private static readonly ConditionalWeakTable<Map, HashSet<IntVec3>>.CreateValueCallback NewSections = _ => new HashSet<IntVec3>();

        private static int FloorTo(int v, int size) => v >= 0 ? v / size * size : -((-v + size - 1) / size * size);

        internal static int ShoreEdgeRedraws, ShoreEdgeSections;

        private static readonly Func<Map, IntVec3, float> SnowOutside = (map, c) => HorizonWorld.Value(map, "surface.snow", c),
            PollutedOutside = (map, c) => HorizonWorld.Value(map, "surface.polluted", c);

        internal static void OffMap(bool[] inBounds, int n, List<int> off)
        {
            off.Clear();
            for (int i = 0; i < n; i++)
                if (!inBounds[i]) off.Add(i);
        }

        internal static void Filled(bool[] inBounds, List<int> off, List<int> filled)
        {
            filled.Clear();
            foreach (int i in off)
                if (inBounds[i]) filled.Add(i);
        }

        internal static int Feed(List<int> filled, int x0, int z0, int w, int h, float[] depth, float[] polluted, Map map,
            Func<Map, IntVec3, float> snowAt, Func<Map, IntVec3, float> pollutedAt)
        {
            int fed = 0;
            int lo = Reach - ShoreMargin, hiX = w - Reach + ShoreMargin, hiZ = h - Reach + ShoreMargin;
            foreach (int i in filled)
            {
                int col = i % w, row = i / w;
                if (col < lo || col >= hiX || row < lo || row >= hiZ || i >= depth.Length || i >= polluted.Length) continue;
                var c = new IntVec3(x0 + col, 0, z0 + row);
                float snow = snowAt(map, c);
                depth[i] = snow > 0f ? snow : 0f;
                polluted[i] = pollutedAt(map, c) >= 0.5f ? 1f : 0f;
                fed++;
                ShoreLastCell = c;
                ShoreLastDepth = depth[i];
            }
            return fed;
        }

        internal static string ShoreSnowDetail => ShoreSnowOn ? (shoreBroken ? "off: failed (see the log)" : "on") : "off: " + shoreProblem;

        internal static int WindowCells(CellRect rect) => (rect.Width + 2 * Reach) * (rect.Height + 2 * Reach);

        internal static void FillWindow(SmoothTerrainGround g, Cells c, CellRect rect, bool loadMaterials, bool mapSection, bool[] smoothable, bool[] seeThrough)
        {
            int x0 = rect.minX - Reach, z0 = rect.minZ - Reach, w = rect.Width + 2 * Reach, n = WindowCells(rect);
            byte wanted = mapSection ? (byte)(SmoothTerrainGround.Outside | SmoothTerrainGround.Covered) : SmoothTerrainGround.Outside;
            for (int i = 0; i < n; i++)
            {
                if (mapSection && c.InBounds[i]) continue;
                int at = g.IndexOf(x0 + i % w, z0 + i / w);
                if (at >= 0 && (g.Flags[at] & wanted) == wanted)
                    g.Fill(at, i, c.Terrains, c.Keys, c.InBounds, c.CoversFloor, c.Foundation, c.SnowDefs, loadMaterials, smoothable, seeThrough);
                else if (!c.InBounds[i])
                    SmoothTerrainGround.Clear(i, c.Terrains, c.Keys, c.InBounds, c.CoversFloor, c.Foundation, c.SnowDefs, loadMaterials);
            }
        }

        public static bool VanillaCellPrefix(int x, int z, int w)
        {
            CellTerrain[] cells = stripCells;
            if (cells == null) return true;
            int i = x + z * w;
            return i < 0 || i >= cells.Length || cells[i].def != null;
        }

        public static bool QuadPrefix(CellTerrain terrain) => stripCells == null || terrain.def != null;

        public static bool GuardPrefix(SectionLayer_Terrain __instance, bool __runOriginal)
        {
            if (!__runOriginal || !On) return __runOriginal;
            Type type = __instance.GetType();
            if (type != typeof(SectionLayer_Terrain) && type != watergenType) return true;
            Section section = layerSection(__instance);
            Map map = section?.map;
            if (map == null || !StripOf(map, section, out _)) return true;
            throw new InvalidOperationException("Smooth Terrain did not draw an outside strip of Endless Horizon (see the log above)");
        }

        public static Exception GuardFinalizer(Exception __exception)
        {
            stripCells = null;
            return __exception;
        }

        public static void RedrawMapsPostfix()
        {
            if (!On) return;
            try { AskAgain(); }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Smooth Terrain outside: following its redraw failed; the outside follows at the next rebuild. " + ex, 0x45485354);
            }
        }

        private static void AskAgain()
        {
            if (Current.Game == null) return;
            foreach (Map map in Find.Maps)
                if (map != null && HorizonInfo.IsBuilt(map)) HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
        }

        private static void Break(string what, Exception ex)
        {
            if (!broken) Log.Error(IntegrationLog.Prefix + "Smooth Terrain outside: " + what + "; the outside ground goes back to Endless Horizon for this session. " + ex);
            broken = true;
            Detail = "off: " + what + " (see the log)";
            HorizonInfo.Report(Owner, "outside", Detail);
            try { AskAgain(); }
            catch (Exception again) { Log.ErrorOnce(IntegrationLog.Prefix + "Smooth Terrain outside: handing the strips back failed. " + again, 0x45485355); }
        }
    }
}
