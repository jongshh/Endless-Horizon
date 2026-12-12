using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class Compat_LivingWaters
    {
        private static Type fieldType, layerType, levelsType;
        private static MethodInfo peek, iceTouchedSince;
        private static Func<TerrainDef, bool> naturallyImpassable;
        private static Action<Map> riverFrame;
        private static Func<Map, object> peekField;
        private static Func<object, float> paceOf;
        private static Action<float> setPace;
        private static MethodInfo fieldFor, classify, alongCorner, flavorOf, lakeAt, caveNear, swampNear;
        private static FieldInfo alongCells;
        private static AccessTools.FieldRef<object, Map> fieldMap;
        private static FieldInfo layerFieldVersion;
        private static PropertyInfo version, iceVersion, floodVersion;
        private static Func<object, int> versionOf;

        private const string Owner = "livingwaters", Step = Owner + ".field", WaterScope = Owner + ".water";
        internal const int OverReach = 16;
        private static readonly StepResult<OutsideWater> waters = new StepResult<OutsideWater>();

        internal static OutsideWater Building;

        public static string Enable(Harmony harmony)
        {
            fieldType = AccessTools.TypeByName("RimWorldRivers.WaterField");
            layerType = AccessTools.TypeByName("RimWorldRivers.SectionLayer_Rivers");
            levelsType = AccessTools.TypeByName("RimWorldRivers.Levels");
            Type api = AccessTools.TypeByName("RimWorldRivers.LivingWatersApi");
            if (fieldType == null || layerType == null || levelsType == null || api == null) return "types not found";
            object apiVersion = AccessTools.Property(api, "Version")?.GetValue(null);
            if (!(apiVersion is int v) || v < 1) return "LivingWatersApi.Version missing";
            if (layerType.GetConstructor(new[] { typeof(Section) }) == null) return "SectionLayer_Rivers(Section) missing";
            fieldFor = AccessTools.Method(fieldType, "For", new[] { typeof(Map) });
            classify = AccessTools.Method(fieldType, "Classify", new[] { typeof(TerrainDef) });
            alongCorner = AccessTools.Method(fieldType, "AlongCorner", new[] { typeof(int), typeof(int) });
            flavorOf = AccessTools.Method(fieldType, "FlavorOf", new[] { typeof(TerrainDef) });
            lakeAt = AccessTools.Method(fieldType, "LakeAt", new[] { typeof(int), typeof(int), typeof(Vector2).MakeByRefType(), typeof(float).MakeByRefType() });
            caveNear = AccessTools.Method(fieldType, "CaveNear", new[] { typeof(int), typeof(int) });
            swampNear = AccessTools.Method(fieldType, "SwampNear", new[] { typeof(int), typeof(int) });
            alongCells = AccessTools.Field(fieldType, "along");
            FieldInfo mapField = AccessTools.Field(fieldType, "map");
            fieldMap = mapField != null && mapField.FieldType == typeof(Map) ? AccessTools.FieldRefAccess<Map>(fieldType, "map") : null;
            layerFieldVersion = AccessTools.Field(layerType, "fieldVersion");
            if (layerFieldVersion?.FieldType != typeof(int)) layerFieldVersion = null;
            if (fieldMap == null || layerFieldVersion == null) fieldMap = null;
            version = AccessTools.Property(fieldType, "Version");
            if (version?.GetMethod != null && version.PropertyType == typeof(int) && !version.GetMethod.IsStatic)
            {
                ParameterExpression boxed = Expression.Parameter(typeof(object));
                versionOf = Expression.Lambda<Func<object, int>>(Expression.Property(Expression.Convert(boxed, fieldType), version), boxed).Compile();
            }
            iceVersion = AccessTools.Property(fieldType, "IceVersion");
            floodVersion = AccessTools.Property(fieldType, "FloodVersion");
            peek = AccessTools.Method(fieldType, "Peek", new[] { typeof(Map) });
            iceTouchedSince = AccessTools.Method(fieldType, "IceTouchedSince", new[] { typeof(int), typeof(CellRect) });
            if (fieldFor == null || classify == null || classify.ReturnType != typeof(byte) || alongCorner == null
                || flavorOf == null || flavorOf.ReturnType != typeof(byte) || lakeAt == null || caveNear == null || swampNear == null
                || alongCells?.FieldType != typeof(float[]) || version?.PropertyType != typeof(int)
                || iceVersion?.PropertyType != typeof(int) || floodVersion?.PropertyType != typeof(int)) return "WaterField members missing";
            BindAnimation();
            string sun = BindSun(layerType);
            MethodInfo natural = AccessTools.Method(AccessTools.TypeByName("RimWorldRivers.RiverCrossing"), "NaturallyImpassable", new[] { typeof(TerrainDef) });
            naturallyImpassable = natural != null && natural.IsStatic && natural.ReturnType == typeof(bool)
                ? (Func<TerrainDef, bool>)Delegate.CreateDelegate(typeof(Func<TerrainDef, bool>), natural) : null;
            MethodInfo anyMarsh = AccessTools.PropertyGetter(fieldType, "AnyMarsh");
            MethodInfo glowHash = AccessTools.Method(layerType, "GlowHash", new[] { fieldType });
            if (anyMarsh == null || glowHash == null || glowHash.ReturnType != typeof(int)) return "AnyMarsh/GlowHash missing";

            var two = new[] { typeof(int), typeof(int) };
            var patches = new List<(MethodInfo target, string prefix)>
            {
                (AccessTools.Method(fieldType, "KindAt", two), nameof(KindPrefix)),
                (AccessTools.Method(fieldType, "Corner", two), nameof(CornerPrefix)),
                (AccessTools.Method(fieldType, "DeepCorner", two), nameof(DeepCornerPrefix)),
                (AccessTools.Method(fieldType, "IceCorner", two), nameof(IceCornerPrefix)),
                (alongCorner, nameof(AlongCornerPrefix)),
                (AccessTools.Method(fieldType, "AwayFromSea", two), nameof(AwayFromSeaPrefix)),
                (AccessTools.Method(fieldType, "NotFrozen", two), nameof(NotFrozenPrefix)),
                (AccessTools.Method(fieldType, "MovingNear", two), nameof(NearPrefix)),
                (AccessTools.Method(fieldType, "StillNear", two), nameof(NearPrefix)),
                (AccessTools.Method(fieldType, "OursNear", two), nameof(NearPrefix)),
                (AccessTools.Method(fieldType, "MarshNear", two), nameof(NearPrefix)),
                (AccessTools.Method(fieldType, "Distance", new[] { typeof(IntVec3) }), nameof(DistancePrefix)),
                (AccessTools.Method(fieldType, "Covered", two), nameof(CoveredPrefix)),
                (AccessTools.Method(fieldType, "Frozen", two), nameof(FrozenPrefix)),
                (AccessTools.Method(fieldType, "Roofed", two), nameof(RoofedPrefix)),
                (AccessTools.Method(fieldType, "FlavorAt", two), nameof(FlavorAtPrefix)),
                (AccessTools.Method(fieldType, "FlavorAround", two), nameof(FlavorAroundPrefix)),
                (AccessTools.Method(fieldType, "FlavorNear", two), nameof(FlavorNearPrefix)),
                (AccessTools.Method(fieldType, "MarshCorner", two), nameof(MarshCornerPrefix)),
                (AccessTools.Method(fieldType, "MarshReach", two), nameof(MarshReachPrefix)),
                (AccessTools.Method(fieldType, "HoleNear", two), nameof(HoleNearPrefix)),
                (lakeAt, nameof(LakeAtPrefix)),
                (AccessTools.Method(fieldType, "LakeExtentNear", two), nameof(LakeExtentPrefix)),
                (caveNear, nameof(CaveNearPrefix)),
                (swampNear, nameof(SwampNearPrefix)),
                (glowHash, nameof(GlowHashPrefix)),
                (AccessTools.Method(fieldType, "CoveredNear", new[] { typeof(Vector2), typeof(float) }), nameof(CoveredNearPrefix)),
                (AccessTools.Method(layerType, "WaterNear", new[] { typeof(CellRect) }), nameof(WaterNearPrefix)),
                (AccessTools.Method(levelsType, "IsStandIn", new[] { typeof(Section) }), nameof(IsStandInPrefix)),
            };
            foreach ((MethodInfo target, string _) in patches)
            {
                if (target == null) return "a WaterField/SectionLayer_Rivers method is missing";
            }
            if (AccessTools.Method(fieldType, "KindAt", two).ReturnType != typeof(byte)
                || AccessTools.Method(fieldType, "Corner", two).ReturnType != typeof(float)) return "WaterField signatures changed";
            foreach ((MethodInfo target, string prefix) in patches)
            {
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(Compat_LivingWaters), prefix));
            }
            harmony.Patch(anyMarsh, postfix: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(AnyMarshPostfix)));
            if (versionOf != null && fieldMap != null)
            {
                foreach ((MethodInfo target, string postfix) in new[]
                {
                    (AccessTools.Method(fieldType, "Corner", two), nameof(CornerOver)),
                    (AccessTools.Method(fieldType, "DeepCorner", two), nameof(DeepCornerOver)),
                    (AccessTools.Method(fieldType, "IceCorner", two), nameof(IceCornerOver)),
                    (alongCorner, nameof(AlongCornerOver)),
                    (AccessTools.Method(fieldType, "AwayFromSea", two), nameof(AwayFromSeaOver)),
                    (AccessTools.Method(fieldType, "MarshCorner", two), nameof(MarshCornerOver)),
                    (AccessTools.Method(fieldType, "MarshReach", two), nameof(MarshReachOver)),
                })
                    harmony.Patch(target, postfix: new HarmonyMethod(typeof(Compat_LivingWaters), postfix));
                OverOn = true;
            }
            PatchSun(harmony, sun);
            FloodSheet = PatchFloodSheet(harmony);
            LivingWatersRocks.Enable(harmony, fieldType, fieldFor, riversSettings);
            return Register(harmony);
        }

        internal static bool FloodSheet { get; private set; }

        private static FieldInfo floodHere, anyFlood;
        private static MethodInfo floodsOn;
        private static PropertyInfo riversSettings;
        private static FieldInfo shoresOn;
        private static int sheetClips, sheetTemps;
        private static bool sheetOn;
        private static CellRect sheetRect, sheetSearch;

        private static bool PatchFloodSheet(Harmony harmony)
        {
            MethodInfo cover = AccessTools.Method(layerType, "FloodCover", new[] { fieldType, typeof(CellRect) });
            MethodInfo sheet = AccessTools.Method(layerType, "BuildFloodSheet", new[] { fieldType, typeof(float), typeof(float) });
            floodHere = AccessTools.Field(layerType, "floodHere");
            anyFlood = AccessTools.Field(layerType, "anyFlood");
            floodsOn = AccessTools.PropertyGetter(fieldType, "Floods");
            riversSettings = AccessTools.Property(AccessTools.TypeByName("RimWorldRivers.RiversMod"), "Settings");
            shoresOn = riversSettings == null ? null : AccessTools.Field(riversSettings.PropertyType, "shores");
            if (cover == null || cover.ReturnType != typeof(int) || sheet == null || floodHere?.FieldType != typeof(bool[])
                || anyFlood?.FieldType != typeof(bool) || floodsOn?.ReturnType != typeof(bool) || shoresOn?.FieldType != typeof(bool)) return false;
            sheetClips = sheetTemps = 0;
            harmony.Patch(sheet, prefix: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(SheetPrefix)),
                transpiler: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(SheetTranspiler)),
                finalizer: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(SheetFinalizer)));
            if (sheetClips != 1 || sheetTemps != 1)
            {
                harmony.Unpatch(sheet, HarmonyPatchType.All, harmony.Id);
                return false;
            }
            harmony.Patch(cover, postfix: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(FloodCoverPostfix)));
            return true;
        }

        public static IEnumerable<CodeInstruction> SheetTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo expand = AccessTools.Method(typeof(CellRect), nameof(CellRect.ExpandedBy), new[] { typeof(int) });
            MethodInfo clip = AccessTools.Method(typeof(CellRect), nameof(CellRect.ClipInsideMap), new[] { typeof(Map) });
            MethodInfo temp = AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.TempTerrainAt), new[] { typeof(int) });
            var list = new List<CodeInstruction>(instructions);
            for (int k = 0; k < list.Count; k++)
            {
                if (list[k].Calls(clip))
                {
                    int e = k - 1;
                    while (e >= 0 && k - e <= 6 && !list[e].Calls(expand)) e--;
                    if (e < 0 || k - e > 6) continue;
                    sheetClips++;
                    list.Insert(k + 1, new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(Compat_LivingWaters), nameof(SheetSearchRect))));
                    list.Insert(e + 1, new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(Compat_LivingWaters), nameof(SheetExpanded))));
                    k += 2;
                }
                else if (list[k].Calls(temp))
                {
                    sheetTemps++;
                    list[k].opcode = System.Reflection.Emit.OpCodes.Call;
                    list[k].operand = AccessTools.Method(typeof(Compat_LivingWaters), nameof(SheetTempAt));
                }
            }
            return list;
        }

        public static void SheetPrefix(Section ___section)
        {
            sheetOn = Building != null && ___section != null;
            if (sheetOn) sheetRect = ___section.CellRect;
        }

        public static void SheetFinalizer() => sheetOn = false;

        public static CellRect SheetExpanded(CellRect rect)
        {
            sheetSearch = rect;
            return rect;
        }

        public static CellRect SheetSearchRect(CellRect clipped)
        {
            OutsideWater o = Building;
            return sheetOn && o != null ? SearchRect(sheetSearch, o.R, o.W, o.H) : clipped;
        }

        internal static CellRect SearchRect(CellRect rect, int r, int w, int h)
        {
            rect.minX = Math.Max(rect.minX, -r);
            rect.minZ = Math.Max(rect.minZ, -r);
            rect.maxX = Math.Min(rect.maxX, w + r - 1);
            rect.maxZ = Math.Min(rect.maxZ, h + r - 1);
            return rect;
        }

        public static TerrainDef SheetTempAt(TerrainGrid grid, int ind)
        {
            OutsideWater o = Building;
            if (!sheetOn || o == null) return grid.TempTerrainAt(ind);
            if (!SheetCell(ind, o.W, sheetRect, out int x, out int z)) return null;
            return o.InMap(x, z) ? grid.TempTerrainAt(ind) : o.FloodAt(x, z);
        }

        internal static bool SheetCell(int ind, int mapWidth, CellRect rect, out int x, out int z)
        {
            int x0 = rect.minX - 3, span = rect.Width + 6;
            x = z = 0;
            if (mapWidth < span) return false;
            int shifted = ind - x0;
            z = shifted >= 0 ? shifted / mapWidth : -((-shifted + mapWidth - 1) / mapWidth);
            x = ind - z * mapWidth;
            return x < x0 + span && z >= rect.minZ - 3 && z <= rect.maxZ + 3;
        }

        public static void FloodCoverPostfix(CellRect __1, ref int __result)
        {
            OutsideWater o = Building;
            if (o == null || o.Flood == null || !FloodsShown()) return;
            var here = (bool[])floodHere.GetValue(null);
            __result = CoverOutside(here, __1, o, out bool any);
            anyFlood.SetValue(null, any);
        }

        internal static int CoverOutside(bool[] here, CellRect rect, OutsideWater o, out bool any)
        {
            int num = rect.Width + 6, hash = 17;
            any = false;
            for (int z = rect.minZ - 3; z <= rect.maxZ + 3; z++)
            {
                for (int x = rect.minX - 3; x <= rect.maxX + 3; x++)
                {
                    int at = (z - rect.minZ + 3) * num + (x - rect.minX + 3);
                    if (!o.InMap(x, z)) here[at] = o.Kind[o.Idx(x, z)] == 0 && o.FloodAt(x, z) != null;
                    any |= here[at];
                    hash = unchecked(hash * 31 + (here[at] ? 1 : 0));
                }
            }
            return hash;
        }

        private static bool FloodsShown()
        {
            object settings = riversSettings.GetValue(null);
            return settings != null && (bool)floodsOn.Invoke(null, null) && (bool)shoresOn.GetValue(settings);
        }

        private static bool FloodNear(OutsideWater o, CellRect strip)
        {
            if (o.Flood == null) return false;
            foreach (IntVec3 c in strip.ExpandedBy(3))
                if (!o.InMap(c.x, c.z) && o.FloodAt(c.x, c.z) != null) return true;
            return false;
        }

        private static string Register(Harmony harmony)
        {
            if (!HorizonExtensions.RegisterBuildStep(Owner, Step, map => OwnOnly(BuildWaterSteps(map)), new[] { "surface.frozen" })
                || !HorizonExtensions.RegisterScope(Owner, WaterScope, EnterWater)
                || !HorizonExtensions.RegisterLayer(Owner, layerType, new[] { WaterScope }, Wanted, joinMapEdge: false, callDrawLayer: false)
                || !HorizonExtensions.RegisterDraw(Owner, "before", BeforeDraw)) return "Section layout changed";
            RegisterValue("kind", (o, i) => o.Kind[i]);
            RegisterValue("flavor", (o, i) => o.Flavor[i]);
            RegisterValue("shoreDistance", (o, i) => o.Signed[i]);
            RegisterValue("depth", (o, i) => o.Deep[i]);
            RegisterValue("seaDistance", (o, i) => o.Sea[i]);
            RegisterValue("along", (o, i) => o.Kind[i] == 2 ? o.Along[i] : float.NaN);
            RegisterValue("marshDistance", (o, i) => o.MarshDist[i]);
            RegisterValue("marshReach", (o, i) => o.MarshReach[i]);
            RegisterValue("lake", (o, i) => o.LakeId[i]);
            HorizonInfo.Observe(Owner, Changed);
            OptionRedraws.Follow(harmony, Owner);
            HorizonInfo.Report(Owner, "flood sheet", FloodSheet ? "outside too" : "not recognized: the outside flood keeps vanilla's water");
            HorizonInfo.Report(Owner, "rocks outside", LivingWatersRocks.Detail);
            HorizonInfo.Report(Owner, "sun outside", SunDetail);
            return null;
        }

        private static void RegisterValue(string name, Func<OutsideWater, int, float> value) =>
            HorizonExtensions.RegisterChannel(Owner, Owner + "." + name, (map, c) =>
            {
                OutsideWater o = waters.Building(map);
                return o != null && o.InGrid(c.x, c.z) ? value(o, o.Idx(c.x, c.z)) : float.NaN;
            });

        private sealed class WaterEntry : IDisposable
        {
            internal OutsideWater Before;

            public void Dispose() => Building = Before;
        }

        private static IDisposable EnterWater(Map map)
        {
            OutsideWater o = waters.Building(map);
            if (o == null) return null;
            var entry = new WaterEntry { Before = Building };
            Building = o;
            return entry;
        }

        internal sealed class OutsideWater
        {
            public int R, GW, GH, W, H;
            internal FieldShape Shape;
            internal int Version, FloodVersion;
            public byte[] Kind;
            public float[] Signed, Deep, Sea, Along, MarshDist, MarshReach, Ice;
            public byte[] Flavor, NearFlavor;
            public bool[] Roofed;
            public bool[] Frozen;
            public bool AnyMarsh;
            public bool[] Covered;
            public TerrainDef[] Flood;
            public WaterSeam Seam;

            public float OverShare(int x, int z)
            {
                float share = 0f;
                if (Shape != null)
                {
                    int d = Shape.OverInward(x, z);
                    if (d < OverReach)
                    {
                        float t = d / (float)OverReach;
                        share = 1f - t * t * (3f - 2f * t);
                    }
                }
                if (Blind != null && x >= 0 && z >= 0 && x <= W && z <= H) share = Math.Max(share, Blind[z * (W + 1) + x]);
                return share;
            }

            internal float[] Blind;

            public bool OverNear(int x, int z)
            {
                if (Shape != null && Shape.OverNear(x, z)) return true;
                if (Blind == null || x < 0 || z < 0 || x >= W || z >= H) return false;
                int cw = W + 1;
                return Blind[z * cw + x] > 0f || Blind[z * cw + x + 1] > 0f || Blind[(z + 1) * cw + x] > 0f || Blind[(z + 1) * cw + x + 1] > 0f;
            }

            public bool NearAt(string name, int x, int z)
            {
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++)
                    {
                        byte k = Kind[Idx(x + dx, z + dz)];
                        if (name == "MovingNear" ? k == 2 : name == "StillNear" ? k == 1 : name == "OursNear" ? k == 1 || k == 2 : k == 3) return true;
                    }
                return false;
            }

            public byte FlavorNearAt(int x, int z)
            {
                byte b = 0;
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++)
                    {
                        byte f = NearFlavor[Idx(x + dx, z + dz)];
                        if (f > b) b = f;
                    }
                return b;
            }
            internal bool[] DeepCells, Soggy;
            internal bool Reused;
            internal object Rocks;
            public int[] LakeId, NearLake;
            public readonly List<LakeInfo> Lakes = new List<LakeInfo>();

            public bool InGrid(int x, int z) => x >= -R && z >= -R && x < W + R && z < H + R;

            public bool Nearest(int x, int z, out LakeInfo lake)
            {
                int i0 = Idx(x, z);
                int found = NearLake[i0];
                if (found == -2)
                {
                    found = -1;
                    for (int ring = 0; ring <= 4 && found < 0; ring++)
                    {
                        for (int dz = -1 - ring; dz <= ring && found < 0; dz++)
                        {
                            for (int dx = -1 - ring; dx <= ring; dx++)
                            {
                                if (ring > 0 && dz > -1 - ring && dz < ring && dx > -1 - ring && dx < ring) continue;
                                if (!InGrid(x + dx, z + dz)) continue;
                                int id = LakeId[Idx(x + dx, z + dz)];
                                if (id >= 0)
                                {
                                    found = id;
                                    break;
                                }
                            }
                        }
                    }
                    NearLake[i0] = found;
                }
                lake = found >= 0 ? Lakes[found] : default;
                return found >= 0;
            }

            public bool InMap(int x, int z) => Shape != null ? Shape.InMap(x, z) : x >= 0 && z >= 0 && x < W && z < H;

            public bool OnMap(int x, int z) => Shape != null ? Shape.OnMap(x, z) : x >= 0 && z >= 0 && x <= W && z <= H;

            public int Idx(int x, int z)
            {
                x = Mathf.Clamp(x, -R, W + R - 1);
                z = Mathf.Clamp(z, -R, H + R - 1);
                return (z + R) * GW + (x + R);
            }

            public float CornerOf(float[] a, int x, int z) =>
                (a[Idx(x - 1, z - 1)] + a[Idx(x, z - 1)] + a[Idx(x - 1, z)] + a[Idx(x, z)]) * 0.25f;

            public bool CoveredAt(int x, int z) => Covered != null && Covered[Idx(x, z)];

            public TerrainDef FloodAt(int x, int z) => Flood != null && InGrid(x, z) ? Flood[Idx(x, z)] : null;

            public float ShoreAt(int x, int z) => CornerOf(Signed, x, z);
            public float DeepAt(int x, int z) => CornerOf(Deep, x, z);
            public float IceAt(int x, int z) => CornerOf(Ice, x, z);
            public float NotFrozenAt(int x, int z)
            {
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++) if (Frozen[Idx(x + dx, z + dz)]) return 0f;
                return 1f;
            }
            public float MarshAt(int x, int z) => CornerOf(MarshDist, x, z);
            public float SeaAt(int x, int z)
            {
                float t = Mathf.Clamp01((Sea[Idx(x, z)] - 4f) / 12f);
                return t * t * (3f - 2f * t);
            }
            public float AlongAt(int x, int z)
            {
                float sum = 0f;
                int count = 0;
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++)
                    {
                        int i = Idx(x + dx, z + dz);
                        if (Kind[i] == 2) { sum += Along[i]; count++; }
                    }
                return count > 0 ? sum / count : 0f;
            }
            public float MarshReachAt(int x, int z)
            {
                float result = 6f;
                for (int dz = -1; dz <= 0; dz++)
                    for (int dx = -1; dx <= 0; dx++) result = Math.Min(result, MarshReach[Idx(x + dx, z + dz)]);
                return result;
            }
        }

        internal struct LakeInfo
        {
            public Vector2 Middle;
            public float Extent, Roofed, Marshy;
        }

        private static IEnumerable<bool> BuildWaterSteps(Map map)
        {
            var made = new Making();
            OutsideWater prev = waters.Latest(map);
            foreach (bool step in ComputeSteps(map, made, prev)) yield return step;
            if (!made.Done) yield break;
            if (made.Result != null)
                foreach (bool step in LivingWatersRocks.Build(map, made.Result, prev)) yield return step;
            builds++;
            if (made.Result?.Reused == true) reusedBuilds++;
            HorizonInfo.Report(Owner, "PF-11 field builds", $"{builds}, {reusedBuilds} of them kept the water and remade the ice only");
            HorizonInfo.Report(Owner, "rocks outside", LivingWatersRocks.Detail);
#if EH_DEV
            if (DevVerify && made.Result?.Reused == true) Verify(map, made.Result);
#endif
            waters.Made(map, made.Result);
        }

        private sealed class Making
        {
            internal OutsideWater Result;
            internal bool Done;
        }

        private static int builds, reusedBuilds;

        internal static bool Reusable(OutsideWater prev, OutsideWater o, int version, int floodVersion)
        {
            if (prev == null || prev.R != o.R || prev.W != o.W || prev.H != o.H || prev.GW != o.GW || prev.GH != o.GH) return false;
            if (!FieldShape.Same(prev.Shape, o.Shape)) return false;
            if (prev.Version != version || prev.FloodVersion != floodVersion) return false;
            return Same(prev.Kind, o.Kind) && Same(prev.Flavor, o.Flavor) && Same(prev.Roofed, o.Roofed) && Same(prev.DeepCells, o.DeepCells)
                && Same(prev.Soggy, o.Soggy) && Same(prev.Covered, o.Covered) && Same(prev.Flood, o.Flood);
        }

        private static bool Same<T>(T[] a, T[] b) where T : IEquatable<T>
        {
            if (a == null || b == null) return a == b;
            return a.AsSpan().SequenceEqual(b);
        }

        private static bool Same(TerrainDef[] a, TerrainDef[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

#if EH_DEV
        internal static bool DevVerify;
        internal static int DevVerified, DevVerifyFailed;

        private static void Verify(Map map, OutsideWater kept)
        {
            var whole = new Making();
            foreach (bool _ in ComputeSteps(map, whole, null)) { }
            OutsideWater o = whole.Result;
            var moved = new List<string>();
            var differs = new List<string>();
            void Read<T>(string name, T[] a, T[] b) where T : IEquatable<T>
            {
                if (!Same(a, b)) moved.Add(name);
            }
            void Kept<T>(string name, T[] a, T[] b) where T : IEquatable<T>
            {
                if (!Same(a, b)) differs.Add(name);
            }
            if (o == null) differs.Add("no field");
            else
            {
                Read("Kind", kept.Kind, o.Kind);
                Read("Flavor", kept.Flavor, o.Flavor);
                Read("Roofed", kept.Roofed, o.Roofed);
                Read("DeepCells", kept.DeepCells, o.DeepCells);
                Read("Soggy", kept.Soggy, o.Soggy);
                Read("Covered", kept.Covered, o.Covered);
                if (!Same(kept.Flood, o.Flood)) moved.Add("Flood");
                if (kept.Version != o.Version || kept.FloodVersion != o.FloodVersion) moved.Add("Version");
                bool water = moved.Count == 0;
                Read("Frozen", kept.Frozen, o.Frozen);
                if (water)
                {
                    Kept("Signed", kept.Signed, o.Signed);
                    Kept("Deep", kept.Deep, o.Deep);
                    Kept("Sea", kept.Sea, o.Sea);
                    Kept("NearFlavor", kept.NearFlavor, o.NearFlavor);
                    Kept("MarshDist", kept.MarshDist, o.MarshDist);
                    Kept("MarshReach", kept.MarshReach, o.MarshReach);
                    Kept("LakeId", kept.LakeId, o.LakeId);
                    if (kept.AnyMarsh != o.AnyMarsh) differs.Add("AnyMarsh");
                    if (kept.Lakes.Count != o.Lakes.Count) differs.Add("Lakes");
                    else
                        for (int i = 0; i < o.Lakes.Count; i++)
                        {
                            LakeInfo a = kept.Lakes[i], b = o.Lakes[i];
                            if (a.Middle != b.Middle || a.Extent != b.Extent || a.Roofed != b.Roofed || a.Marshy != b.Marshy) { differs.Add("Lakes"); break; }
                        }
                    if (!moved.Contains("Frozen")) Kept("Ice", kept.Ice, o.Ice);
                    Kept("Along", kept.Along, o.Along);
                }
            }
            DevVerified++;
            if (differs.Count > 0) DevVerifyFailed++;
            Log.Message(IntegrationLog.Prefix + $"EH_LWREUSE same={differs.Count == 0} differs=[{string.Join(",", differs)}] "
                + $"readMoved=[{string.Join(",", moved)}] verified={DevVerified} failed={DevVerifyFailed}");
        }
#endif

        internal static IEnumerable<CellRect> Pieces(CellRect band)
        {
            if (band.Width >= band.Height)
            {
                for (int x = band.minX - band.minX % Section.Size; x <= band.maxX; x += Section.Size)
                {
                    int from = Math.Max(x, band.minX), to = Math.Min(x + Section.Size - 1, band.maxX);
                    yield return CellRect.FromLimits(from, band.minZ, to, band.maxZ);
                }
            }
            else
            {
                for (int z = band.minZ - band.minZ % Section.Size; z <= band.maxZ; z += Section.Size)
                {
                    int from = Math.Max(z, band.minZ), to = Math.Min(z + Section.Size - 1, band.maxZ);
                    yield return CellRect.FromLimits(band.minX, from, band.maxX, to);
                }
            }
        }

        private static IEnumerable<bool> ComputeSteps(Map map, Making made, OutsideWater prev)
        {
            FieldShape shape = FieldShape.Of(map);
            foreach (bool step in shape.ReadSteps(map)) yield return step;
            foreach (bool step in shape.OverSteps(OverReach)) yield return step;
            int w = shape.W, h = shape.H, r = shape.Ring + Section.Size + 4;
            var o = new OutsideWater { Shape = shape.Rectangle ? null : shape, R = r, W = w, H = h, GW = w + 2 * r, GH = h + 2 * r };
            int n = o.GW * o.GH;
            o.Kind = new byte[n];
            var deep = new bool[n];
            var soggy = new bool[n];
            o.Flavor = new byte[n];
            o.Roofed = new bool[n];
            o.Frozen = new bool[n];
            bool any = false;
            bool floods = ModsConfig.OdysseyActive;
            for (int z = -r; z < h + r; z++)
            {
                for (int x = -r; x < w + r; x++)
                {
                    int i = (z + r) * o.GW + (x + r);
                    var c = new IntVec3(x, 0, z);
                    TerrainDef t;
                    if (o.InMap(x, z))
                    {
                        t = map.terrainGrid.BaseTerrainAt(c);
                    }
                    else
                    {
                        IntVec3 read = shape.ClampToBounds(x, z);
                        t = HorizonWorld.BaseTerrainAt(map, read);
                        if (HorizonWorld.RockAt(map, read) != null) t = null;
                        if (t != null && floods && KindOf(t) == 0)
                        {
                            TerrainDef top = HorizonWorld.TerrainAt(map, read);
                            if (top != null && top.IsFlood && top.IsWater)
                            {
                                o.Flood ??= new TerrainDef[n];
                                o.Flood[i] = top;
                            }
                        }
                    }
                    byte k = t == null ? (byte)0 : KindOf(t);
                    o.Kind[i] = k;
                    if (k != 0 && !o.InMap(x, z) && HorizonWorld.Value(map, "water.covered", c) == 1f)
                    {
                        o.Covered ??= new bool[n];
                        o.Covered[i] = true;
                    }
                    deep[i] = k != 0 && k != 3 && (naturallyImpassable != null ? naturallyImpassable(t) : t.passability == Traversability.Impassable);
                    soggy[i] = k == 0 && t != null && (t.defName.Contains("Marsh") || t.defName.Contains("Mud"));
                    o.Flavor[i] = k != 0 && k != 4 ? FlavorOf(t) : (byte)0;
                    o.Roofed[i] = o.InMap(x, z) ? map.roofGrid.RoofAt(c)?.isNatural ?? false : HorizonWorld.RoofAt(map, c) != null;
                    o.Frozen[i] = o.InMap(x, z) ? RimWorld.TerrainDefOf.ThinIce != null && map.terrainGrid.TempTerrainAt(c) == RimWorld.TerrainDefOf.ThinIce : t?.canFreeze == true && HorizonWorld.Value(map, "surface.frozen", c) == 1f;
                    if (!o.InMap(x, z) && (k == 1 || k == 2 || k == 3)) any = true;
                }
                yield return false;
            }
            if (o.Flood != null) any = true;
            if (!any)
            {
                made.Done = true;
                yield break;
            }
            o.DeepCells = deep;
            o.Soggy = soggy;
            object field = fieldFor.Invoke(null, new object[] { map });
            o.Reused = Reusable(prev, o, (int)version.GetValue(field), (int)floodVersion.GetValue(field));
            yield return false;
            bool Water(int i) => o.Kind[i] == 1 || o.Kind[i] == 2 || o.Kind[i] == 4;
            int band = IntegrationWater.StepCells;
            if (o.Reused)
            {
                o.Signed = prev.Signed;
                o.Deep = prev.Deep;
            }
            else
            {
                var signed = new float[n];
                foreach (bool step in SignedSteps(o, i => Water(i), signed, band)) yield return step;
                o.Signed = signed;
                var deepSigned = new float[n];
                foreach (bool step in SignedSteps(o, i => Water(i) && deep[i], deepSigned, band)) yield return step;
                o.Deep = deepSigned;
            }
            if (prev != null && o.Reused && Same(prev.Frozen, o.Frozen)) o.Ice = prev.Ice;
            else
            {
                var ice = new float[n];
                if (Array.IndexOf(o.Frozen, true) >= 0)
                {
                    foreach (bool step in SignedSteps(o, i => o.Frozen[i], ice, band)) yield return step;
                }
                else Array.Fill(ice, -5.5f);
                o.Ice = ice;
            }
            if (o.Reused) o.Sea = prev.Sea;
            else
            {
                var sea = new float[n];
                foreach (bool step in IntegrationWater.DistanceSteps(sea, o.GW, o.GH, i => o.Kind[i] == 4, 18f, band)) yield return step;
                o.Sea = sea;
            }
            o.Seam = o.Shape != null ? new WaterSeam(o.Shape) : new WaterSeam(w, h);
            if (o.Shape != null) o.Seam.Over = o.OverShare;
            yield return false;
            foreach (bool step in o.Seam.CaptureSteps(field, new[] { "Corner", "DeepCorner", "IceCorner", "AlongCorner", "AwayFromSea", "NotFrozen",
                "MarshCorner", "MarshReach", "MovingNear", "StillNear", "OursNear", "MarshNear", "FlavorNear" })) yield return step;
            if (o.Reused)
            {
                o.NearFlavor = prev.NearFlavor;
                o.AnyMarsh = prev.AnyMarsh;
                o.MarshDist = prev.MarshDist;
                o.MarshReach = prev.MarshReach;
                o.LakeId = prev.LakeId;
                o.NearLake = prev.NearLake;
                o.Lakes.AddRange(prev.Lakes);
                yield return false;
            }
            else
            {
                foreach (bool step in SpreadFlavorSteps(o, band)) yield return step;
                foreach (bool step in BuildMarshSteps(o, band)) yield return step;
                foreach (bool step in FindLakeSteps(o, soggy, field, band)) yield return step;
            }

            foreach (bool step in BlindSteps(o)) yield return step;
            if (o.Blind != null) o.Seam.Over = o.OverShare;
#if EH_DEV
            if (DevBlindLog) LogBlind(o);
#endif

            o.Along = new float[n];
            var realAlong = (float[])alongCells.GetValue(field);
            if (realAlong.Length != w * h) throw new InvalidOperationException("Living Waters along grid dimensions changed.");
            for (int z = 0; z < h; z++)
                for (int x = 0; x < w; x++) o.Along[o.Idx(x, z)] = realAlong[z * w + x];
            var start = new List<(float value, float sign)>();
            int rivers = HorizonWorld.RiverCount(map);
            for (int index = 0; index < rivers; index++)
            {
                if (HorizonWorld.TryGetRiver(map, index, out Vector2 from, out Vector2 outward, out float _))
                {
                    Vector2 inward = -outward.normalized;
                    IntVec3 edge = HorizonSpace.NearestPlayable(map, new IntVec3(Mathf.FloorToInt(from.x + inward.x * 0.6f), 0, Mathf.FloorToInt(from.y + inward.y * 0.6f)));
                    IntVec3 within = HorizonSpace.NearestPlayable(map, new IntVec3(Mathf.FloorToInt(from.x + inward.x * 5f), 0, Mathf.FloorToInt(from.y + inward.y * 5f)));
                    int ex = edge.x, ez = edge.z, ix = within.x, iz = within.z;
                    float a0 = (float)alongCorner.Invoke(field, new object[] { ex + 1, ez + 1 });
                    float a1 = (float)alongCorner.Invoke(field, new object[] { ix + 1, iz + 1 });
                    start.Add((a0, a0 >= a1 ? 1f : -1f));
                }
                else start.Add((0f, 1f));
            }
            foreach (bool step in ContinueAlongSteps(map, o, start, band)) yield return step;
            o.Version = (int)version.GetValue(field);
            o.FloodVersion = (int)floodVersion.GetValue(field);
            made.Result = o;
            made.Done = true;
        }

        private static IEnumerable<bool> ContinueAlongSteps(Map map, OutsideWater o, List<(float value, float sign)> start, int stepCells)
        {
            int r = o.R, gw = o.GW, gh = o.GH, n = o.Along.Length;
            var label = new short[n];
            var path = new float[n];
            Array.Fill(label, (short)-1);
            Array.Fill(path, float.NaN);
            var spread = new Queue<int>();
            var unlabelled = new List<int>();
            bool Moving(int i) => o.Kind[i] == 2;
            bool InMapAt(int i) => o.InMap(i % gw - r, i / gw - r);
            float SignOf(int i) => label[i] >= 0 && label[i] < start.Count ? start[label[i]].sign : 1f;
            int work = 0;

            for (int gz = 0; gz < gh; gz++)
            {
                for (int gx = 0; gx < gw; gx++)
                {
                    int i = gz * gw + gx;
                    if (!Moving(i) || o.InMap(gx - r, gz - r)) continue;
                    if (HorizonWorld.TryRiverPath(map, new IntVec3(gx - r, 0, gz - r), out int ci, out float s) && ci >= 0 && ci < start.Count)
                    {
                        label[i] = (short)ci;
                        path[i] = s;
                        spread.Enqueue(i);
                    }
                    else unlabelled.Add(i);
                }
                if ((gz & 15) == 15) yield return false;
            }
            while (spread.Count > 0)
            {
                int i = spread.Dequeue();
                int x = i % gw, z = i / gw;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, nz = z + dz;
                        if (nx < 0 || nz < 0 || nx >= gw || nz >= gh) continue;
                        int j = nz * gw + nx;
                        if (label[j] >= 0 || !Moving(j) || o.InMap(nx - r, nz - r)) continue;
                        label[j] = label[i];
                        spread.Enqueue(j);
                    }
                if (++work >= stepCells / 8) { work = 0; yield return false; }
            }
            var starts = new List<Vector2>();
            for (int k = 0; k < start.Count; k++)
                starts.Add(HorizonWorld.TryGetRiver(map, k, out Vector2 from, out _, out _) ? from : new Vector2(float.NaN, float.NaN));
            foreach (int i in unlabelled)
            {
                if (label[i] >= 0) continue;
                var at = new Vector2(i % gw - r + 0.5f, i / gw - r + 0.5f);
                float best = float.PositiveInfinity;
                for (int k = 0; k < starts.Count; k++)
                {
                    float d = (starts[k] - at).sqrMagnitude;
                    if (d < best) { best = d; label[i] = (short)k; }
                }
            }
            yield return false;

            var key = new float[n];
            Array.Fill(key, float.PositiveInfinity);
            var heap = new AlongHeap();
            for (int gz = 0; gz < gh; gz++)
            {
                for (int gx = 0; gx < gw; gx++)
                {
                    int i = gz * gw + gx;
                    if (!Moving(i) || o.InMap(gx - r, gz - r)) continue;
                    float sign = SignOf(i);
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = gx + dx, nz = gz + dz;
                            if ((dx == 0 && dz == 0) || nx < 0 || nz < 0 || nx >= gw || nz >= gh) continue;
                            int j = nz * gw + nx;
                            if (!Moving(j) || !o.InMap(nx - r, nz - r) || !(Math.Abs(o.Along[j]) < 1e6f)) continue;
                            float candidate = sign * o.Along[j] + (dx != 0 && dz != 0 ? 1.4142f : 1f);
                            if (candidate < key[i]) key[i] = candidate;
                        }
                    if (key[i] < float.PositiveInfinity) heap.Push(key[i], i);
                }
                if ((gz & 15) == 15) yield return false;
            }
            while (heap.Count > 0)
            {
                heap.Pop(out float k0, out int i);
                if (k0 > key[i]) continue;
                int x = i % gw, z = i / gw;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, nz = z + dz;
                        if ((dx == 0 && dz == 0) || nx < 0 || nz < 0 || nx >= gw || nz >= gh) continue;
                        int j = nz * gw + nx;
                        if (!Moving(j) || label[j] != label[i] || o.InMap(nx - r, nz - r)) continue;
                        float candidate = k0 + (dx != 0 && dz != 0 ? 1.4142f : 1f);
                        if (candidate < key[j])
                        {
                            key[j] = candidate;
                            heap.Push(candidate, j);
                        }
                    }
                if (++work >= stepCells / 8) { work = 0; yield return false; }
            }

            var reached = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (!Moving(i) || InMapAt(i)) continue;
                if (key[i] < float.PositiveInfinity)
                {
                    o.Along[i] = SignOf(i) * key[i];
                    reached[i] = true;
                }
                else if (!float.IsNaN(path[i]) && label[i] >= 0 && label[i] < start.Count)
                {
                    o.Along[i] = start[label[i]].value + start[label[i]].sign * path[i];
                }
            }
            yield return false;

            for (int round = 0; round < 2; round++)
            {
                float[] before = (float[])o.Along.Clone();
                for (int gz = 0; gz < gh; gz++)
                {
                    for (int gx = 0; gx < gw; gx++)
                    {
                        int i = gz * gw + gx;
                        if (!reached[i]) continue;
                        float sum = 0f;
                        int count = 0;
                        for (int dz = -1; dz <= 1; dz++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = gx + dx, nz = gz + dz;
                                if (nx < 0 || nz < 0 || nx >= gw || nz >= gh) continue;
                                int j = nz * gw + nx;
                                if (!Moving(j)) continue;
                                if (o.InMap(nx - r, nz - r) ? !(Math.Abs(before[j]) < 1e6f) : !reached[j] || label[j] != label[i]) continue;
                                sum += before[j];
                                count++;
                            }
                        o.Along[i] = sum / count;
                    }
                    if ((gz & 15) == 15) yield return false;
                }
            }
        }

        internal const float BlindFrom = 1f, BlindTo = 2f;

        internal static IEnumerable<bool> BlindSteps(OutsideWater o)
        {
#if EH_DEV
            if (DevBlindOff) yield break;
#endif
            int cw = o.W + 1, done = 0;
            float[] blind = null;
            foreach ((int ex, int ez) in o.Seam.Corners())
            {
                float edge = BlindShare(BlindGap(o, ex, ez));
                if (edge > 0f)
                {
                    blind ??= new float[cw * (o.H + 1)];
                    for (int dz = 1 - OverReach; dz < OverReach; dz++)
                    {
                        int z = ez + dz;
                        if (z < 0 || z > o.H) continue;
                        for (int dx = 1 - OverReach; dx < OverReach; dx++)
                        {
                            int x = ex + dx;
                            if (x < 0 || x > o.W || !o.OnMap(x, z)) continue;
                            float t = Math.Max(Math.Abs(dx), Math.Abs(dz)) / (float)OverReach;
                            float s = edge * (1f - t * t * (3f - 2f * t));
                            int i = z * cw + x;
                            if (s > blind[i]) blind[i] = s;
                        }
                    }
                }
                if ((++done & 255) == 0) yield return false;
            }
            o.Blind = blind;
        }

        internal static float BlindGap(OutsideWater o, int x, int z) => Math.Max(
            Math.Max(Gap(o.Seam.Value("Corner", x, z), o.ShoreAt(x, z), 4f), Gap(o.Seam.Value("DeepCorner", x, z), o.DeepAt(x, z), 1.5f)),
            Math.Max(Gap(o.Seam.Value("IceCorner", x, z), o.IceAt(x, z), 4f), Gap(o.Seam.Value("MarshCorner", x, z), o.MarshAt(x, z), 4f)));

        private static float Gap(float own, float field, float top) => Math.Abs(Math.Min(own, top) - Math.Min(field, top));

        internal static float BlindShare(float gap)
        {
            float t = Mathf.Clamp01((gap - BlindFrom) / (BlindTo - BlindFrom));
            return t * t * (3f - 2f * t);
        }

