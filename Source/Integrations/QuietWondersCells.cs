using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_QuietWonders
    {
        internal const int FrostBlockSize = 32;

        internal static int CellMargin;

        internal static int CellLayout;

        internal static int TileScan;

        private static FieldInfo fogCellMapField, fogScansField;
        private static readonly int[] noScans = new int[0];

        internal static int LayoutCount(int w, int h, int m) => m <= 0 ? w * h : w * h + (w + 2 * m) * (h + 2 * m) + 1;

        internal static int LayoutIndex(int w, int h, int m, int x, int z)
        {
            if ((uint)x < (uint)w && (uint)z < (uint)h) return z * w + x;
            if (x < -m || z < -m || x >= w + m || z >= h + m) return LayoutCount(w, h, m) - 1;
            return w * h + (z + m) * (w + 2 * m) + (x + m);
        }

        internal static int MarginFor(int l) => (Math.Max(l, 1) + FrostBlockSize - 1) / FrostBlockSize * FrostBlockSize;

        private static void GrowCells(int l)
        {
            int m = MarginFor(l);
            if (m <= CellMargin) return;
            CellMargin = m;
            CellLayout++;
            fogCellMapField?.SetValue(null, -1);
        }

        public static int W_NumGridCells(in CellIndices indices) =>
            CellMargin <= 0 ? indices.NumGridCells : LayoutCount(indices.SizeX, indices.SizeZ, CellMargin);

        public static int W_CellToIndexZone(in CellIndices indices, IntVec3 c)
        {
            int w = indices.SizeX, h = indices.SizeZ;
            if (CellMargin <= 0 || (uint)c.x < (uint)w && (uint)c.z < (uint)h) return indices.CellToIndex(c);
            return LayoutIndex(w, h, CellMargin, c.x, c.z);
        }

        public static int FloorDiv(int a, int b)
        {
            int q = a / b;
            return a % b != 0 && (a < 0) != (b < 0) ? q - 1 : q;
        }

        public static int PosMod(int a, int b)
        {
            int r = a % b;
            return r != 0 && (r < 0) != (b < 0) ? r + b : r;
        }

        internal const int FogRowSpan = 1 << 16, FogRowLow = -(1 << 15);

        private static bool fogWide;
        private static int fogRowW, fogRowH;

        public static IntVec3 W_FogRowSize(Map map)
        {
            Ctx k = Current;
            fogWide = k != null && k.Map == map && CellMargin > 0;
            if (!fogWide) return map.Size;
            fogRowW = k.W;
            fogRowH = k.H;
            return new IntVec3(FogRowSpan, 0, FogRowSpan);
        }

        public static int W_FogRowLow() => fogWide ? FogRowLow : 0;

        public static float W_FogCell(float[] cells, int index)
        {
            if (!fogWide) return cells[index];
            int z = (index - FogRowLow) >> 16;
            return FogCellAt(cells, fogRowW, fogRowH, CellMargin, index - (z << 16), z);
        }

        internal static float FogCellAt(float[] cells, int w, int h, int m, int x, int z)
        {
            if (x < -m || z < -m || x >= w + m || z >= h + m) return 0f;
            int i = LayoutIndex(w, h, m, x, z);
            return (uint)i < (uint)cells.Length ? cells[i] : 0f;
        }

        public static int[] W_FogScans() => TileScan > 0 ? noScans : (int[])fogScansField.GetValue(null);

        public static bool ChunkWaterPrefix(Map __0, int __1, int __2, ref int __result)
        {
            Ctx k = Current;
            if (k == null || k.Map != __0 || __1 >= 0 && __2 >= 0 && __1 * ChunkSize < k.W && __2 * ChunkSize < k.H) return true;
            __result = WaterIn(k, __1, __2) ? 1 : 0;
            return false;
        }

        private static bool WaterIn(Ctx k, int cx, int cz)
        {
            CellRect r = Zone(k, new CellRect(cx * ChunkSize, cz * ChunkSize, ChunkSize, ChunkSize));
            for (int z = r.minZ; z <= r.maxZ; z++)
                for (int x = r.minX; x <= r.maxX; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    if (InZone(k, c) && TerrainOut(k, c).IsWater) return true;
                }
            return false;
        }

        public static void FogPrefix(Map __0)
        {
            if (Enter(__0) && depth == 1) GrowCells(ctx.L);
        }

        public static void FrostPrefix(Map __0, ref CellRect __1)
        {
            EnterViewPrefix(__0, ref __1);
            Ctx k = Current;
            if (k != null && depth == 1 && k.Map == __0) GrowCells(k.L);
        }

        internal sealed class CellEdit
        {
            internal string What;
            internal int Count;
            internal Func<List<CodeInstruction>, int, bool> At;
            internal MethodInfo To;
        }

        private static readonly Dictionary<MethodBase, (string Group, CellEdit[] Edits)> cellEdits = new Dictionary<MethodBase, (string, CellEdit[])>();
        private static readonly Dictionary<string, string> cellsFailed = new Dictionary<string, string>();

        private static MethodInfo Own(string name) => AccessTools.Method(typeof(Compat_QuietWonders), name);

        private static bool LoadsInt(CodeInstruction i, int v)
        {
            if (i.opcode == OpCodes.Ldc_I4 || i.opcode == OpCodes.Ldc_I4_S) return i.operand is IConvertible n && Convert.ToInt32(n) == v;
            return v == 0 && i.opcode == OpCodes.Ldc_I4_0 || v == 1 && i.opcode == OpCodes.Ldc_I4_1;
        }

        private static bool LoadsLocal(CodeInstruction i, int index) =>
            index == 0 && i.opcode == OpCodes.Ldloc_0 || index == 1 && i.opcode == OpCodes.Ldloc_1
            || (i.opcode == OpCodes.Ldloc_S || i.opcode == OpCodes.Ldloc) && i.operand is LocalVariableInfo v && v.LocalIndex == index;

        private static bool Is(CodeInstruction i, OpCode a, OpCode b) => i.opcode == a || i.opcode == b;

        private static bool FieldNamed(CodeInstruction i, OpCode op, params string[] names) =>
            i.opcode == op && i.operand is FieldInfo f && Array.IndexOf(names, f.Name) >= 0;

        internal static CellEdit DivBy(int n, int count) => new CellEdit
        {
            What = "/ " + n, Count = count, To = Own(nameof(FloorDiv)),
            At = (c, i) => c[i].opcode == OpCodes.Div && i > 0 && LoadsInt(c[i - 1], n),
        };

        internal static CellEdit ByField(OpCode op, string field, string to, int count) => new CellEdit
        {
            What = (op == OpCodes.Div ? "/ " : "% ") + field, Count = count, To = Own(to),
            At = (c, i) => c[i].opcode == op && i > 0 && FieldNamed(c[i - 1], OpCodes.Ldfld, field),
        };

        internal static CellEdit[] FogRowEdits(MethodInfo getSize) => new[]
        {
            new CellEdit { What = "map.Size", Count = 2, To = Own(nameof(W_FogRowSize)), At = (c, i) => Is(c[i], OpCodes.Call, OpCodes.Callvirt) && Equals(c[i].operand, getSize) },
            new CellEdit
            {
                What = "row and column from 0", Count = 2, To = Own(nameof(W_FogRowLow)),
                At = (c, i) => LoadsInt(c[i], 0) && i + 4 < c.Count && Is(c[i + 1], OpCodes.Blt, OpCodes.Blt_S)
                    && (LoadsLocal(c[i + 3], 0) || LoadsLocal(c[i + 3], 1)) && Is(c[i + 4], OpCodes.Bge, OpCodes.Bge_S),
            },
            new CellEdit
            {
                What = "fog cell read", Count = 2, To = Own(nameof(W_FogCell)),
                At = (c, i) => c[i].opcode == OpCodes.Ldelem_R4 && i > 1 && FieldNamed(c[i - 2], OpCodes.Ldsfld, "fogPoolCell", "fogKeepCell"),
            },
            new CellEdit { What = "%", Count = 2, To = Own(nameof(PosMod)), At = (c, i) => c[i].opcode == OpCodes.Rem },
        };

        internal static CellEdit[] OpenScanEdits() => new[]
        {
            new CellEdit { What = "no run (-1)", Count = 2, To = Own(nameof(W_NoRun)), At = (c, i) => c[i].opcode == OpCodes.Ldc_I4_M1 },
            new CellEdit
            {
                What = "run started (0)", Count = 3, To = Own(nameof(W_RunFrom)),
                At = (c, i) => LoadsInt(c[i], 0) && i > 0 && i + 1 < c.Count && LoadsLocal(c[i - 1], 1)
                    && (Is(c[i + 1], OpCodes.Bge, OpCodes.Bge_S) || Is(c[i + 1], OpCodes.Blt, OpCodes.Blt_S)),
            },
        };

        public static int W_NoRun() => int.MinValue;

        public static int W_RunFrom() => int.MinValue + 1;

        internal static CellEdit[] FogScanEdits() => new[]
        {
            DivBy(ChunkSize, 2),
            new CellEdit { What = "fogScans", Count = 2, To = Own(nameof(W_FogScans)), At = (c, i) => FieldNamed(c[i], OpCodes.Ldsfld, "fogScans") },
        };

        internal static string CountEdits(List<CodeInstruction> code, CellEdit[] edits, out List<(int At, CellEdit Edit)> found)
        {
            found = new List<(int, CellEdit)>();
            var wrong = new List<string>();
            foreach (CellEdit e in edits)
            {
                int n = 0;
                for (int i = 0; i < code.Count; i++)
                {
                    if (!e.At(code, i)) continue;
                    found.Add((i, e));
                    n++;
                }
                if (n != e.Count) wrong.Add(e.What + ": " + n + " of " + e.Count);
            }
            return wrong.Count == 0 ? null : string.Join(", ", wrong);
        }

        internal static string ApplyEdits(List<CodeInstruction> code, CellEdit[] edits)
        {
            string wrong = CountEdits(code, edits, out List<(int At, CellEdit Edit)> found);
            if (wrong != null) return wrong;
            foreach ((int at, CellEdit e) in found)
            {
                CodeInstruction old = code[at];
                code[at] = new CodeInstruction(OpCodes.Call, e.To) { labels = old.labels, blocks = old.blocks };
            }
            return null;
        }

        private static string EditCells(string group, MethodInfo m, CellEdit[] edits)
        {
            if (m == null) return "method not found";
            if (edits.Any(e => e.To == null)) return "EH's wrapper not found";
            try
            {
                string wrong = CountEdits(PatchProcessor.GetOriginalInstructions(m), edits, out _);
                if (wrong != null) return "Quiet Wonders' code changed: " + m.Name + " (" + wrong + ")";
                cellEdits[m] = (group, edits);
                return "";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading " + m.DeclaringType?.Name + "." + m.Name + " failed; '" + group + "' stays off. " + ex);
                return "could not read: " + ex.GetType().Name;
            }
        }

        private static void EditOnPatch(List<CodeInstruction> code, MethodBase original)
        {
            if (original == null || !cellEdits.TryGetValue(original, out (string Group, CellEdit[] Edits) e)) return;
            if (groups.FirstOrDefault(g => g.Name == e.Group)?.On != true || cellsFailed.ContainsKey(e.Group)) return;
            string wrong = ApplyEdits(code, e.Edits);
            if (wrong == null) return;
            cellsFailed[e.Group] = "another mod changed " + original.Name + " (" + wrong + ")";
            Log.Error(IntegrationLog.Prefix + "Quiet Wonders: " + original.DeclaringType?.Name + "." + original.Name + " is not as read at startup ("
                + wrong + "); another mod's transpiler may have changed it. '" + e.Group + "' stays on the map.");
        }

        private static string OpenCells(MethodInfo scanOpen) => EditCells("cloud shadows", scanOpen, OpenScanEdits());

        private static string FogCells(Type sky, MethodInfo fogScan, MethodInfo fogRow, MethodInfo ensure, MethodInfo wrapU, MethodInfo wrapV)
        {
            fogCellMapField = AccessTools.Field(sky, "fogCellMap");
            fogScansField = AccessTools.Field(sky, "fogScans");
            if (fogCellMapField?.FieldType != typeof(int) || !fogCellMapField.IsStatic || fogScansField?.FieldType != typeof(int[]) || !fogScansField.IsStatic)
            {
                fogCellMapField = null;
                return "Quiet Wonders' fog cells changed";
            }
            MethodInfo getSize = AccessTools.PropertyGetter(typeof(Map), nameof(Map.Size));
            const string Fog = "fog banks";
            string why = EditCells(Fog, fogScan, FogScanEdits());
            if (why.Length == 0) why = EditCells(Fog, fogRow, FogRowEdits(getSize));
            if (why.Length == 0) why = EditCells(Fog, ensure, new[] { ByField(OpCodes.Div, "OuterW", nameof(FloorDiv), 1) });
            if (why.Length == 0) why = EditCells(Fog, wrapU, new[] { ByField(OpCodes.Rem, "OuterW", nameof(PosMod), 1) });
            if (why.Length == 0) why = EditCells(Fog, wrapV, new[] { ByField(OpCodes.Rem, "OuterH", nameof(PosMod), 1) });
            if (why.Length > 0) fogCellMapField = null;
            return why;
        }

        private static string FrostCells(Type land, MethodInfo blocksPass)
        {
            MethodInfo blockAt = M(land, "FrostBlockAt", p => p.Length == 4 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(int)
                && p[2].ParameterType == typeof(int) && p[3].ParameterType == typeof(CellRect).MakeByRefType());
            if (blockAt == null || !blockAt.IsStatic || blockAt.ReturnType.IsValueType) return "Quiet Wonders' frost blocks changed";
            try
            {
                Type calls = typeof(FrostCalls<>).MakeGenericType(blockAt.ReturnType);
                var setup = (string)calls.GetMethod(nameof(FrostCalls<object>.Setup), BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { land, blockAt });
                if (setup.Length > 0) return setup;
                string why = EditCells("ground frost", blocksPass, new[] { DivBy(FrostBlockSize, 8) });
                if (why.Length > 0) return why;
                swaps[blockAt] = calls.GetMethod(nameof(FrostCalls<object>.BlockAt), BindingFlags.Public | BindingFlags.Static);
                return "";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading its frost blocks failed; ground frost stays on the map. " + ex);
                return "could not read its frost blocks: " + ex.GetType().Name;
            }
        }

        internal static class FrostCalls<B> where B : class
        {
            private delegate B At(Map map, int bx, int bz, out CellRect r);
            private static At original;
            private static FieldInfo blocksField;
            private static Action<B> clear;
            private static ConstructorInfo make;
            private static B[] blocks;
            private static int readFrame = -1, laidOut = -1;
            private static B spare;

            internal static string Setup(Type land, MethodInfo blockAt)
            {
                blocksField = AccessTools.Field(land, "frostBlocks");
                MethodInfo clearMethod = AccessTools.Method(typeof(B), "Clear", Type.EmptyTypes);
                make = AccessTools.Constructor(typeof(B), Type.EmptyTypes);
                if (blocksField?.FieldType != typeof(B[]) || !blocksField.IsStatic || clearMethod == null || clearMethod.IsStatic || make == null)
                    return "Quiet Wonders' frost blocks changed";
                clear = (Action<B>)Delegate.CreateDelegate(typeof(Action<B>), clearMethod);
                original = (At)Delegate.CreateDelegate(typeof(At), blockAt);
                return "";
            }

            internal static int Slot(int w, int h, int m, int bx, int bz)
            {
                int bx0 = FloorDiv(-m, FrostBlockSize), bz0 = FloorDiv(-m, FrostBlockSize);
                int bx1 = FloorDiv(w + m - 1, FrostBlockSize), bz1 = FloorDiv(h + m - 1, FrostBlockSize);
                if (bx < bx0 || bx > bx1 || bz < bz0 || bz > bz1) return -1;
                return MapBlocks(w, h) + (bz - bz0) * (bx1 - bx0 + 1) + (bx - bx0);
            }

            internal static int MapBlocks(int w, int h) => (w + FrostBlockSize - 1) / FrostBlockSize * ((h + FrostBlockSize - 1) / FrostBlockSize);

            public static B BlockAt(Map map, int bx, int bz, out CellRect r)
            {
                Ctx k = Current;
                int x0 = bx * FrostBlockSize, z0 = bz * FrostBlockSize, m = CellMargin;
                if (k == null || k.Map != map || m <= 0 || x0 >= 0 && z0 >= 0 && x0 + FrostBlockSize <= k.W && z0 + FrostBlockSize <= k.H)
                    return original(map, bx, bz, out r);
                r = Zone(k, new CellRect(x0, z0, FrostBlockSize, FrostBlockSize));
                int slot = Slot(k.W, k.H, m, bx, bz);
                if (slot < 0)
                {
                    r = CellRect.Empty;
                    return spare ??= (B)make.Invoke(null);
                }
                if (readFrame != Time.frameCount || blocks == null)
                {
                    blocks = (B[])blocksField.GetValue(null);
                    readFrame = Time.frameCount;
                }
                int need = Slot(k.W, k.H, m, FloorDiv(k.W + m - 1, FrostBlockSize), FloorDiv(k.H + m - 1, FrostBlockSize)) + 1;
                if (blocks.Length < need)
                {
                    Array.Resize(ref blocks, need);
                    blocksField.SetValue(null, blocks);
                }
                if (laidOut != CellLayout)
                {
                    laidOut = CellLayout;
                    for (int i = MapBlocks(k.W, k.H); i < blocks.Length; i++)
                        if (blocks[i] != null) clear(blocks[i]);
                }
                return blocks[slot] ??= (B)make.Invoke(null);
            }
        }
    }
}
