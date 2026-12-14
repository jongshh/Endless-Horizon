using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_QuietWonders
    {
        private static Type chunksType;

        private static FieldInfo seenVersionField;

        internal sealed class ChunkPace
        {
            internal float StaleScale = 1f;
            internal int PerFrame = int.MaxValue;
            internal bool All = true;
            internal bool ByLayout;
        }

        internal static readonly ChunkPace FogPace = new ChunkPace { StaleScale = 15f, PerFrame = 1, All = false, ByLayout = true };

        internal const int ChunkSize = 16;

        private static bool ChunkScan(ParameterInfo[] p) => p.Length == 3 && p[0].ParameterType == typeof(Map) && p[1].ParameterType == typeof(CellRect)
            && p[2].ParameterType.IsGenericType && p[2].ParameterType.GetGenericTypeDefinition() == typeof(List<>)
            && p[2].ParameterType.GetGenericArguments()[0].IsValueType;

        private static string ChunkSwaps(MethodInfo scanner, ChunkPace pace = null)
        {
            if (chunksType == null || scanner == null) return "method not found";
            try
            {
                if (!scanner.IsStatic || scanner.ReturnType != typeof(void) || !ChunkScan(scanner.GetParameters())) return "chunk scanner changed: " + scanner.Name;
                Type item = scanner.GetParameters()[2].ParameterType.GetGenericArguments()[0];
                Type closed = chunksType.MakeGenericType(item);
                Type calls = typeof(ChunkCalls<,>).MakeGenericType(closed, item);
                var setup = (string)calls.GetMethod(nameof(ChunkCalls<object, int>.Setup), BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
                if (setup.Length > 0) return setup;
                calls.GetField(nameof(ChunkCalls<object, int>.Scanner), BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, scanner);
                calls.GetField(nameof(ChunkCalls<object, int>.Pace), BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, pace ?? new ChunkPace());
                foreach (string name in new[] { "Refresh", "ChangedSince", "Collect" })
                {
                    MethodInfo from = (MethodInfo)calls.GetField(name + "Method", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                    swaps[from] = calls.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
                }
                return "";
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Quiet Wonders: reading its chunk cache for " + scanner.DeclaringType?.Name + "." + scanner.Name + " failed; that effect group stays off. " + ex);
                return "could not read its chunks: " + ex.GetType().Name;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int TileOf(int v) => v >= 0 ? v / ChunkSize : -((-v + ChunkSize - 1) / ChunkSize);

        internal static int TileParts(int tx, int tz, int w, int h, int l, out CellRect a, out CellRect b)
        {
            a = b = default;
            int x0 = Math.Max(tx * ChunkSize, -l), z0 = Math.Max(tz * ChunkSize, -l);
            int x1 = Math.Min(tx * ChunkSize + ChunkSize - 1, w + l - 1), z1 = Math.Min(tz * ChunkSize + ChunkSize - 1, h + l - 1);
            if (x0 > x1 || z0 > z1) return 0;
            bool overlaps = x1 >= 0 && z1 >= 0 && x0 < w && z0 < h;
            if (!overlaps)
            {
                a = CellRect.FromLimits(x0, z0, x1, z1);
                return 1;
            }
            bool east = x1 >= w, north = z1 >= h;
            if (!east && !north) return 0;
            CellRect top = north ? CellRect.FromLimits(x0, h, Math.Min(x1, w - 1), z1) : default;
            if (!east)
            {
                a = top;
                return 1;
            }
            a = CellRect.FromLimits(w, z0, x1, z1);
            if (!north) return 1;
            b = top;
            return 2;
        }

        private static bool Overlap(CellRect a, CellRect b) =>
            a.maxX >= a.minX && a.maxZ >= a.minZ && b.maxX >= b.minX && b.maxZ >= b.minZ && a.minX <= b.maxX && b.minX <= a.maxX && a.minZ <= b.maxZ && b.minZ <= a.maxZ;

        internal static class ChunkCalls<C, T> where C : class where T : struct
        {
            internal static MethodInfo RefreshMethod, ChangedSinceMethod, CollectMethod;
            internal static MethodInfo Scanner;
            internal static ChunkPace Pace = new ChunkPace();
            private static Action<C, Map, CellRect, int, float, int, bool> refresh;
            private static Func<C, Map, CellRect, int, bool> changedSince;
            private static Action<C, Map, CellRect, List<T>> collect;
            private static Func<C, int> getVersion;
            private static Action<C, int> setVersion;
            private static FieldInfo scanField, staleSecondsField, staleRealField;
            private static readonly ConditionalWeakTable<C, Tiles> tiles = new ConditionalWeakTable<C, Tiles>();
            private static bool failed;

            internal static string Setup()
            {
                if (refresh != null) return "";
                Type c = typeof(C);
                const BindingFlags Inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                RefreshMethod = c.GetMethod("Refresh", Inst, null, new[] { typeof(Map), typeof(CellRect), typeof(int), typeof(float), typeof(int), typeof(bool) }, null);
                ChangedSinceMethod = c.GetMethod("ChangedSince", Inst, null, new[] { typeof(Map), typeof(CellRect), typeof(int) }, null);
                CollectMethod = c.GetMethod("Collect", Inst, null, new[] { typeof(Map), typeof(CellRect), typeof(List<T>) }, null);
                PropertyInfo version = c.GetProperty("Version", Inst);
                scanField = c.GetField("scan", Inst);
                staleSecondsField = c.GetField("staleSeconds", Inst);
                staleRealField = c.GetField("staleReal", Inst);
                if (RefreshMethod?.ReturnType != typeof(void) || ChangedSinceMethod?.ReturnType != typeof(bool) || CollectMethod?.ReturnType != typeof(void)
                    || version?.PropertyType != typeof(int) || version.GetGetMethod(true) == null || version.GetSetMethod(true) == null
                    || scanField == null || !typeof(Delegate).IsAssignableFrom(scanField.FieldType)
                    || staleSecondsField?.FieldType != typeof(float) || staleRealField?.FieldType != typeof(float))
                    return "QWChunks changed";
                MethodInfo invoke = scanField.FieldType.GetMethod("Invoke");
                ParameterInfo[] p = invoke?.GetParameters();
                if (p == null || p.Length != 3 || p[0].ParameterType != typeof(Map) || p[1].ParameterType != typeof(CellRect) || p[2].ParameterType != typeof(List<T>))
                    return "QWChunks changed (its scanner)";
                getVersion = (Func<C, int>)Delegate.CreateDelegate(typeof(Func<C, int>), version.GetGetMethod(true));
                setVersion = (Action<C, int>)Delegate.CreateDelegate(typeof(Action<C, int>), version.GetSetMethod(true));
                changedSince = (Func<C, Map, CellRect, int, bool>)Delegate.CreateDelegate(typeof(Func<C, Map, CellRect, int, bool>), ChangedSinceMethod);
                collect = (Action<C, Map, CellRect, List<T>>)Delegate.CreateDelegate(typeof(Action<C, Map, CellRect, List<T>>), CollectMethod);
                refresh = (Action<C, Map, CellRect, int, float, int, bool>)Delegate.CreateDelegate(typeof(Action<C, Map, CellRect, int, float, int, bool>), RefreshMethod);
                return "";
            }

            public static void Refresh(C chunks, Map map, CellRect need, int margin, float clk, int budget, bool all)
            {
                refresh(chunks, map, need, margin, clk, budget, all);
                Ctx k = Current;
                if (k == null || k.Map != map || failed) return;
                try
                {
                    Tiles t = TilesOf(chunks);
                    if (t.Read) t.Refresh(chunks, k, need, margin, clk, budget, all);
                }
                catch (Exception ex)
                {
                    failed = true;
                    Log.Error(IntegrationLog.Prefix + "Quiet Wonders: scanning the zone for its chunk cache of " + typeof(T).Name
                        + " failed; that effect stays on the map from now on. " + ex);
                }
            }

            public static bool ChangedSince(C chunks, Map map, CellRect r, int version)
            {
                if (changedSince(chunks, map, r, version)) return true;
                Ctx k = Current;
                if (k == null || k.Map != map || failed) return false;
                Tiles t = TilesOf(chunks);
                return t.Read && t.ChangedSince(k, r, version);
            }

            public static void Collect(C chunks, Map map, CellRect r, List<T> into)
            {
                collect(chunks, map, r, into);
                Ctx k = Current;
                if (k == null || k.Map != map || failed) return;
                Tiles t = TilesOf(chunks);
                if (t.Read) t.Collect(k, r, into);
            }

            private static Tiles TilesOf(C chunks) => tiles.GetValue(chunks, c => new Tiles(c));

            private static int Bump(C chunks)
            {
                int v = getVersion(chunks) + 1;
                setVersion(chunks, v);
                return v;
            }

            private sealed class Tiles
            {
                private sealed class Tile
                {
                    public CellRect A, B;
                    public int Parts;
                    public readonly List<T> Items = new List<T>();
                    public bool Done;
                    public float At, Real;
                    public int Changed;
                }

                private readonly Action<Map, CellRect, List<T>> scan;
                private readonly float staleSeconds, staleReal;
                private Game game;
                private int mapId = -1, w, h, l, seen, layout, tx0, tz0, across, down, staleCursor, forgotAt = -1;
                private readonly int[] stamp = new int[MemoChannels.Length];
                private Tile[] grid = new Tile[0];
                private readonly List<T> fresh = new List<T>();
                private static readonly EqualityComparer<T> Same = EqualityComparer<T>.Default;

                internal readonly bool Read;

                internal Tiles(C chunks)
                {
                    var del = (Delegate)scanField.GetValue(chunks);
                    Read = del != null && Scanner != null && del.Method == Scanner;
                    if (!Read)
                    {
                        Log.Error(IntegrationLog.Prefix + "Quiet Wonders: a chunk cache of " + typeof(T).Name + " is filled by "
                            + (del == null ? "nothing" : del.Method.DeclaringType?.Name + "." + del.Method.Name) + ", not by the scanner read at startup ("
                            + Scanner?.DeclaringType?.Name + "." + Scanner?.Name + "); it stays on the map.");
                        return;
                    }
                    scan = del.Target == null
                        ? (Action<Map, CellRect, List<T>>)Delegate.CreateDelegate(typeof(Action<Map, CellRect, List<T>>), del.Method)
                        : (Action<Map, CellRect, List<T>>)Delegate.CreateDelegate(typeof(Action<Map, CellRect, List<T>>), del.Target, del.Method);
                    staleSeconds = (float)staleSecondsField.GetValue(chunks) * Pace.StaleScale;
                    staleReal = (float)staleRealField.GetValue(chunks) * Pace.StaleScale;
                }

                private void Fit(C chunks, Ctx k)
                {
                    int seenNow = seenVersionField != null ? (int)seenVersionField.GetValue(null) : 0;
                    int layoutNow = Pace.ByLayout ? CellLayout : 0;
                    Map map = k.Map;
                    if (game != Verse.Current.Game || mapId != map.uniqueID || w != k.W || h != k.H || l != k.L || seen != seenNow || layout != layoutNow)
                    {
                        game = Verse.Current.Game;
                        mapId = map.uniqueID;
                        w = k.W;
                        h = k.H;
                        l = k.L;
                        seen = seenNow;
                        layout = layoutNow;
                        tx0 = TileOf(-l);
                        tz0 = TileOf(-l);
                        across = TileOf(w + l - 1) - tx0 + 1;
                        down = TileOf(h + l - 1) - tz0 + 1;
                        if (grid.Length < across * down) grid = new Tile[across * down];
                        else Array.Clear(grid, 0, grid.Length);
                        staleCursor = 0;
                        for (int i = 0; i < stamp.Length; i++) stamp[i] = HorizonInfo.Revision(map, MemoChannels[i]);
                        forgotAt = Bump(chunks);
                        return;
                    }
                    bool changed = false;
                    for (int i = 0; i < stamp.Length; i++)
                    {
                        int now = HorizonInfo.Revision(map, MemoChannels[i]);
                        if (now == stamp[i]) continue;
                        stamp[i] = now;
                        changed = true;
                    }
                    if (!changed) return;
                    for (int i = 0; i < across * down; i++)
                    {
                        Tile t = grid[i];
                        if (t == null || !t.Done) continue;
                        t.At = float.NegativeInfinity;
                        t.Real = float.NegativeInfinity;
                    }
                }

                private Tile At(int tx, int tz)
                {
                    int i = (tz - tz0) * across + (tx - tx0);
                    Tile t = grid[i];
                    if (t == null)
                    {
                        t = new Tile();
                        t.Parts = TileParts(tx, tz, w, h, l, out t.A, out t.B);
                        grid[i] = t;
                    }
                    return t.Parts > 0 ? t : null;
                }

                private static bool Touches(Tile t, CellRect r) => Overlap(t.A, r) || t.Parts > 1 && Overlap(t.B, r);

                private bool Span(Ctx k, CellRect r, out CellRect zoned, out int bx0, out int bz0, out int bx1, out int bz1)
                {
                    zoned = Zone(k, r);
                    bx0 = bz0 = 0;
                    bx1 = bz1 = -1;
                    if (zoned.maxX < zoned.minX || zoned.maxZ < zoned.minZ) return false;
                    bx0 = Math.Max(TileOf(zoned.minX), tx0);
                    bz0 = Math.Max(TileOf(zoned.minZ), tz0);
                    bx1 = Math.Min(TileOf(zoned.maxX), tx0 + across - 1);
                    bz1 = Math.Min(TileOf(zoned.maxZ), tz0 + down - 1);
                    return bx1 >= bx0 && bz1 >= bz0;
                }

                internal void Refresh(C chunks, Ctx k, CellRect need, int margin, float clk, int budget, bool all)
                {
                    Fit(chunks, k);
                    int left = Math.Min(budget, Pace.PerFrame);
                    all &= Pace.All;
                    Pass(chunks, k, need, clk, ref left, all, false);
                    CellRect wide = margin > 0 ? need.ExpandedBy(margin) : need;
                    if (margin > 0) Pass(chunks, k, wide, clk, ref left, false, false);
                    Pass(chunks, k, wide, clk, ref left, false, true);
                }

                private void Pass(C chunks, Ctx k, CellRect r, float clk, ref int left, bool all, bool stale)
                {
                    if (!all && left <= 0) return;
                    if (!Span(k, r, out CellRect zoned, out int bx0, out int bz0, out int bx1, out int bz1)) return;
                    int cols = bx1 - bx0 + 1, n = cols * (bz1 - bz0 + 1);
                    float real = Time.realtimeSinceStartup;
                    int start = stale ? staleCursor % n : 0;
                    for (int i = 0; i < n; i++)
                    {
                        int at = (start + i) % n;
                        Tile t = At(bx0 + at % cols, bz0 + at / cols);
                        if (t == null || !Touches(t, zoned)) continue;
                        if (stale)
                        {
                            if (!t.Done || !(clk - t.At > staleSeconds && real - t.Real >= staleReal || clk < t.At)) continue;
                        }
                        else if (t.Done) continue;
                        if (!all && left <= 0) break;
                        Scan(chunks, k.Map, t, clk, real);
                        left--;
                        if (stale) staleCursor = start + i + 1;
                    }
                }

                private void Scan(C chunks, Map map, Tile t, float clk, float real)
                {
                    fresh.Clear();
                    TileScan++;
                    try
                    {
                        scan(map, t.A, fresh);
                        if (t.Parts > 1) scan(map, t.B, fresh);
                    }
                    finally
                    {
                        TileScan--;
                    }
                    if (!t.Done || !SameItems(t.Items, fresh))
                    {
                        t.Items.Clear();
                        t.Items.AddRange(fresh);
                        t.Changed = Bump(chunks);
                    }
                    t.Done = true;
                    t.At = clk;
                    t.Real = real;
                }

                private static bool SameItems(List<T> a, List<T> b)
                {
                    if (a.Count != b.Count) return false;
                    for (int i = 0; i < a.Count; i++)
                        if (!Same.Equals(a[i], b[i])) return false;
                    return true;
                }

                internal bool ChangedSince(Ctx k, CellRect r, int version)
                {
                    if (mapId != k.Map.uniqueID || game != Verse.Current.Game) return false;
                    if (forgotAt > version) return true;
                    if (!Span(k, r, out CellRect zoned, out int bx0, out int bz0, out int bx1, out int bz1)) return false;
                    for (int bz = bz0; bz <= bz1; bz++)
                        for (int bx = bx0; bx <= bx1; bx++)
                        {
                            Tile t = At(bx, bz);
                            if (t != null && t.Done && t.Changed > version && Touches(t, zoned)) return true;
                        }
                    return false;
                }

                internal void Collect(Ctx k, CellRect r, List<T> into)
                {
                    if (mapId != k.Map.uniqueID || game != Verse.Current.Game) return;
                    if (!Span(k, r, out CellRect zoned, out int bx0, out int bz0, out int bx1, out int bz1)) return;
                    for (int bz = bz0; bz <= bz1; bz++)
                        for (int bx = bx0; bx <= bx1; bx++)
                        {
                            Tile t = At(bx, bz);
                            if (t != null && t.Done && Touches(t, zoned)) into.AddRange(t.Items);
                        }
                }

#if EH_DEV
                internal int DevTilesDone
                {
                    get
                    {
                        int n = 0;
                        foreach (Tile t in grid)
                            if (t != null && t.Done) n++;
                        return n;
                    }
                }
#endif
            }
        }
    }
}