#if EH_DEV
        internal static bool DevBlindLog = true;

        internal static bool DevBlindOff;

        internal static void DevRefresh(Map map) => HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));

        private static void LogBlind(OutsideWater o)
        {
            var bins = new int[7];
            float[] edges = { 0.25f, 0.5f, 1f, 1.5f, 2f, 3f };
            int count = 0, blindCorners = 0, mapCorners = 0;
            float max = 0f;
            (int x, int z) at = (0, 0);
            foreach ((int x, int z) in o.Seam.Corners())
            {
                float gap = BlindGap(o, x, z);
                int b = 0;
                while (b < edges.Length && gap >= edges[b]) b++;
                bins[b]++;
                count++;
                if (BlindShare(gap) > 0f) blindCorners++;
                if (gap > max) { max = gap; at = (x, z); }
            }
            if (o.Blind != null) foreach (float s in o.Blind) if (s > 0f) mapCorners++;
            Log.Message(IntegrationLog.Prefix + $"EH_LWBLIND edge corners={count} gaps <0.25:{bins[0]} <0.5:{bins[1]} <1:{bins[2]} <1.5:{bins[3]} <2:{bins[4]} <3:{bins[5]} >=3:{bins[6]}"
                + $" max={max:0.00} at ({at.x},{at.z}) blind edge corners={blindCorners} map corners moved={mapCorners}");

            var blind = new List<(int x, int z)>();
            foreach ((int x, int z) c in o.Seam.Corners()) if (BlindShare(BlindGap(o, c.x, c.z)) > 0f) blind.Add(c);
            var done = new bool[blind.Count];
            for (int i = 0; i < blind.Count; i++)
            {
                if (done[i]) continue;
                var run = new List<(int x, int z)> { blind[i] };
                done[i] = true;
                for (int k = 0; k < run.Count; k++)
                    for (int j = 0; j < blind.Count; j++)
                        if (!done[j] && Math.Max(Math.Abs(blind[j].x - run[k].x), Math.Abs(blind[j].z - run[k].z)) <= 2) { done[j] = true; run.Add(blind[j]); }
                int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
                float shore = 0f, deep = 0f, ice = 0f, marsh = 0f;
                foreach ((int x, int z) in run)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                    shore = Math.Max(shore, Gap(o.Seam.Value("Corner", x, z), o.ShoreAt(x, z), 4f));
                    deep = Math.Max(deep, Gap(o.Seam.Value("DeepCorner", x, z), o.DeepAt(x, z), 1.5f));
                    ice = Math.Max(ice, Gap(o.Seam.Value("IceCorner", x, z), o.IceAt(x, z), 4f));
                    marsh = Math.Max(marsh, Gap(o.Seam.Value("MarshCorner", x, z), o.MarshAt(x, z), 4f));
                }
                Log.Message(IntegrationLog.Prefix + $"EH_LWBLIND run x={minX}..{maxX} z={minZ}..{maxZ} corners={run.Count} shore={shore:0.00} deep={deep:0.00} ice={ice:0.00} marsh={marsh:0.00}");
            }
        }
