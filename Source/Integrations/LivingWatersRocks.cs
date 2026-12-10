using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class LivingWatersRocks
    {
        internal static string Detail = "not set up";
        private static bool on;
        private static Type rocksType, fieldType;
        private static ConstructorInfo make;
        private static AccessTools.FieldRef<object, int> versionRef;
        private static AccessTools.FieldRef<object, Map> mapRef;
        private static readonly PropertyInfo[] lists = new PropertyInfo[4];
        private static readonly Func<object, int>[] readX = new Func<object, int>[4], readZ = new Func<object, int>[4];
        private static readonly Action<object, int, int>[] move = new Action<object, int, int>[4];
        private static Func<object, int, int, bool> isDeep;
        private static Func<object, int, int, Vector2> flowWide;
        private static MethodInfo fieldFor;
        private static PropertyInfo settings;
        private static FieldInfo rocksOn;

        private static int dx, dz, sizeX, sizeZ;
        private static Map passMap;
        private static Compat_LivingWaters.OutsideWater passWater;

        private const int Tile = 16, Margin = 6;

        internal static string Enable(Harmony harmony, Type field, MethodInfo fieldForMap, PropertyInfo riversSettings)
        {
            on = false;
            try
            {
                string why = Set(harmony, field, fieldForMap, riversSettings);
                Detail = why == null ? "on" : "off: " + why;
                on = why == null;
                return why;
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Living Waters' rocks outside could not be set up and stay off. " + ex);
                Detail = "off: setup failed (" + ex.GetType().Name + ")";
                return Detail;
            }
        }

        private static string Set(Harmony harmony, Type field, MethodInfo fieldForMap, PropertyInfo riversSettings)
        {
            fieldType = field;
            fieldFor = fieldForMap;
            settings = riversSettings;
            rocksOn = riversSettings == null ? null : AccessTools.Field(riversSettings.PropertyType, "rocks");
            if (rocksOn != null && rocksOn.FieldType != typeof(bool)) rocksOn = null;
            rocksType = AccessTools.TypeByName("RimWorldRivers.RiverRocks");
            if (rocksType == null) return "RiverRocks not found";
            make = AccessTools.Constructor(rocksType, new[] { typeof(Map) });
            FieldInfo version = AccessTools.Field(rocksType, "version"), map = AccessTools.Field(rocksType, "map");
            MethodInfo forMap = AccessTools.Method(rocksType, "For", new[] { typeof(Map), fieldType });
            if (make == null || version?.FieldType != typeof(int) || map?.FieldType != typeof(Map) || forMap == null || forMap.ReturnType != rocksType)
                return "RiverRocks' members changed";
            versionRef = AccessTools.FieldRefAccess<object, int>(version);
            mapRef = AccessTools.FieldRefAccess<object, Map>(map);
            string[] names = { "Rocks", "Corners", "Crests", "Steps" };
            for (int i = 0; i < 4; i++)
            {
                lists[i] = AccessTools.Property(rocksType, names[i]);
                Type item = lists[i]?.PropertyType.IsGenericType == true ? lists[i].PropertyType.GetGenericArguments()[0] : null;
                if (item == null || !typeof(IList).IsAssignableFrom(lists[i].PropertyType)) return names[i] + " is not a list";
                FieldInfo fx = AccessTools.Field(item, "x"), fz = AccessTools.Field(item, "z"), fat = AccessTools.Field(item, "at");
                if (!item.IsValueType || fx?.FieldType != typeof(int) || fz?.FieldType != typeof(int) || fat?.FieldType != typeof(Vector2))
                    return names[i] + " has no x, z, at";
                readX[i] = Reader(item, fx);
                readZ[i] = Reader(item, fz);
                move[i] = Mover(item, fx, fz, fat);
            }
            var two = new[] { typeof(int), typeof(int) };
            MethodInfo deep = AccessTools.Method(fieldType, "IsDeep", two), flow = AccessTools.Method(fieldType, "FlowWide", two);
            if (deep?.ReturnType != typeof(bool) || flow?.ReturnType != typeof(Vector2)) return "WaterField.IsDeep or FlowWide changed";
            isDeep = (Func<object, int, int, bool>)Caller(deep, typeof(Func<object, int, int, bool>));
            flowWide = (Func<object, int, int, Vector2>)Caller(flow, typeof(Func<object, int, int, Vector2>));

            var originals = new (string name, Type[] args, string stub)[]
            {
                ("Refresh", new[] { fieldType }, nameof(RRefresh)),
                ("FindCorners", new[] { fieldType, typeof(bool[]) }, nameof(RFindCorners)),
                ("FindBigRocks", new[] { fieldType, typeof(int), typeof(bool[]) }, nameof(RFindBigRocks)),
                ("FindSteps", new[] { fieldType, typeof(int), typeof(bool[]) }, nameof(RFindSteps)),
                ("FindCrests", new[] { fieldType, typeof(int) }, nameof(RFindCrests)),
                ("TakeRow", new[] { typeof(bool[]), typeof(Vector2), typeof(Vector2), typeof(float) }, nameof(RTakeRow)),
                ("SpanAcross", new[] { fieldType, typeof(Vector2), typeof(Vector2) }, nameof(RSpanAcross)),
                ("Fits", new[] { fieldType, typeof(int), typeof(int), typeof(float) }, nameof(RFits)),
                ("ChestDeep", new[] { typeof(TerrainGrid), typeof(int), typeof(int) }, nameof(RChestDeep)),
            };
            Copies.Clear();
            foreach ((string name, Type[] args, string stub) in originals)
            {
                MethodInfo original = AccessTools.Method(rocksType, name, args);
                MethodInfo standIn = AccessTools.Method(typeof(LivingWatersRocks), stub);
                if (original == null) return "RiverRocks." + name + " changed";
                if (original.ReturnType != standIn.ReturnType) return "RiverRocks." + name + " returns another type";
                Copies[original] = standIn;
            }
            var rewrite = AccessTools.Method(typeof(LivingWatersRocks), nameof(Rewrite));
            foreach (KeyValuePair<MethodInfo, MethodInfo> copy in Copies)
            {
                refused = null;
                try
                {
                    Harmony.ReversePatch(copy.Key, new HarmonyMethod(copy.Value), rewrite);
                }
                catch (Exception) when (refused != null)
                {
                    return refused;
                }
            }
            harmony.Patch(forMap, prefix: new HarmonyMethod(typeof(LivingWatersRocks), nameof(ForPrefix)));
            return null;
        }

        private static Func<object, int> Reader(Type item, FieldInfo f)
        {
            var method = new DynamicMethod("EndlessHorizon_LW_Read_" + f.Name, typeof(int), new[] { typeof(object) }, typeof(LivingWatersRocks).Module, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Unbox, item);
            il.Emit(OpCodes.Ldfld, f);
            il.Emit(OpCodes.Ret);
            return (Func<object, int>)method.CreateDelegate(typeof(Func<object, int>));
        }

        private static Action<object, int, int> Mover(Type item, FieldInfo fx, FieldInfo fz, FieldInfo fat)
        {
            var method = new DynamicMethod("EndlessHorizon_LW_Move", typeof(void), new[] { typeof(object), typeof(int), typeof(int) },
                typeof(LivingWatersRocks).Module, true);
            ILGenerator il = method.GetILGenerator();
            foreach ((FieldInfo f, OpCode by) in new[] { (fx, OpCodes.Ldarg_1), (fz, OpCodes.Ldarg_2) })
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox, item);
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldfld, f);
                il.Emit(by);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stfld, f);
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Unbox, item);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldfld, fat);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Conv_R4);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Conv_R4);
            il.Emit(OpCodes.Newobj, typeof(Vector2).GetConstructor(new[] { typeof(float), typeof(float) }));
            il.Emit(OpCodes.Call, typeof(Vector2).GetMethod("op_Addition", new[] { typeof(Vector2), typeof(Vector2) }));
            il.Emit(OpCodes.Stfld, fat);
            il.Emit(OpCodes.Ret);
            return (Action<object, int, int>)method.CreateDelegate(typeof(Action<object, int, int>));
        }

        private static Delegate Caller(MethodInfo m, Type delegateType)
        {
            var method = new DynamicMethod("EndlessHorizon_LW_" + m.Name, m.ReturnType, new[] { typeof(object), typeof(int), typeof(int) },
                typeof(LivingWatersRocks).Module, true);
            ILGenerator il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, m.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Callvirt, m);
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate(delegateType);
        }

        private static readonly Dictionary<MethodInfo, MethodInfo> Copies = new Dictionary<MethodInfo, MethodInfo>();
        private static string refused;

        private static Exception Stub() => new NotImplementedException("Endless Horizon: a copy of Living Waters' rock finder was not made");

        [MethodImpl(MethodImplOptions.NoInlining)] private static void RRefresh(object self, object field) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RFindCorners(object self, object field, bool[] taken) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RFindBigRocks(object self, object field, int seed, bool[] taken) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RFindSteps(object self, object field, int seed, bool[] taken) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RFindCrests(object self, object field, int seed) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static void RTakeRow(object self, bool[] taken, Vector2 start, Vector2 across, float span) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static float RSpanAcross(object field, Vector2 start, Vector2 across) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RFits(object field, int x, int z, float fromBank) => throw Stub();
        [MethodImpl(MethodImplOptions.NoInlining)] private static bool RChestDeep(TerrainGrid grid, int x, int z) => throw Stub();

        public static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
        {
            var output = new List<CodeInstruction>();
            LocalBuilder first = null, second = null;
            foreach (CodeInstruction ci in instructions)
            {
                if ((ci.opcode != OpCodes.Call && ci.opcode != OpCodes.Callvirt) || !(ci.operand is MethodInfo m))
                {
                    output.Add(ci);
                    continue;
                }
                Type t = m.DeclaringType;
                ParameterInfo[] p = m.GetParameters();
                if (Copies.TryGetValue(m, out MethodInfo standIn))
                {
                    output.Add(Swap(ci, standIn));
                }
                else if (t == typeof(Map))
                {
                    if (m.Name != "get_Size") throw Refuse(original, m);
                    output.Add(Swap(ci, Self(nameof(Size))));
                }
                else if (t == fieldType)
                {
                    if (p.Length == 0) output.Add(ci);
                    else if (m.Name == "IsDeep" && TwoInts(p)) output.Add(Swap(ci, Self(nameof(IsDeepAt))));
                    else if (m.Name == "FlowWide" && TwoInts(p)) output.Add(Swap(ci, Self(nameof(FlowWideAt))));
                    else if (TwoInts(p))
                    {
                        first ??= generator.DeclareLocal(typeof(int));
                        Insert(output, ci, new CodeInstruction(OpCodes.Stloc, first), new CodeInstruction(OpCodes.Call, Self(nameof(ShiftX))),
                            new CodeInstruction(OpCodes.Ldloc, first), new CodeInstruction(OpCodes.Call, Self(nameof(ShiftZ))));
                    }
                    else if (p.Length == 1 && p[0].ParameterType == typeof(IntVec3))
                        Insert(output, ci, new CodeInstruction(OpCodes.Call, Self(nameof(ShiftCell))));
                    else throw Refuse(original, m);
                }
                else if (t == typeof(TerrainGrid))
                {
                    if (m.Name != "TerrainAt" || p.Length != 1 || p[0].ParameterType != typeof(IntVec3)) throw Refuse(original, m);
                    output.Add(Swap(ci, Self(nameof(TerrainAt))));
                }
                else if (t == rocksType)
                {
                    if (m.Name != "Make" && m.Name != "Turn" && !m.Name.StartsWith("get_")) throw Refuse(original, m);
                    output.Add(ci);
                }
                else if (t?.FullName == "RimWorldRivers.Noise" && m.Name == "Hash" && p.Length == 3 && p[0].ParameterType == typeof(int)
                    && p[1].ParameterType == typeof(int) && p[2].ParameterType == typeof(int))
                {
                    first ??= generator.DeclareLocal(typeof(int));
                    second ??= generator.DeclareLocal(typeof(int));
                    Insert(output, ci, new CodeInstruction(OpCodes.Stloc, second), new CodeInstruction(OpCodes.Stloc, first),
                        new CodeInstruction(OpCodes.Call, Self(nameof(ShiftX))), new CodeInstruction(OpCodes.Ldloc, first),
                        new CodeInstruction(OpCodes.Call, Self(nameof(ShiftZ))), new CodeInstruction(OpCodes.Ldloc, second));
                }
                else if (t?.FullName == "RimWorldRivers.Noise" && m.Name == "Warp" && p.Length == 2)
                {
                    int n = output.Count;
                    if (n < 12 || !output[n - 12].IsLdloc() || output[n - 11].opcode != OpCodes.Conv_R4 || output[n - 9].opcode != OpCodes.Mul
                        || !output[n - 6].IsLdloc() || output[n - 5].opcode != OpCodes.Conv_R4 || output[n - 3].opcode != OpCodes.Mul)
                        throw Refuse(original, m);
                    output.Insert(n - 5, new CodeInstruction(OpCodes.Call, Self(nameof(ShiftZ))));
                    output.Insert(n - 11, new CodeInstruction(OpCodes.Call, Self(nameof(ShiftX))));
                    output.Add(ci);
                }
                else if (t != null && t.Assembly == typeof(Map).Assembly && t != typeof(IntVec3) && t != typeof(Log))
                {
                    throw Refuse(original, m);
                }
                else if (t != null && t.Namespace == "RimWorldRivers" && t.Name != "RiversDev")
                {
                    throw Refuse(original, m);
                }
                else output.Add(ci);
            }
            return output;
        }

        private static bool TwoInts(ParameterInfo[] p) => p.Length == 2 && p[0].ParameterType == typeof(int) && p[1].ParameterType == typeof(int);

        private static MethodInfo Self(string name) => AccessTools.Method(typeof(LivingWatersRocks), name);

        private static CodeInstruction Swap(CodeInstruction ci, MethodInfo to)
        {
            ci.opcode = OpCodes.Call;
            ci.operand = to;
            return ci;
        }

        private static void Insert(List<CodeInstruction> output, CodeInstruction call, params CodeInstruction[] before)
        {
            call.MoveLabelsTo(before[0]);
            call.MoveBlocksTo(before[0]);
            output.AddRange(before);
            output.Add(call);
        }

        private static Exception Refuse(MethodBase original, MethodInfo m)
        {
            refused = $"RiverRocks.{original?.Name} calls {m.DeclaringType?.Name}.{m.Name}, which is not moved to the strip";
            return new InvalidOperationException(refused);
        }

        public static IntVec3 Size(Map map) => new IntVec3(sizeX, 1, sizeZ);

        public static int ShiftX(int x) => x + dx;

        public static int ShiftZ(int z) => z + dz;

        public static IntVec3 ShiftCell(IntVec3 c) => new IntVec3(c.x + dx, c.y, c.z + dz);

        public static TerrainDef TerrainAt(TerrainGrid grid, IntVec3 c) => HorizonWorld.TerrainAt(passMap, ShiftCell(c)) ?? RimWorld.TerrainDefOf.Soil;

        public static bool IsDeepAt(object field, int x, int z)
        {
            x += dx;
            z += dz;
            Compat_LivingWaters.OutsideWater o = passWater;
            if (o.InMap(x, z)) return isDeep(field, x, z);
            return o.DeepCells != null && o.InGrid(x, z) && o.DeepCells[o.Idx(x, z)];
        }

        public static Vector2 FlowWideAt(object field, int x, int z)
        {
            x += dx;
            z += dz;
            Compat_LivingWaters.OutsideWater o = passWater;
            if (o.InMap(x, z)) return flowWide(field, x, z);
            if (o.InGrid(x, z) && o.Kind[o.Idx(x, z)] == 2)
            {
                Vector2 sum = Vector2.zero;
                int n = 0;
                for (int i = -2; i <= 2; i++)
                {
                    for (int j = -2; j <= 2; j++)
                    {
                        int cx = x + j, cz = z + i;
                        if (!o.InGrid(cx, cz) || o.Kind[o.Idx(cx, cz)] != 2) continue;
                        Vector2 v = UnitFlow(cx, cz);
                        if (v == Vector2.zero) continue;
                        sum += v;
                        n++;
                    }
                }
                if (n >= 3 && sum.sqrMagnitude > 0.25f) return sum.normalized;
            }
            return UnitFlow(x, z);
        }

        private static Vector2[] flowCache = new Vector2[0];
        private static bool[] flowRead = new bool[0];
        private static int cacheX0, cacheZ0, cacheW, cacheH;

        private static void ClearFlow(Strip s)
        {
            cacheX0 = s.X0 - 2;
            cacheZ0 = s.Z0 - 2;
            cacheW = s.W + 4;
            cacheH = s.H + 4;
            int n = cacheW * cacheH;
            if (flowCache.Length < n)
            {
                flowCache = new Vector2[n];
                flowRead = new bool[n];
            }
            else Array.Clear(flowRead, 0, n);
        }

        private static Vector2 UnitFlow(int x, int z)
        {
            int cx = x - cacheX0, cz = z - cacheZ0;
            bool cached = cx >= 0 && cz >= 0 && cx < cacheW && cz < cacheH;
            int i = cz * cacheW + cx;
            if (cached && flowRead[i]) return flowCache[i];
            Vector3 f = HorizonWorld.WaterFlowAt(passMap, new IntVec3(x, 0, z));
            var v = new Vector2(f.x, f.z);
            v = v.sqrMagnitude > 0.0001f ? v.normalized : Vector2.zero;
            if (cached)
            {
                flowCache[i] = v;
                flowRead[i] = true;
            }
            return v;
        }

        public static bool ForPrefix(Map __0, ref object __result)
        {
            object rocks = Compat_LivingWaters.Building?.Rocks;
            if (rocks == null || mapRef(rocks) != __0) return true;
            __result = rocks;
            return false;
        }

        private struct Strip
        {
            internal int X0, Z0, W, H;
            internal int KeepX0, KeepX1, KeepZ0, KeepZ1;
        }

        internal static int Builds, Kept;

        internal static IEnumerable<bool> Build(Map map, Compat_LivingWaters.OutsideWater o, Compat_LivingWaters.OutsideWater prev)
        {
            o.Rocks = null;
            if (!on || o == null || o.Shape != null || !RocksShown()) yield break;
            if (o.Reused && prev?.Rocks != null && mapRef(prev.Rocks) == map)
            {
                o.Rocks = prev.Rocks;
                Kept++;
                yield break;
            }
            object field = fieldFor.Invoke(null, new object[] { map });
            if (field == null) yield break;
            object found = make.Invoke(new object[] { map }), scratch = make.Invoke(new object[] { map });
            var watch = Stopwatch.StartNew();
            int strips = 0;
            double longest = 0, collectMs = 0;
#if EH_DEV
            var pieceMs = new List<double>();
#endif
            foreach (Strip s in Strips(o))
            {
                if (!AnyMoving(o, s)) continue;
                long start = watch.ElapsedTicks;
                if (!Run(map, o, field, scratch, s)) yield break;
                long collect = watch.ElapsedTicks;
                Collect(scratch, found, s, o);
                collectMs += (watch.ElapsedTicks - collect) * 1000.0 / Stopwatch.Frequency;
                strips++;
                double ms = (watch.ElapsedTicks - start) * 1000.0 / Stopwatch.Frequency;
                longest = Math.Max(longest, ms);
#if EH_DEV
                pieceMs.Add(ms);
#endif
                yield return false;
            }
            o.Rocks = found;
            Builds++;
            int[] counts = Counts(found);
            Detail = $"on: {counts[0]} rocks, {counts[1]} bank corners, {counts[2]} crests, {counts[3]} steps outside ({strips} pieces, longest {longest:F1} ms); "
                + $"{Builds} builds, {Kept} kept";
#if EH_DEV
            Log.Message(IntegrationLog.Prefix + $"EH_LWROCKS map={map.uniqueID} pieces={strips} rocks={counts[0]} corners={counts[1]} crests={counts[2]} steps={counts[3]} "
                + $"longestMs={longest:F2} totalMs={watch.Elapsed.TotalMilliseconds:F2} collectMs={collectMs:F2} pieces=[{string.Join(",", pieceMs.ConvertAll(t => t.ToString("F2")))}]");
#endif
        }

        private static bool RocksShown()
        {
            if (settings == null || rocksOn == null) return true;
            object s = settings.GetValue(null);
            return s == null || (bool)rocksOn.GetValue(s);
        }

        private static IEnumerable<Strip> Strips(Compat_LivingWaters.OutsideWater o)
        {
            int r = o.R, w = o.W, h = o.H;
            for (int z0 = -r; z0 < h + r; z0 += Tile)
            {
                for (int x0 = -r; x0 < w + r; x0 += Tile)
                {
                    int x1 = Math.Min(x0 + Tile, w + r), z1 = Math.Min(z0 + Tile, h + r);
                    if (x0 >= 0 && z0 >= 0 && x1 <= w && z1 <= h) continue;
                    yield return new Strip
                    {
                        X0 = x0 - Margin, Z0 = z0 - Margin, W = x1 - x0 + 2 * Margin, H = z1 - z0 + 2 * Margin,
                        KeepX0 = x0, KeepX1 = x1, KeepZ0 = z0, KeepZ1 = z1,
                    };
                }
            }
        }

        private static bool AnyMoving(Compat_LivingWaters.OutsideWater o, Strip s)
        {
            for (int z = s.KeepZ0; z < s.KeepZ1; z++)
                for (int x = s.KeepX0; x < s.KeepX1; x++)
                    if (o.InGrid(x, z) && !o.InMap(x, z) && o.Kind[o.Idx(x, z)] == 2) return true;
            return false;
        }

        private static bool Run(Map map, Compat_LivingWaters.OutsideWater o, object field, object scratch, Strip s)
        {
            Compat_LivingWaters.OutsideWater before = Compat_LivingWaters.Building;
            try
            {
                Compat_LivingWaters.Building = o;
                passMap = map;
                passWater = o;
                dx = s.X0;
                dz = s.Z0;
                sizeX = s.W;
                sizeZ = s.H;
                versionRef(scratch) = -1;
                ClearFlow(s);
                RRefresh(scratch, field);
                return true;
            }
            catch (Exception ex)
            {
                on = false;
                Detail = "off: failed (" + ex.GetType().Name + ")";
                Log.Error(IntegrationLog.Prefix + "Living Waters' rocks outside failed and stay off for this session. " + ex);
                return false;
            }
            finally
            {
                Compat_LivingWaters.Building = before;
                passMap = null;
                passWater = null;
            }
        }

        private static void Collect(object scratch, object found, Strip s, Compat_LivingWaters.OutsideWater o)
        {
            for (int k = 0; k < 4; k++)
            {
                var from = (IList)lists[k].GetValue(scratch);
                var to = (IList)lists[k].GetValue(found);
                Func<object, int> rx = readX[k], rz = readZ[k];
                foreach (object item in from)
                {
                    int x = rx(item) + s.X0, z = rz(item) + s.Z0;
                    if (x < s.KeepX0 || x >= s.KeepX1 || z < s.KeepZ0 || z >= s.KeepZ1 || o.InMap(x, z)) continue;
                    move[k](item, s.X0, s.Z0);
                    to.Add(item);
                }
            }
        }

        private static int[] Counts(object rocks)
        {
            var counts = new int[4];
            for (int k = 0; k < 4; k++) counts[k] = ((IList)lists[k].GetValue(rocks)).Count;
            return counts;
        }
    }
}