#endif

        private sealed class AlongHeap
        {
            private float[] keys = new float[1024];
            private int[] cells = new int[1024];
            public int Count { get; private set; }

            public void Push(float key, int cell)
            {
                if (Count == keys.Length)
                {
                    Array.Resize(ref keys, Count * 2);
                    Array.Resize(ref cells, Count * 2);
                }
                int i = Count++;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (keys[parent] <= key) break;
                    keys[i] = keys[parent];
                    cells[i] = cells[parent];
                    i = parent;
                }
                keys[i] = key;
                cells[i] = cell;
            }

            public void Pop(out float key, out int cell)
            {
                key = keys[0];
                cell = cells[0];
                float lastKey = keys[--Count];
                int lastCell = cells[Count];
                int i = 0;
                while (true)
                {
                    int child = 2 * i + 1;
                    if (child >= Count) break;
                    if (child + 1 < Count && keys[child + 1] < keys[child]) child++;
                    if (keys[child] >= lastKey) break;
                    keys[i] = keys[child];
                    cells[i] = cells[child];
                    i = child;
                }
                keys[i] = lastKey;
                cells[i] = lastCell;
            }
        }

        private static readonly Dictionary<TerrainDef, byte> kinds = new Dictionary<TerrainDef, byte>();
        private static readonly Dictionary<TerrainDef, byte> flavors = new Dictionary<TerrainDef, byte>();

        private static byte KindOf(TerrainDef t)
        {
            if (!kinds.TryGetValue(t, out byte k))
            {
                k = (byte)classify.Invoke(null, new object[] { t });
                kinds[t] = k;
            }
            return k;
        }

        private static byte FlavorOf(TerrainDef t)
        {
            if (!flavors.TryGetValue(t, out byte f))
            {
                f = (byte)flavorOf.Invoke(null, new object[] { t });
                flavors[t] = f;
            }
            return f;
        }

        private static IEnumerable<bool> SpreadFlavorSteps(OutsideWater o, int stepCells)
        {
            o.NearFlavor = (byte[])o.Flavor.Clone();
            if (Array.TrueForAll(o.Flavor, f => f == 0)) yield break;
            int w = o.GW, work = 0;
            var prev = new byte[o.Flavor.Length];
            for (int step = 0; step < 7; step++)
            {
                Array.Copy(o.NearFlavor, prev, prev.Length);
                for (int k = 0; k < prev.Length; k++)
                {
                    if (++work == stepCells) { work = 0; yield return false; }
                    if (o.Kind[k] != 0 && o.Kind[k] != 3) continue;
                    int x = k % w;
                    byte b = prev[k];
                    if (x > 0 && prev[k - 1] > b) b = prev[k - 1];
                    if (x < w - 1 && prev[k + 1] > b) b = prev[k + 1];
                    if (k >= w && prev[k - w] > b) b = prev[k - w];
                    if (k < prev.Length - w && prev[k + w] > b) b = prev[k + w];
                    o.NearFlavor[k] = b;
                }
            }
        }

        private static IEnumerable<bool> BuildMarshSteps(OutsideWater o, int stepCells)
        {
            o.AnyMarsh = false;
            for (int i = 0; i < o.Kind.Length && !o.AnyMarsh; i++)
            {
                o.AnyMarsh = o.Kind[i] == 3;
            }
            if (!o.AnyMarsh)
            {
                o.MarshDist = new float[o.Kind.Length];
                o.MarshReach = new float[o.Kind.Length];
                for (int i = 0; i < o.Kind.Length; i++)
                {
                    o.MarshDist[i] = -6f;
                    o.MarshReach[i] = 6f;
                }
                yield break;
            }
            var dist = new float[o.Kind.Length];
            foreach (bool step in SignedSteps(o, i => o.Kind[i] != 0, dist, stepCells)) yield return step;
            o.MarshDist = dist;
            var reach = new float[o.Kind.Length];
            foreach (bool step in IntegrationWater.DistanceSteps(reach, o.GW, o.GH, i => o.Kind[i] == 3, 6f, stepCells)) yield return step;
            o.MarshReach = reach;
        }

        private static IEnumerable<bool> FindLakeSteps(OutsideWater o, bool[] soggy, object field, int stepCells)
        {
            int n = o.Kind.Length, w = o.GW, work = 0;
            o.LakeId = new int[n];
            o.NearLake = new int[n];
            for (int i = 0; i < n; i++)
            {
                o.LakeId[i] = -1;
                o.NearLake[i] = -2;
            }
            var cells = new List<int>();
            var stack = new Stack<int>();
            var band = new Dictionary<int, int>();
            var queue = new Queue<int>();
            for (int i0 = 0; i0 < n; i0++)
            {
                if (++work >= stepCells) { work = 0; yield return false; }
                if (o.Kind[i0] != 1 || o.LakeId[i0] >= 0) continue;
                int id = o.Lakes.Count;
                cells.Clear();
                o.LakeId[i0] = id;
                stack.Push(i0);
                int inMap = -1;
                float sx = 0f, sz = 0f;
                int roofed = 0;
                while (stack.Count > 0)
                {
                    int i = stack.Pop();
                    cells.Add(i);
                    int x = i % w, z = i / w;
                    sx += x - o.R;
                    sz += z - o.R;
                    if (o.Roofed[i]) roofed++;
                    if (inMap < 0 && o.InMap(x - o.R, z - o.R)) inMap = i;
                    if (x > 0) Visit(i - 1);
                    if (x < w - 1) Visit(i + 1);
                    if (z > 0) Visit(i - w);
                    if (z < o.GH - 1) Visit(i + w);
                }
                var lake = new LakeInfo();
                if (inMap >= 0)
                {
                    int mx = inMap % w - o.R, mz = inMap / w - o.R;
                    var args = new object[] { mx, mz, Vector2.zero, 0f };
                    lakeAt.Invoke(field, args);
                    lake.Middle = (Vector2)args[2];
                    lake.Extent = (float)args[3];
                    lake.Roofed = (float)caveNear.Invoke(field, new object[] { mx, mz });
                    lake.Marshy = (float)swampNear.Invoke(field, new object[] { mx, mz });
                }
                else
                {
                    lake.Middle = new Vector2(sx / cells.Count + 0.5f, sz / cells.Count + 0.5f);
                    lake.Extent = Mathf.Sqrt(cells.Count);
                    lake.Roofed = (float)roofed / cells.Count;
                    int land = 0, marsh = 0;
                    band.Clear();
                    queue.Clear();
                    foreach (int c in cells)
                    {
                        band[c] = 0;
                        queue.Enqueue(c);
                    }
                    while (queue.Count > 0)
                    {
                        int c = queue.Dequeue();
                        int d = band[c];
                        if (d >= 5) continue;
                        int cx = c % w;
                        for (int dir = 0; dir < 4; dir++)
                        {
                            if ((dir == 0 && cx == 0) || (dir == 1 && cx == w - 1) || (dir == 2 && c < w) || (dir == 3 && c >= n - w)) continue;
                            int nb = dir == 0 ? c - 1 : dir == 1 ? c + 1 : dir == 2 ? c - w : c + w;
                            if (band.ContainsKey(nb) || (o.Kind[nb] != 0 && o.Kind[nb] != 3)) continue;
                            band[nb] = d + 1;
                            queue.Enqueue(nb);
                            if (o.Kind[nb] == 3 || soggy[nb]) marsh++;
                            else land++;
                        }
                    }
                    lake.Marshy = land + marsh > 0 ? (float)marsh / (land + marsh) : 0f;
                }
                o.Lakes.Add(lake);
                work += cells.Count * (inMap >= 0 ? 1 : 4);

                void Visit(int j)
                {
                    if (o.Kind[j] == 1 && o.LakeId[j] < 0)
                    {
                        o.LakeId[j] = id;
                        stack.Push(j);
                    }
                }
            }
        }

        private static float[] Signed(OutsideWater o, Func<int, bool> water)
        {
            var d = new float[o.GW * o.GH];
            foreach (bool _ in SignedSteps(o, water, d, IntegrationWater.StepCells)) { }
            return d;
        }

        private static IEnumerable<bool> SignedSteps(OutsideWater o, Func<int, bool> water, float[] d, int stepCells)
        {
            var toLand = new float[d.Length];
            var toWater = new float[d.Length];
            foreach (bool step in IntegrationWater.DistanceSteps(toLand, o.GW, o.GH, i => !water(i), 32f, stepCells)) yield return step;
            foreach (bool step in IntegrationWater.DistanceSteps(toWater, o.GW, o.GH, water, 6f, stepCells)) yield return step;
            for (int i = 0, work = 0; i < d.Length; i++)
            {
                d[i] = water(i) ? toLand[i] - 0.5f : 0.5f - toWater[i];
                if (++work == stepCells) { work = 0; yield return false; }
            }
            foreach (bool step in WaterFieldMath.BlurSteps(d, o.GW, o.GH, stepCells)) yield return step;
            foreach (bool step in WaterFieldMath.BlurSteps(d, o.GW, o.GH, stepCells)) yield return step;
        }

        public static bool KindPrefix(int __0, int __1, ref byte __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Kind[o.Idx(__0, __1)];
            return false;
        }

        public static bool CornerPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = o.Seam.Connect("Corner", __0, __1, o.ShoreAt);
            return false;
        }

        public static bool DeepCornerPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = o.Seam.Connect("DeepCorner", __0, __1, o.DeepAt);
            return false;
        }

        public static bool AlongCornerPrefix(object __instance, int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null)
            {
                o = EdgeRowWater(__instance, __0, __1);
                if (o == null) return true;
            }
            else if (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1)) return true;
            else if (o.Shape != null)
            {
                __result = o.Seam.Connect("AlongCorner", __0, __1, o.AlongAt);
                return false;
            }
            __result = o.AlongAt(__0, __1);
            return false;
        }

        internal static bool OverOn { get; private set; }

        private static int ownOnly;
        private static object innerField;
        private static OutsideWater innerWater;
        private static bool innerKnown;

        private static IEnumerable<bool> OwnOnly(IEnumerable<bool> steps)
        {
            using IEnumerator<bool> e = steps.GetEnumerator();
            while (true)
            {
                bool more;
                ownOnly++;
                try { more = e.MoveNext(); }
                finally { ownOnly--; }
                if (!more) yield break;
                yield return e.Current;
            }
        }

        private static OutsideWater Inner(object field)
        {
            if (ownOnly > 0 || field == null || !OverOn) return null;
            if (!innerKnown || !ReferenceEquals(field, innerField))
            {
                innerField = field;
                innerKnown = true;
                Map map = fieldMap(field);
                OutsideWater found = map == null ? null : waters.Current(map);
                innerWater = found != null && (found.Shape != null || found.Blind != null) && HorizonInfo.IsActive(map) ? found : null;
            }
            return innerWater;
        }

        private static bool Fresh(OutsideWater o, object field) => versionOf(field) == o.Version;

        private static void Forget()
        {
            innerField = null;
            innerWater = null;
            innerKnown = false;
        }

        private static void Over(object field, int x, int z, ref float result, Func<OutsideWater, int, int, float> extended)
        {
            if (Building != null) return;
            OutsideWater o = Inner(field);
            if (o == null) return;
            float share = o.OverShare(x, z);
            if (share > 0f && Fresh(o, field)) result = WaterSeam.Mix(result, extended(o, x, z), share);
        }

        public static void CornerOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.ShoreAt(x, z));
        public static void DeepCornerOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.DeepAt(x, z));
        public static void IceCornerOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.IceAt(x, z));
        public static void AlongCornerOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.AlongAt(x, z));
        public static void AwayFromSeaOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.SeaAt(x, z));
        public static void MarshCornerOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.MarshAt(x, z));
        public static void MarshReachOver(object __instance, int __0, int __1, ref float __result) => Over(__instance, __0, __1, ref __result, (o, x, z) => o.MarshReachAt(x, z));

        private static void RebuildOverRows(Map map, OutsideWater o)
        {
            if (!OverOn || o == null || o.Shape == null && o.Blind == null || map?.mapDrawer == null) return;
            try
            {
                var seen = new HashSet<Section>();
                for (int z = 0; z < o.H; z++)
                    for (int x = 0; x < o.W; x++)
                    {
                        if (!o.OverNear(x, z)) continue;
                        Section section = map.mapDrawer.SectionAt(new IntVec3(x, 0, z));
                        if (section == null || !seen.Add(section)) continue;
                        SectionLayer layer = section.GetLayer(layerType);
                        if (layer != null) layerFieldVersion.SetValue(layer, int.MinValue);
                    }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Living Waters: making the map's rows along a level's edge again failed; they keep Living Waters' own water until it redraws them. " + ex, 0x45484C58);
            }
        }

        private static OutsideWater EdgeRowWater(object field, int x, int z)
        {
            if (fieldMap == null || field == null) return null;
            Map map = fieldMap(field);
            if (map == null) return null;
            IntVec3 size = map.Size;
            if (x > 0 && z > 0 && x < size.x && z < size.z || x < 0 || z < 0 || x > size.x || z > size.z) return null;
            OutsideWater o = waters.Current(map);
            if (o == null || o.Shape != null || o.W != size.x || o.H != size.z || (int)version.GetValue(field) != o.Version
                || !HorizonInfo.IsActive(map)) return null;
            return o;
        }

        private static void RebuildEdgeRows(Map map)
        {
            if (layerFieldVersion == null || map?.mapDrawer == null) return;
            try
            {
                IntVec3 size = map.Size;
                var seen = new HashSet<Section>();
                for (int x = 0; x < size.x; x++) { Mark(new IntVec3(x, 0, 0)); Mark(new IntVec3(x, 0, size.z - 1)); }
                for (int z = 0; z < size.z; z++) { Mark(new IntVec3(0, 0, z)); Mark(new IntVec3(size.x - 1, 0, z)); }
                void Mark(IntVec3 c)
                {
                    Section section = map.mapDrawer.SectionAt(c);
                    if (section == null || !seen.Add(section)) return;
                    SectionLayer layer = section.GetLayer(layerType);
                    if (layer != null) layerFieldVersion.SetValue(layer, int.MinValue);
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(IntegrationLog.Prefix + "Living Waters: making the map's edge rows again failed; they keep Living Waters' own pattern until it redraws them. " + ex, 0x45484C57);
            }
        }

        public static bool IceCornerPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = o.Seam.Connect("IceCorner", __0, __1, o.IceAt);
            return false;
        }

        public static bool FrozenPrefix(int __0, int __1, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Frozen[o.Idx(__0, __1)];
            return false;
        }

        public static bool AwayFromSeaPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = Mathf.Clamp01(o.Seam.Connect("AwayFromSea", __0, __1, o.SeaAt));
            return false;
        }

        public static bool NotFrozenPrefix(object __instance, int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null)
            {
                o = Inner(__instance);
                if (o == null || o.OverShare(__0, __1) < 1f || !Fresh(o, __instance)) return true;
                __result = o.NotFrozenAt(__0, __1);
                return false;
            }
            if (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1)) return true;
            __result = o.Seam.IsEdge(__0, __1) && o.OverShare(__0, __1) < 1f ? o.Seam.Value("NotFrozen", __0, __1) : o.NotFrozenAt(__0, __1);
            return false;
        }

        public static bool NearPrefix(object __instance, int __0, int __1, MethodBase __originalMethod, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null)
            {
                o = Inner(__instance);
                if (o == null || o.OverShare(__0, __1) < 1f || !Fresh(o, __instance)) return true;
                __result = o.NearAt(__originalMethod.Name, __0, __1);
                return false;
            }
            if (!o.Seam.IsEdge(__0, __1)) return true;
            __result = o.OverShare(__0, __1) >= 1f ? o.NearAt(__originalMethod.Name, __0, __1) : o.Seam.Value(__originalMethod.Name, __0, __1) != 0f;
            return false;
        }

        public static bool DistancePrefix(IntVec3 __0, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0.x, __0.z)) return true;
            __result = o.Signed[o.Idx(__0.x, __0.z)];
            return false;
        }

        public static bool CoveredPrefix(int __0, int __1, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.CoveredAt(__0, __1);
            return false;
        }

        public static bool RoofedPrefix(int __0, int __1, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Roofed[o.Idx(__0, __1)];
            return false;
        }

        public static bool FlavorAtPrefix(int __0, int __1, ref byte __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Flavor[o.Idx(__0, __1)];
            return false;
        }

        public static bool FlavorAroundPrefix(int __0, int __1, ref byte __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.NearFlavor[o.Idx(__0, __1)];
            return false;
        }

        public static bool FlavorNearPrefix(object __instance, int __0, int __1, ref byte __result)
        {
            OutsideWater o = Building;
            if (o == null)
            {
                o = Inner(__instance);
                if (o == null || o.OverShare(__0, __1) < 1f || !Fresh(o, __instance)) return true;
                __result = o.FlavorNearAt(__0, __1);
                return false;
            }
            if (o.Seam.IsEdge(__0, __1) && o.OverShare(__0, __1) < 1f)
            {
                __result = (byte)o.Seam.Value("FlavorNear", __0, __1);
                return false;
            }
            if (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1)) return true;
            __result = o.FlavorNearAt(__0, __1);
            return false;
        }

        public static bool MarshCornerPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = o.Seam.Connect("MarshCorner", __0, __1, o.MarshAt);
            return false;
        }

        public static bool MarshReachPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || (o.OnMap(__0, __1) && !o.Seam.IsEdge(__0, __1))) return true;
            __result = Mathf.Clamp(o.Seam.Connect("MarshReach", __0, __1, o.MarshReachAt), 0f, 6f);
            return false;
        }

        public static bool HoleNearPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            int still = 0, open = 0;
            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    if (!o.InGrid(__0 + dx, __1 + dz)) continue;
                    int i = o.Idx(__0 + dx, __1 + dz);
                    if (o.Kind[i] != 1) continue;
                    still++;
                    if (!o.Roofed[i]) open++;
                }
            }
            __result = still > 0 ? (float)open / still : 0f;
            return false;
        }

        public static bool LakeAtPrefix(int __0, int __1, ref Vector2 __2, ref float __3, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            int id = o.InGrid(__0, __1) ? o.LakeId[o.Idx(__0, __1)] : -1;
            __2 = id >= 0 ? o.Lakes[id].Middle : Vector2.zero;
            __3 = id >= 0 ? o.Lakes[id].Extent : 0f;
            __result = id >= 0;
            return false;
        }

        public static bool LakeExtentPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Nearest(__0, __1, out LakeInfo lake) ? lake.Extent : 0f;
            return false;
        }

        public static bool CaveNearPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Nearest(__0, __1, out LakeInfo lake) ? lake.Roofed : 0f;
            return false;
        }

        public static bool SwampNearPrefix(int __0, int __1, ref float __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(__0, __1)) return true;
            __result = o.Nearest(__0, __1, out LakeInfo lake) ? lake.Marshy : 0f;
            return false;
        }

        public static bool GlowHashPrefix(ref int __result)
        {
            if (Building == null) return true;
            __result = 0;
            return false;
        }

        public static void AnyMarshPostfix(ref bool __result)
        {
            if (Building != null && Building.AnyMarsh) __result = true;
        }

        public static bool CoveredNearPrefix(Vector2 __0, float __1, ref bool __result)
        {
            OutsideWater o = Building;
            if (o == null || o.InMap(Mathf.FloorToInt(__0.x), Mathf.FloorToInt(__0.y))) return true;
            __result = false;
            if (o.Covered == null) return false;
            for (int z = Mathf.FloorToInt(__0.y - __1), z1 = Mathf.FloorToInt(__0.y + __1); z <= z1 && !__result; z++)
                for (int x = Mathf.FloorToInt(__0.x - __1), x1 = Mathf.FloorToInt(__0.x + __1); x <= x1 && !__result; x++)
                    __result = !o.InMap(x, z) && o.CoveredAt(x, z);
            return false;
        }

        public static bool WaterNearPrefix(ref bool __result)
        {
            if (Building == null) return true;
            __result = true;
            return false;
        }

        public static bool IsStandInPrefix(ref bool __result)
        {
            if (Building == null) return true;
            __result = false;
            return false;
        }

        private static bool Wanted(Map map, CellRect strip)
        {
            OutsideWater o = waters.Building(map);
            return o != null && (FreshNear(o, strip) || FloodSheet && FloodNear(o, strip));
        }

        private const int PollFrames = 15;
        private const int FloodWaterReach = 16;

        private sealed class RiversWatch
        {
            internal bool Started;
            internal int LastVersion, LastIce, LastFlood, NextPoll;
        }

        private static readonly ConditionalWeakTable<Map, RiversWatch> watches = new ConditionalWeakTable<Map, RiversWatch>();

        private static void Changed(Map map, string id, CellRect area)
        {
            OutsideWater before = id == "disposed" || id == Step ? waters.Current(map) : null;
            Forget();
            if (id == "disposed")
            {
                RebuildOverRows(map, before);
                waters.Disposed(map);
                watches.Remove(map);
                sunStrips.Remove(map);
            }
            else if (id == Step)
            {
                waters.Shown(map);
                OutsideWater o = waters.Current(map);
                if (before != null && before != o && (!FieldShape.Same(before.Shape, o?.Shape) || before.Blind != null)) RebuildOverRows(map, before);
                if (o == null) return;
                if (o.Shape == null) RebuildEdgeRows(map);
                RebuildOverRows(map, o);
                object field = fieldFor.Invoke(null, new object[] { map });
                if ((int)version.GetValue(field) != o.Version || (int)floodVersion.GetValue(field) != o.FloodVersion)
                {
#if EH_DEV
                    Log.Message(IntegrationLog.Prefix + $"EH_LWASK stale {o.Version}->{version.GetValue(field)} flood {o.FloodVersion}->{floodVersion.GetValue(field)}: whole ring");
#endif
                    HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
                }
            }
#if EH_DEV
            else if (id == "surface.frozen") Log.Message(IntegrationLog.Prefix + $"EH_LWFROZEN {area}");
#endif
            else if (id == "terrain.base" && IntegrationWater.Within(map, area, 8, t => t.IsWater))
            {
                HorizonInfo.RequestRefresh(map, Owner, area);
            }
            else if (id == "terrain.top" && FloodSheet && ModsConfig.OdysseyActive && IntegrationWater.Within(map, area, FloodWaterReach, t => t.IsWater))
            {
                HorizonInfo.RequestRefresh(map, Owner, area);
            }
        }

        private static void BindAnimation()
        {
            Type materials = AccessTools.TypeByName("RimWorldRivers.RiverMaterials");
            MethodInfo frame = materials == null ? null : AccessTools.Method(materials, "FrameUpdate", new[] { typeof(Map) });
            FieldInfo pace = materials == null ? null : AccessTools.Field(materials, "Pace");
            PropertyInfo fieldPace = AccessTools.Property(fieldType, "Pace");
            if (frame == null || !frame.IsStatic || pace == null || !pace.IsStatic || pace.FieldType != typeof(float) || fieldPace?.PropertyType != typeof(float) || peek == null)
            {
                riverFrame = null;
                HorizonInfo.Report(Owner, "animation", "not recognised: outside water moves only while the map's own water is in view");
                return;
            }
            riverFrame = (Action<Map>)Delegate.CreateDelegate(typeof(Action<Map>), frame);
            peekField = (Func<Map, object>)Delegate.CreateDelegate(typeof(Func<Map, object>), peek);
            ParameterExpression o = Expression.Parameter(typeof(object)), f = Expression.Parameter(typeof(float));
            paceOf = Expression.Lambda<Func<object, float>>(Expression.Property(Expression.Convert(o, fieldType), fieldPace), o).Compile();
            setPace = Expression.Lambda<Action<float>>(Expression.Assign(Expression.Field(null, pace), f), f).Compile();
        }

        private static void Animate(Map map)
        {
            try
            {
                object field = peekField(map);
                setPace(field == null ? 1f : paceOf(field));
                riverFrame(map);
            }
            catch (Exception ex)
            {
                riverFrame = null;
                Log.Error(IntegrationLog.Prefix + "Living Waters outside: moving its water materials failed; outside water now moves only with the map's. " + ex);
            }
        }

        private static Func<SectionLayer, bool> sunMoved;
        private static Action<SectionLayer, bool> rebuildLayer;
        private static AccessTools.FieldRef<object, float> sunExtent;
        private static AccessTools.FieldRef<object, Vector2> sunBuilt, sunMiddle;
        private static Func<Vector2> sunOffset;
        private static Func<bool> takeRebuild;
        private static Func<int> slotsUsed;
        private static AccessTools.FieldRef<SectionLayer, Section> riversSection;

        private const int SunCheckFrames = 10;
        private const int SunViewMargin = 2;

        internal const int SunSlotsPerFrame = 3;
        internal const int SunSectionCells = Section.Size * Section.Size;

        internal static string SunDetail { get; private set; } = "off";
        internal static int SunRebuilds, SunChecks;
        internal static double SunMs, SunMaxMs;
#if EH_DEV
        internal static double SunFrameMaxMs;
        internal static readonly int[] SunSlotsCharged = new int[SunSlotsPerFrame + 1];
        internal static int SunWaitFrames, SunWaitMax;
#endif

        private sealed class SunStrips
        {
            internal readonly List<SectionLayer> Layers = new List<SectionLayer>();
            internal readonly HashSet<SectionLayer> Known = new HashSet<SectionLayer>();
            internal readonly Queue<SectionLayer> Due = new Queue<SectionLayer>();
            internal int NextCheck;
            internal bool Checked;
            internal Vector2 LastSun;
            internal CellRect LastView;
#if EH_DEV
            internal readonly Dictionary<SectionLayer, int> RebuiltAt = new Dictionary<SectionLayer, int>();
            internal int Waited;
#endif
        }

        private static readonly ConditionalWeakTable<Map, SunStrips> sunStrips = new ConditionalWeakTable<Map, SunStrips>();

        internal static string BindSun(Type layer)
        {
            sunMoved = null;
            if (layer == null) return "SectionLayer_Rivers missing";
            MethodInfo moved = AccessTools.DeclaredMethod(layer, "SunMoved", Type.EmptyTypes);
            MethodInfo rebuild = AccessTools.DeclaredMethod(layer, "Rebuild", new[] { typeof(bool) });
            FieldInfo extent = AccessTools.DeclaredField(layer, "sunLakeExtent"), built = AccessTools.DeclaredField(layer, "sunOffsetBuilt"),
                middle = AccessTools.DeclaredField(layer, "sunLakeMiddle");
            PropertyInfo offset = AccessTools.Property(AccessTools.TypeByName("RimWorldRivers.RiverMaterials"), "SunOffset");
            Type dev = AccessTools.TypeByName("RimWorldRivers.RiversDev");
            MethodInfo take = AccessTools.Method(dev, "TakeRebuild", Type.EmptyTypes);
            if (moved == null || moved.IsStatic || moved.ReturnType != typeof(bool) || rebuild == null || rebuild.IsStatic
                || extent?.FieldType != typeof(float) || built?.FieldType != typeof(Vector2) || middle?.FieldType != typeof(Vector2)
                || offset?.PropertyType != typeof(Vector2) || offset.GetGetMethod(true)?.IsStatic != true) return "SunMoved, Rebuild or the sun fields missing";
            if (AccessTools.Field(typeof(SectionLayer), "section")?.FieldType != typeof(Section)) return "SectionLayer.section missing";
            ParameterExpression l = Expression.Parameter(typeof(SectionLayer)), force = Expression.Parameter(typeof(bool));
            Func<SectionLayer, bool> movedCall = Expression.Lambda<Func<SectionLayer, bool>>(Expression.Call(Expression.Convert(l, layer), moved), l).Compile();
            rebuildLayer = Expression.Lambda<Action<SectionLayer, bool>>(Expression.Call(Expression.Convert(l, layer), rebuild, force), l, force).Compile();
            sunExtent = AccessTools.FieldRefAccess<float>(layer, "sunLakeExtent");
            sunBuilt = AccessTools.FieldRefAccess<Vector2>(layer, "sunOffsetBuilt");
            sunMiddle = AccessTools.FieldRefAccess<Vector2>(layer, "sunLakeMiddle");
            sunOffset = Expression.Lambda<Func<Vector2>>(Expression.Property(null, offset)).Compile();
            takeRebuild = take != null && take.IsStatic && take.ReturnType == typeof(bool) ? (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), take) : null;
            slotsUsed = takeRebuild != null ? SlotCounter(dev) : null;
            riversSection = AccessTools.FieldRefAccess<SectionLayer, Section>("section");
            sunMoved = movedCall;
            return null;
        }

        private static Func<int> SlotCounter(Type dev)
        {
            FieldInfo frame = AccessTools.DeclaredField(dev, "rebuildFrame"), count = AccessTools.DeclaredField(dev, "rebuilds");
            if (frame == null || !frame.IsStatic || frame.FieldType != typeof(int) || count == null || !count.IsStatic || count.FieldType != typeof(int)) return null;
            Expression now = Expression.Property(null, AccessTools.PropertyGetter(typeof(Time), nameof(Time.frameCount)));
            return Expression.Lambda<Func<int>>(Expression.Condition(Expression.Equal(Expression.Field(null, frame), now), Expression.Field(null, count), Expression.Constant(0))).Compile();
        }

        internal static int SunSlots(CellRect strip) => Math.Min(SunSlotsPerFrame, Math.Max(1, (strip.Area + SunSectionCells - 1) / SunSectionCells));

        internal static bool TakeSunSlots(int slots)
        {
            if (takeRebuild == null) return true;
            if (slotsUsed != null && slotsUsed() + slots > SunSlotsPerFrame) return false;
            for (int i = 0; i < slots; i++)
                if (!takeRebuild()) return false;
            return true;
        }

        private static void PatchSun(Harmony harmony, string bound)
        {
            MethodInfo regenerate = AccessTools.DeclaredMethod(layerType, "Regenerate", Type.EmptyTypes);
            if (bound == null && regenerate == null) bound = "SectionLayer_Rivers.Regenerate missing";
            if (bound != null)
            {
                sunMoved = null;
                SunDetail = "not recognised (" + bound + "): the outside sun disc stays where its strip was made";
#if EH_DEV
                Log.Message(IntegrationLog.Prefix + "EH_LWSUN " + SunDetail);
#endif
                return;
            }
            harmony.Patch(regenerate, postfix: new HarmonyMethod(typeof(Compat_LivingWaters), nameof(SunRegeneratePostfix)) { priority = Priority.Last });
            SunDetail = "follows the sun" + (takeRebuild == null ? " (Living Waters' rebuild budget not found: one strip a frame)"
                : slotsUsed == null ? " (Living Waters' rebuild counter not found: slots taken one by one)" : "");
#if EH_DEV
            Log.Message(IntegrationLog.Prefix + "EH_LWSUN " + SunDetail);
#endif
        }

        public static void SunRegeneratePostfix(SectionLayer __instance)
        {
            if (Building == null || sunMoved == null) return;
            try
            {
                if (!(sunExtent(__instance) > 0f)) return;
                Map map = riversSection(__instance)?.map;
                if (map == null || IntegrationWater.AnyPlayable(map, riversSection(__instance).CellRect)) return;
                SunStrips s = sunStrips.GetOrCreateValue(map);
                if (!s.Known.Add(__instance)) return;
                s.Layers.Add(__instance);
                if (s.Layers.Count > 256) Prune(s);
            }
            catch (Exception ex) { SunFail("finding the outside lakes' sun disc", ex); }
        }

        private static void Prune(SunStrips s)
        {
            for (int i = s.Layers.Count - 1; i >= 0; i--)
            {
                SectionLayer layer = s.Layers[i];
                if (layer.subMeshes.Count > 0 && sunExtent(layer) > 0f) continue;
                s.Layers.RemoveAt(i);
                s.Known.Remove(layer);
#if EH_DEV
                s.RebuiltAt.Remove(layer);
#endif
            }
        }

        private static void FollowSun(Map map, CellRect view, SunStrips s)
        {
            if (HorizonInfo.IsBuilding(map)) return;
#if EH_DEV
            long frameStarted = Stopwatch.GetTimestamp();
#endif
            try
            {
                if (s.Due.Count > 0)
                {
                    RebuildDue(map, s);
                    return;
                }
                int frame = Time.frameCount;
                if (frame < s.NextCheck) return;
                s.NextCheck = frame + SunCheckFrames;
                Vector2 sun = sunOffset();
                if (s.Checked && sun == s.LastSun && view == s.LastView) return;
                s.Checked = true;
                s.LastSun = sun;
                s.LastView = view;
                SunChecks++;
                Prune(s);
                CellRect seen = view.ExpandedBy(SunViewMargin);
                foreach (SectionLayer layer in s.Layers)
                {
                    if (!layer.Visible || !riversSection(layer).CellRect.Overlaps(seen)) continue;
                    if (sunMoved(layer)) s.Due.Enqueue(layer);
                }
                if (s.Due.Count > 0) RebuildDue(map, s);
            }
            catch (Exception ex) { SunFail("moving the outside lakes' sun disc", ex); }
#if EH_DEV
            finally
            {
                double frameMs = (Stopwatch.GetTimestamp() - frameStarted) * 1000.0 / Stopwatch.Frequency;
                if (frameMs > SunFrameMaxMs) SunFrameMaxMs = frameMs;
            }
#endif
        }

        private static void RebuildDue(Map map, SunStrips s)
        {
            SectionLayer layer;
            while (true)
            {
                if (s.Due.Count == 0) return;
                layer = s.Due.Peek();
                if (layer.subMeshes.Count > 0 && sunExtent(layer) > 0f) break;
                s.Due.Dequeue();
#if EH_DEV
                s.Waited = 0;
#endif
            }
            int slots = SunSlots(riversSection(layer).CellRect);
            if (!TakeSunSlots(slots))
            {
#if EH_DEV
                s.Waited++;
                SunWaitFrames++;
                if (s.Waited > SunWaitMax) SunWaitMax = s.Waited;
#endif
                return;
            }
            s.Due.Dequeue();
#if EH_DEV
            s.Waited = 0;
            SunSlotsCharged[slots]++;
#endif
            IDisposable scope = HorizonExtensions.Enter(map, WaterScope);
            if (scope == null)
            {
                s.Due.Clear();
                return;
            }
            long started = Stopwatch.GetTimestamp();
            try { rebuildLayer(layer, true); }
            finally { scope.Dispose(); }
            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            SunRebuilds++;
            SunMs += ms;
            if (ms > SunMaxMs) SunMaxMs = ms;
#if EH_DEV
            s.RebuiltAt[layer] = Time.frameCount;
#endif
            HorizonInfo.Report(Owner, "sun outside", $"{SunDetail}: {SunRebuilds} strips made again, {SunMs / SunRebuilds:F2} ms avg, {SunMaxMs:F2} ms max ({SunChecks} looks)");
        }

        private static void SunFail(string what, Exception ex)
        {
            if (sunMoved == null) return;
            sunMoved = null;
            Log.Error(IntegrationLog.Prefix + "Living Waters outside: " + what + " failed; the outside sun disc stays where its strip was made. " + ex);
            SunDetail = "off: " + what + " failed (see the log)";
            HorizonInfo.Report(Owner, "sun outside", SunDetail);
        }

#if EH_DEV
        internal static IEnumerable<string> DevSunReport(Map map)
        {
            yield return $"EH_LWSUN {SunDetail}; rebuilds={SunRebuilds} looks={SunChecks} ms avg={(SunRebuilds > 0 ? SunMs / SunRebuilds : 0):F3} max={SunMaxMs:F3}"
                + $" frameMaxMs={SunFrameMaxMs:F3} slots(1/2/3)={SunSlotsCharged[1]}/{SunSlotsCharged[2]}/{SunSlotsCharged[3]}"
                + $" waitFrames={SunWaitFrames} waitMax={SunWaitMax} lwUsedNow={(slotsUsed != null ? slotsUsed().ToString() : "unread")}"
                + (sunOffset != null ? $" sunOffset={sunOffset()}" : "") + $" frame={Time.frameCount}";
            if (sunMoved == null || sunExtent == null) yield break;
            if (sunStrips.TryGetValue(map, out SunStrips s))
            {
                foreach (SectionLayer layer in s.Layers)
                {
                    yield return "EH_LWSUN outside " + DevDisc(layer) + "; rebuilt "
                        + (s.RebuiltAt.TryGetValue(layer, out int at) ? (Time.frameCount - at) + " frames ago" : "never (as made)");
                }
                yield return $"EH_LWSUN due={s.Due.Count} followed={s.Layers.Count} firstWaited={s.Waited}"
                    + (s.Due.Count > 0 ? $" firstSlots={SunSlots(riversSection(s.Due.Peek()).CellRect)}" : "");
            }
            else yield return "EH_LWSUN no outside lake strip with a sun disc on this map";
        }

        internal static Type DevLayerType => layerType;

        internal static string DevDisc(SectionLayer layer)
        {
            if (layer == null || sunMoved == null || !(sunExtent(layer) > 0f)) return null;
            float extent = sunExtent(layer);
            Vector2 middle = sunMiddle(layer), madeAt = middle + sunBuilt(layer) * extent, nowAt = middle + sunOffset() * extent;
            return $"strip={riversSection(layer).CellRect} live={layer.subMeshes.Count > 0} extent={extent:F1} middle={middle} "
                + $"disc made at {madeAt} now {nowAt} off by {(nowAt - madeAt).magnitude:F2} cells";
        }

        internal static void DevSunLook(Map map)
        {
            if (sunStrips.TryGetValue(map, out SunStrips s))
            {
                s.Checked = false;
                s.NextCheck = 0;
            }
        }
#endif

        private static void BeforeDraw(Map map, CellRect view)
        {
            if (riverFrame != null && waters.Current(map) != null) Animate(map);
            if (sunMoved != null && sunStrips.TryGetValue(map, out SunStrips sun) && sun.Layers.Count > 0) FollowSun(map, view, sun);
            RiversWatch watch = watches.GetOrCreateValue(map);
            if (Time.frameCount < watch.NextPoll) return;
            watch.NextPoll = Time.frameCount + PollFrames;
            object field = (peek ?? fieldFor).Invoke(null, new object[] { map });
            if (field == null) return;
            int v = (int)version.GetValue(field), ice = (int)iceVersion.GetValue(field), flood = (int)floodVersion.GetValue(field);
            if (watch.Started)
            {
                if (v != watch.LastVersion || flood != watch.LastFlood)
                {
#if EH_DEV
                    Log.Message(IntegrationLog.Prefix + $"EH_LWASK version {watch.LastVersion}->{v} flood {watch.LastFlood}->{flood}: whole ring");
#endif
                    HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
                }
                else if (ice != watch.LastIce)
                {
                    FieldShape shape = FieldShape.Of(map);
                    int w = shape.W, h = shape.H, d = waters.Current(map)?.Blind != null ? OverReach : 10;
                    CellRect[] bands = waters.Current(map)?.Shape != null ? new[] { new CellRect(0, 0, w, h) }
                        : new[] { new CellRect(0, 0, w, d), new CellRect(0, h - d, w, d), new CellRect(0, 0, d, h), new CellRect(w - d, 0, d, h) };
                    foreach (CellRect band in bands)
                    {
                        if (iceTouchedSince == null)
                        {
                            HorizonInfo.RequestRefresh(map, Owner, band);
                            continue;
                        }
                        if (!(bool)iceTouchedSince.Invoke(field, new object[] { watch.LastIce, band })) continue;
                        foreach (CellRect piece in bands.Length == 1 ? new[] { band } : Pieces(band))
                        {
                            if (bands.Length > 1 && !(bool)iceTouchedSince.Invoke(field, new object[] { watch.LastIce, piece })) continue;
#if EH_DEV
                            Log.Message(IntegrationLog.Prefix + $"EH_LWASK ice {watch.LastIce}->{ice} piece {piece}");
#endif
                            HorizonInfo.RequestRefresh(map, Owner, piece);
                        }
                    }
                }
            }
            watch.Started = true;
            watch.LastVersion = v;
            watch.LastIce = ice;
            watch.LastFlood = flood;
        }

        private static bool FreshNear(OutsideWater o, CellRect strip)
        {
            foreach (IntVec3 c in strip.ExpandedBy(4))
            {
                byte k = o.Kind[o.Idx(c.x, c.z)];
                if (k == 1 || k == 2 || k == 3) return true;
            }
            return false;
        }

    }
}
