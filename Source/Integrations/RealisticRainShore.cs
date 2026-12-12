using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using EndlessHorizon.Api;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static partial class Compat_RealisticRainOutside
    {
        internal static bool Shore { get; private set; }

        internal static string ShoreDetail { get; private set; } = "not set up";

        private static Func<MapComponent, float[]> shoreSdOf;
        private static AccessTools.FieldRef<object, MapComponent> floodCompOf;
        private static Func<object> rrReadsShore;

        internal static Func<TerrainDef, bool> RwOurs, RwPuddle;
        internal static Func<TerrainDef, TerrainDef, bool> RwWaterFloor, RwIceOver;

        internal static string EnableShore(Type rivers)
        {
            Shore = false;
            if (rivers == null) return ShoreDetail = "without Realistic Water";
            if (!Snow) return ShoreDetail = "no snow patches";
            if (!typeof(MapComponent).IsAssignableFrom(rivers)) return ShoreDetail = "Realistic Water's map component changed";
            PropertyInfo sd = AccessTools.Property(rivers, "SnowShoreSd");
            if (sd?.PropertyType != typeof(float[]) || sd.GetMethod == null || sd.GetMethod.IsStatic) return ShoreDetail = "Realistic Water's SnowShoreSd missing";
            FieldInfo flood = AccessTools.Field(compType, "floodComp"), reads = AccessTools.Field(compType, "RiverShoreSd");
            if (flood?.FieldType != typeof(MapComponent) || flood.IsStatic || reads?.FieldType != typeof(PropertyInfo) || !reads.IsStatic)
                return ShoreDetail = "Realistic Rain does not read Realistic Water's shore";
            string bad = RealisticRainRules.ShoreProblem(AccessTools.DeclaredMethod(compType, "UpdateSnow", Type.EmptyTypes));
            if (bad != null) return ShoreDetail = bad;
            var ours = Rule<Func<TerrainDef, bool>>(rivers, "Ours", typeof(TerrainDef));
            var puddle = Rule<Func<TerrainDef, bool>>(rivers, "Puddle", typeof(TerrainDef));
            var waterFloor = Rule<Func<TerrainDef, TerrainDef, bool>>(rivers, "WaterFloor", typeof(TerrainDef), typeof(TerrainDef));
            var iceOver = Rule<Func<TerrainDef, TerrainDef, bool>>(rivers, "IceOver", typeof(TerrainDef), typeof(TerrainDef));
            if (ours == null || puddle == null || waterFloor == null || iceOver == null) return ShoreDetail = "Realistic Water's terrain rules missing";
            ParameterExpression comp = Expression.Parameter(typeof(MapComponent));
            shoreSdOf = Expression.Lambda<Func<MapComponent, float[]>>(Expression.Property(Expression.Convert(comp, rivers), sd), comp).Compile();
            floodCompOf = AccessTools.FieldRefAccess<object, MapComponent>(flood);
            rrReadsShore = Expression.Lambda<Func<object>>(Expression.Convert(Expression.Field(null, reads), typeof(object))).Compile();
            (RwOurs, RwPuddle, RwWaterFloor, RwIceOver) = (ours, puddle, waterFloor, iceOver);
            Shore = true;
            ShoreDetail = "on";
            return null;
        }

        private static T Rule<T>(Type type, string name, params Type[] args) where T : Delegate
        {
            MethodInfo m = AccessTools.Method(type, name, args);
            if (m == null || !m.IsStatic || m.ReturnType != typeof(bool)) return null;
            return (T)Delegate.CreateDelegate(typeof(T), m, false);
        }

        private static bool ShoreOn(Map map, RainMap st, RainGrid g)
        {
            if (!Shore || g.ShoreLand == null || rrReadsShore() == null) return false;
            MapComponent comp = st.Comp ??= ComponentOf(map);
            MapComponent rivers = comp == null ? null : floodCompOf(comp);
            float[] sd = rivers == null ? null : shoreSdOf(rivers);
            return sd != null && sd.Length == g.W * g.H;
        }

        internal sealed class ShoreBuild
        {
            internal const float Cap = 64f;

            internal const double PieceMs = 0.1;

            private static readonly long pieceTicks = (long)(Stopwatch.Frequency * PieceMs / 1000.0);

            internal const byte KindBits = 3, OursBit = 4, BridgeBit = 8, WideBit = 16, NarrowBit = 32;

            internal const int StitchCells = 4;

            private const int Side = 2 * StitchCells + 1, Reach2 = (StitchCells + 1) * (StitchCells + 1);

            private readonly RainGrid g;
            private readonly int w, h;
            internal readonly TerrainDef[] BaseRow;
            private readonly byte[] code, nearOff;
            private readonly float[] sd, tmp, ice;
            private readonly float[] line, env, bounds, sums;
            private readonly int[] hull;
            private readonly bool[] column;
            private TerrainDef lastTop, lastBase;
            private byte lastCode;
            private bool lastIce, lastKnown, anyIce, anyBridge, anyNarrow;
            private int rows, sumCount;
            private long pieceStart;
            private readonly List<byte> land = new List<byte>(), water = new List<byte>(), closed = new List<byte>(), closedOff = new List<byte>();
            private readonly List<int> waterRefs = new List<int>(), closedRefs = new List<int>(), targets = new List<int>(), owns = new List<int>(),
                first = new List<int>(), near = new List<int>();
            private readonly List<int> stitchRefs = new List<int>(), stitchEdges = new List<int>();
            private readonly List<byte> stitchOwn = new List<byte>();
            private readonly List<float> stitchWeights = new List<float>();
            private readonly List<bool> stitchOpen = new List<bool>();
            private int landCount;
            internal bool Failed;
            internal string Problem;
            internal int Pieces;
            internal double WorkMs, LongestMs;

            internal ShoreBuild(RainGrid g)
            {
                this.g = g;
                w = g.GW;
                h = g.GH;
                int n = w * h, most = Math.Max(w, h);
                BaseRow = new TerrainDef[w];
                code = new byte[n];
                nearOff = new byte[n];
                sd = new float[n];
                tmp = new float[n];
                ice = new float[n];
                line = new float[most];
                env = new float[most];
                bounds = new float[most + 1];
                hull = new int[most];
                sums = new float[w];
                column = new bool[w];
            }

            internal float[] Sd => sd;

            internal float[] Ice => ice;

            internal void Read(int z, TerrainDef[] top)
            {
                int r = z + g.South;
                if (r != rows) throw new InvalidOperationException("the rows came out of order");
                rows++;
                int o = r * w;
                for (int x = 0; x < w; x++)
                {
                    TerrainDef t = top[x], b = BaseRow[x];
                    if (!lastKnown || t != lastTop || b != lastBase)
                    {
                        lastKnown = true;
                        lastTop = t;
                        lastBase = b;
                        lastCode = Classify(t, b, out lastIce);
                        anyIce |= lastIce;
                        anyBridge |= (lastCode & BridgeBit) != 0;
                    }
                    code[o + x] = lastCode;
                    ice[o + x] = lastIce ? 1f : 0f;
                }
            }

            internal static byte Classify(TerrainDef top, TerrainDef bas, out bool iced)
            {
                iced = top != null && bas != null && RwIceOver(top, bas);
                TerrainDef t = top != null && RwWaterFloor(top, bas) ? top : bas;
                if (t == null || RwPuddle(t)) return 0;
                byte c = t.IsRiver ? (byte)2 : t.IsWater ? (byte)1 : (byte)0;
                if (c == 0) return 0;
                if (RwOurs(t)) c |= OursBit;
                if (top != null && top != bas && !top.IsWater && (top.bridge || !top.temporary && !top.natural)) c |= BridgeBit;
                return c;
            }

            private bool Due()
            {
                return Stopwatch.GetTimestamp() - pieceStart >= pieceTicks;
            }

            internal IEnumerable<bool> Steps()
            {
                if (rows != h) throw new InvalidOperationException("not every row was read");
                pieceStart = Stopwatch.GetTimestamp();
                for (int r = 0; r < h; r++)
                {
                    RowDistances(r);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                for (int x = 0; x < w; x++)
                {
                    ColumnDistances(sd, x);
                    ColumnDistances(tmp, x);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                for (int r = 0; r < h; r++)
                {
                    Compose(r);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                for (int b = 0; b < 2; b++)
                    foreach (bool piece in Blur(sd))
                        yield return piece;
                for (int r = 0; r < h; r++)
                {
                    MarkNarrow(r);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                if (anyNarrow)
                    for (int r = 0; r < h; r++)
                    {
                        KeepNarrow(r);
                        if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                    }
                if (anyBridge)
                    for (int r = 0; r < h; r++)
                    {
                        Abutments(r);
                        if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                    }
                if (anyIce)
                    foreach (bool piece in Blur(ice))
                        yield return piece;
                for (int z = 0; z < g.H; z++)
                    for (int x = 0; x < g.W; x += 32)
                    {
                        NearEdges(z, x, Math.Min(x + 32, g.W));
                        if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                    }
                for (int z = -g.South; z < g.North; z++)
                {
                    Decide(z);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                yield return false;
                Finish();
            }

            private void RowDistances(int r)
            {
                int o = r * w;
                for (int x = 0; x < w; x++) line[x] = (code[o + x] & KindBits) == 0 ? 0f : float.PositiveInfinity;
                Envelope(line, w, env, hull, bounds);
                Array.Copy(env, 0, sd, o, w);
                for (int x = 0; x < w; x++) line[x] = (code[o + x] & OursBit) != 0 ? 0f : float.PositiveInfinity;
                Envelope(line, w, env, hull, bounds);
                Array.Copy(env, 0, tmp, o, w);
            }

            private void ColumnDistances(float[] d, int x)
            {
                for (int r = 0; r < h; r++) line[r] = d[r * w + x];
                Envelope(line, h, env, hull, bounds);
                for (int r = 0; r < h; r++) d[r * w + x] = float.IsPositiveInfinity(env[r]) ? 10000f : Mathf.Sqrt(env[r]);
            }

            internal static void Envelope(float[] f, int n, float[] d, int[] v, float[] z)
            {
                int k = -1;
                for (int i = 0; i < n; i++)
                {
                    float fi = f[i];
                    if (float.IsPositiveInfinity(fi)) continue;
                    float q = fi + (float)i * (float)i;
                    float s = float.NegativeInfinity;
                    while (k >= 0)
                    {
                        int p = v[k];
                        s = (q - f[p] - (float)p * (float)p) / (2f * (float)(i - p));
                        if (!(s <= z[k])) break;
                        k--;
                    }
                    k++;
                    v[k] = i;
                    z[k] = k == 0 ? float.NegativeInfinity : s;
                    z[k + 1] = float.PositiveInfinity;
                }
                if (k < 0)
                {
                    for (int j = 0; j < n; j++) d[j] = float.PositiveInfinity;
                    return;
                }
                int l = 0;
                for (int j = 0; j < n; j++)
                {
                    while (z[l + 1] < (float)j) l++;
                    int p = v[l];
                    float dj = j - p;
                    d[j] = dj * dj + f[p];
                }
            }

            private void Compose(int r)
            {
                int o = r * w;
                for (int x = 0; x < w; x++)
                {
                    int i = o + x;
                    float s = (code[i] & KindBits) != 0 ? Mathf.Min(sd[i], Cap) - 0.5f : 0.5f - Mathf.Min(tmp[i], Cap);
                    sd[i] = s;
                    if (s >= 1f) code[i] |= WideBit;
                }
            }

            private IEnumerable<bool> Blur(float[] a)
            {
                for (int r = 0; r < h; r++)
                {
                    BlurAcross(a, r);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
                Array.Clear(sums, 0, w);
                int top = Mathf.Min(1, h - 1);
                sumCount = top + 1;
                for (int r = 0; r <= top; r++)
                    for (int x = 0; x < w; x++) sums[x] += tmp[r * w + x];
                for (int r = 0; r < h; r++)
                {
                    BlurDown(a, r);
                    if (Due()) { yield return false; pieceStart = Stopwatch.GetTimestamp(); }
                }
            }

            private void BlurAcross(float[] a, int row)
            {
                const int R = 1;
                float k = 1f / (float)(2 * R + 1);
                int lo = Mathf.Min(R, w), hi = Mathf.Max(lo, w - R - 1);
                int o = row * w, count = 0;
                float sum = 0f;
                int head = Mathf.Min(R, w - 1);
                for (int j = 0; j <= head; j++)
                {
                    sum += a[o + j];
                    count++;
                }
                for (int x = 0; x < lo; x++)
                {
                    tmp[o + x] = sum / (float)count;
                    int add = x + R + 1;
                    if (add < w)
                    {
                        sum += a[o + add];
                        count++;
                    }
                }
                for (int x = lo; x < hi; x++)
                {
                    tmp[o + x] = sum * k;
                    sum += a[o + x + R + 1] - a[o + x - R];
                }
                for (int x = hi; x < w; x++)
                {
                    tmp[o + x] = sum / (float)count;
                    int add = x + R + 1, sub = x - R;
                    if (add < w)
                    {
                        sum += a[o + add];
                        count++;
                    }
                    if (sub >= 0)
                    {
                        sum -= a[o + sub];
                        count--;
                    }
                }
            }

            private void BlurDown(float[] a, int row)
            {
                const int R = 1;
                int o = row * w;
                float inv = 1f / (float)sumCount;
                for (int x = 0; x < w; x++) a[o + x] = sums[x] * inv;
                int add = row + R + 1, sub = row - R;
                if (add < h && sub >= 0)
                {
                    int ao = add * w, so = sub * w;
                    for (int x = 0; x < w; x++) sums[x] += tmp[ao + x] - tmp[so + x];
                }
                else if (add < h)
                {
                    int ao = add * w;
                    for (int x = 0; x < w; x++) sums[x] += tmp[ao + x];
                    sumCount++;
                }
                else if (sub >= 0)
                {
                    int so = sub * w;
                    for (int x = 0; x < w; x++) sums[x] -= tmp[so + x];
                    sumCount--;
                }
            }

            private void MarkNarrow(int row)
            {
                int o = row * w, lo = row > 0 ? row - 1 : 0, hi = row < h - 1 ? row + 1 : h - 1;
                for (int x = 0; x < w; x++)
                {
                    byte c = code[o + x];
                    if ((c & KindBits) == 0 || (c & WideBit) != 0) continue;
                    int x0 = x > 0 ? x - 1 : 0, x1 = x + 1 < w ? x + 1 : w - 1;
                    bool wide = false;
                    for (int r = lo; r <= hi && !wide; r++)
                        for (int xx = x0; xx <= x1; xx++)
                            if ((code[r * w + xx] & WideBit) != 0)
                            {
                                wide = true;
                                break;
                            }
                    if (wide) continue;
                    code[o + x] = (byte)(c | NarrowBit);
                    anyNarrow = true;
                }
            }

            private bool Water(int i) => (code[i] & KindBits) != 0;

            private bool Narrow(int i) => (code[i] & NarrowBit) != 0;

            private void KeepNarrow(int m)
            {
                int o = m * w;
                for (int n = 0; n < w; n++)
                {
                    int i = o + n;
                    if (Narrow(i))
                    {
                        int count = 0;
                        if (n > 0 && Water(i - 1)) count++;
                        if (n + 1 < w && Water(i + 1)) count++;
                        if (m > 0 && Water(i - w)) count++;
                        if (m < h - 1 && Water(i + w)) count++;
                        sd[i] = Mathf.Max(sd[i], count >= 2 ? 0.62f : 0.56f);
                    }
                    else if ((code[i] & KindBits) == 2 && sd[i] < 0.45f
                        && (n > 0 && Narrow(i - 1) || n + 1 < w && Narrow(i + 1) || m > 0 && Narrow(i - w) || m < h - 1 && Narrow(i + w)))
                        sd[i] = Mathf.Max(sd[i], 0.45f);
                }
                if (m >= h - 1) return;
                for (int x = 0; x < w - 1; x++)
                {
                    int a = o + x, b = a + 1, c = a + w, d = c + 1;
                    if (Water(a) && Water(d) && !Water(b) && !Water(c) && (Narrow(a) || Narrow(d)))
                    {
                        sd[b] = Mathf.Max(sd[b], -0.18f);
                        sd[c] = Mathf.Max(sd[c], -0.18f);
                    }
                    else if (Water(b) && Water(c) && !Water(a) && !Water(d) && (Narrow(b) || Narrow(c)))
                    {
                        sd[a] = Mathf.Max(sd[a], -0.18f);
                        sd[d] = Mathf.Max(sd[d], -0.18f);
                    }
                }
            }

            private void Abutments(int row)
            {
                int o = row * w;
                for (int x = 0; x < w; x++)
                {
                    int i = o + x;
                    if ((code[i] & BridgeBit) == 0 || !Water(i)) continue;
                    bool touches = false;
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int xx = x + dx, r = row + dz;
                            if (xx < 0 || r < 0 || xx >= w || r >= h) continue;
                            int j = r * w + xx;
                            if (Water(j)) continue;
                            touches = true;
                            sd[j] = Mathf.Min(sd[j], dx == 0 || dz == 0 ? -1.05f : -0.8f);
                        }
                    sd[i] = touches ? Mathf.Clamp(sd[i], 0.4f, 0.5f) : Mathf.Max(sd[i], 0.4f);
                }
            }

            private void NearEdges(int z, int x0, int x1)
            {
                byte[] kind = g.Kind;
                int r = z + g.South;
                if (x0 == 0)
                {
                    int lo = Math.Max(r - 1, 0), hi = Math.Min(r + 1, h - 1);
                    for (int col = 0; col < w; col++)
                    {
                        bool open = false;
                        for (int rr = lo; rr <= hi && !open; rr++) open = kind[rr * w + col] != RainGrid.Inside;
                        column[col] = open;
                    }
                }
                for (int x = x0; x < x1; x++)
                {
                    int col = x + g.West;
                    if (kind[r * w + col] != RainGrid.Inside || !(column[col] || col > 0 && column[col - 1] || col + 1 < w && column[col + 1])) continue;
                    for (int dz = -StitchCells; dz <= StitchCells; dz++)
                        for (int dx = -StitchCells; dx <= StitchCells; dx++)
                        {
                            int d2 = dx * dx + dz * dz;
                            if (d2 >= Reach2 || !Has(x + dx, z + dz)) continue;
                            int c = g.Index(x + dx, z + dz);
                            if (g.Kind[c] == RainGrid.Inside) continue;
                            byte had = nearOff[c];
                            if (had != 0)
                            {
                                int o = had - 1, ox = o / Side - StitchCells, oz = o % Side - StitchCells;
                                if (ox * ox + oz * oz <= d2) continue;
                            }
                            nearOff[c] = (byte)(1 + (StitchCells - dx) * Side + StitchCells - dz);
                        }
                }
            }

            private void Stitch(int x, int z, int cell, byte own, bool open)
            {
                byte off = nearOff[cell];
                if (off == 0) return;
                int o = off - 1, ox = o / Side - StitchCells, oz = o % Side - StitchCells;
                float weight = Mathf.Clamp01((StitchCells + 1f - Mathf.Sqrt(ox * ox + oz * oz)) / StitchCells);
                if (weight <= 0f) return;
                stitchRefs.Add(Ref(x, z));
                stitchEdges.Add(RealisticRainRules.TexelOf(x + ox, z + oz, g.East));
                stitchOwn.Add(own);
                stitchWeights.Add(weight);
                stitchOpen.Add(open);
            }

            private void Finish()
            {
                var index = new Dictionary<int, int>(targets.Count);
                for (int c = 0; c < targets.Count; c++) index[targets[c]] = c;
                for (int k = 0; k < near.Count; k++)
                {
                    if (near[k] >= 0) continue;
                    if (!index.TryGetValue(~near[k], out int c))
                    {
                        Problem = "a shore cell was not found";
                        return;
                    }
                    near[k] = ~c;
                }
                first.Add(near.Count);
                g.ShoreLand = land.ToArray();
                g.ShoreWater = water.ToArray();
                g.ShoreWaterRef = waterRefs.ToArray();
                g.ShoreClosed = closed.ToArray();
                g.ShoreClosedOff = closedOff.ToArray();
                g.ShoreClosedRef = closedRefs.ToArray();
                g.ShoreTarget = targets.ToArray();
                g.ShoreOwn = owns.ToArray();
                g.ShoreFirst = first.ToArray();
                g.ShoreNear = near.ToArray();
                g.ShoreQuadrants = 0;
                foreach (int t in g.ShoreTarget) g.ShoreQuadrants |= 1 << (t >> RefShift);
                g.StitchRef = stitchRefs.ToArray();
                g.StitchEdge = stitchEdges.ToArray();
                g.StitchOwn = stitchOwn.ToArray();
                g.StitchWeight = stitchWeights.ToArray();
                g.StitchOpen = stitchOpen.ToArray();
            }

            private bool Has(int x, int z) => x >= -g.West && x < g.East && z >= -g.South && z < g.North;

            private float SdAt(int x, int z) => sd[(z + g.South) * w + x + g.West];

            private void Decide(int z)
            {
                for (int x = -g.West; x < g.East; x++)
                {
                    int cell = g.Index(x, z);
                    byte kind = g.SnowKind[cell];
                    if (kind == RainGrid.SnowClosed || g.Kind[cell] == RainGrid.Inside) continue;
                    float s = sd[cell], share = anyIce ? ice[cell] : 0f;
                    if (kind >= RainGrid.SnowClosedLand)
                    {
                        byte shut = RealisticRainRules.ShoreByte(RealisticRainRules.ShoreSd(s, share, false));
                        closed.Add(shut);
                        closedOff.Add(kind == RainGrid.SnowClosedWater ? WaterShore : LandShore);
                        closedRefs.Add(Ref(x, z));
                        Stitch(x, z, cell, shut, false);
                        continue;
                    }
                    bool wetShown = kind == RainGrid.SnowWater;
                    byte a = RealisticRainRules.ShoreByte(RealisticRainRules.ShoreSd(s, share, wetShown && s <= 0f));
                    Stitch(x, z, cell, a, true);
                    int own = -1;
                    if (wetShown)
                    {
                        water.Add(a);
                        waterRefs.Add(Ref(x, z));
                    }
                    else
                    {
                        own = landCount++;
                        land.Add(a);
                    }
                    if (!RealisticRainRules.ShoreTakesSnow(s)) continue;
                    targets.Add(Ref(x, z));
                    owns.Add(own);
                    first.Add(near.Count);
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0 || !Has(x + dx, z + dz)) continue;
                            float ns = SdAt(x + dx, z + dz);
                            if (!RealisticRainRules.ShoreGivesSnow(ns)) continue;
                            int nc = g.Index(x + dx, z + dz);
                            bool taker = RainGrid.Open(g.SnowKind[nc]) && g.Kind[nc] != RainGrid.Inside && RealisticRainRules.ShoreTakesSnow(ns);
                            near.Add(taker ? ~Ref(x + dx, z + dz) : Ref(x + dx, z + dz));
                        }
                }
            }

            private int Ref(int x, int z)
            {
                int q = RealisticRainRules.QuadrantOf(x, z);
                RealisticRainRules.TextureSize(q, g.West, g.South, g.East, g.North, out int tw, out int _);
                return (q << RefShift) | RealisticRainRules.TexelOf(x, z, tw);
            }
        }

        private const int RefShift = 28, RefMask = (1 << RefShift) - 1;

        private static void ShoreRow(Map map, CellRect row, int z, ShoreBuild shore, TerrainDef[] top)
        {
            try
            {
                if (HorizonWorld.CopyTerrain(map, "terrain.base", row, shore.BaseRow)) shore.Read(z, top);
                else shore.Failed = true;
            }
            catch (Exception ex)
            {
                shore.Failed = true;
                Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Rain outside: the snow waterline with Realistic Water could not be read; this ring keeps +-0.85. " + ex, 0x45485257);
            }
        }

        private static bool ShoreStep(IEnumerator<bool> steps, ShoreBuild shore)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (steps.MoveNext()) return true;
            }
            catch (Exception ex)
            {
                shore.Failed = true;
                Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Rain outside: the snow waterline with Realistic Water could not be made; this ring keeps +-0.85. " + ex, 0x45485258);
            }
            finally
            {
                double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                shore.Pieces++;
                shore.WorkMs += ms;
                shore.LongestMs = Math.Max(shore.LongestMs, ms);
            }
            return false;
        }

        private static void ShoreFinish(RainGrid g, ShoreBuild shore, int openCells)
        {
            g.ShorePieces = shore.Pieces;
            g.ShoreWorkMs = shore.WorkMs;
            g.ShoreLongestMs = shore.LongestMs;
            if (!shore.Failed)
            {
                if (shore.Problem == null && g.ShoreLand != null && g.ShoreLand.Length == openCells) return;
                Log.ErrorOnce(IntegrationLog.Prefix + "Realistic Rain outside: the snow waterline counted " + (g.ShoreLand?.Length ?? -1) + " open cells, the snow "
                    + openCells + (shore.Problem != null ? " (" + shore.Problem + ")" : "") + "; this ring keeps +-0.85.", 0x45485256);
            }
            g.ShoreLand = g.ShoreWater = g.ShoreClosed = g.ShoreClosedOff = g.StitchOwn = null;
            g.ShoreWaterRef = g.ShoreClosedRef = g.ShoreTarget = g.ShoreOwn = g.ShoreFirst = g.ShoreNear = g.StitchRef = g.StitchEdge = null;
            g.StitchWeight = null;
            g.StitchOpen = null;
        }

        private static void ApplyShore(RainMap st, RainGrid g, bool shore)
        {
            st.ShoreCells = 0;
            if (g.ShoreWaterRef == null) return;
            if (shore != st.ShoreWritten)
            {
                for (int j = 0; j < g.ShoreWaterRef.Length; j++)
                {
                    int r = g.ShoreWaterRef[j];
                    st.SnowPx[r >> RefShift][r & RefMask] = new Color32(0, 0, 255, shore ? g.ShoreWater[j] : WaterShore);
                }
                for (int j = 0; j < g.ShoreClosedRef.Length; j++)
                {
                    int r = g.ShoreClosedRef[j];
                    st.SnowPx[r >> RefShift][r & RefMask].a = shore ? g.ShoreClosed[j] : g.ShoreClosedOff[j];
                }
                st.ShoreWritten = shore;
            }
            if (!shore) return;
            StitchShore(st, g);
            TakeShoreSnow(st, g, true);
        }

        private static int StitchShore(RainMap st, RainGrid g)
        {
            int[] refs = g.StitchRef;
            st.ShoreStitched = 0;
            if (refs == null) return 0;
            Color32[] ne = st.SnowPx[RealisticRainRules.NorthEast];
            bool read = st.EdgeRead;
            int changed = 0, stitched = 0;
            for (int k = 0; k < refs.Length; k++)
            {
                byte own = g.StitchOwn[k], a = own;
                if (read)
                {
                    Color32 edge = ne[g.StitchEdge[k]];
                    if ((edge.b != 0) == g.StitchOpen[k])
                    {
                        a = (byte)(own + (edge.a - own) * g.StitchWeight[k] + 0.5f);
                        stitched++;
                    }
                }
                int r = refs[k];
                Color32[] px = st.SnowPx[r >> RefShift];
                int texel = r & RefMask;
                if (px[texel].a == a) continue;
                px[texel].a = a;
                changed |= 1 << (r >> RefShift);
            }
            st.ShoreStitched = stitched;
            return changed;
        }

        private static int TakeShoreSnow(RainMap st, RainGrid g, bool refresh)
        {
            int[] targets = g.ShoreTarget;
            if (st.ShoreOwnR == null || st.ShoreOwnR.Length != targets.Length)
            {
                st.ShoreOwnR = new byte[targets.Length];
                refresh = true;
            }
            if (refresh)
                for (int c = 0; c < targets.Length; c++)
                {
                    int t = targets[c];
                    st.ShoreOwnR[c] = g.ShoreOwn[c] >= 0 ? st.SnowPx[t >> RefShift][t & RefMask].r : (byte)0;
                }
            int changed = 0, taking = 0;
            for (int c = 0; c < targets.Length; c++)
            {
                int t = targets[c];
                Color32[] px = st.SnowPx[t >> RefShift];
                int texel = t & RefMask;
                if (st.ShoreOwnR[c] > 0) continue;
                int sum = 0, count = 0;
                for (int k = g.ShoreFirst[c]; k < g.ShoreFirst[c + 1]; k++)
                {
                    int n = g.ShoreNear[k];
                    byte r = n < 0 ? st.ShoreOwnR[~n] : st.SnowPx[n >> RefShift][n & RefMask].r;
                    if (r == 0) continue;
                    sum += r;
                    count++;
                }
                byte took = RealisticRainRules.ShoreMean(sum, count);
                if (took > 0) taking++;
                if (px[texel].r == took) continue;
                px[texel].r = took;
                changed |= 1 << (t >> RefShift);
            }
            st.ShoreCells = taking;
            return changed;
        }

        private static void ShoreEdgeChanged(RainMap st, RainGrid g)
        {
            int changed = st.ShoreWritten && g.ShoreTarget != null ? TakeShoreSnow(st, g, false) | StitchShore(st, g) : 0;
            changed |= 1 << RealisticRainRules.NorthEast;
            for (int q = 0; q < 4; q++)
                if ((changed & (1 << q)) != 0) Upload(st.SnowTex[q], st.SnowPx[q], ref st.SnowEdgeUploads);
        }

        internal sealed partial class RainMap
        {
            internal bool ShoreWritten;
            internal byte[] ShoreOwnR;
            internal int ShoreCells, ShoreModeChanges;
            internal bool EdgeRead;
            internal int ShoreStitched;
        }

#if EH_DEV
        internal static string ShoreReport(Map map)
        {
            RainGrid g = map == null ? null : grids.Current(map);
            if (g == null || !maps.TryGetValue(map, out RainMap st) || st.SnowGrid != g) return "shore=no grid shown";
            int waterLike = 0, landLike = 0, took = 0;
            if (g.ShoreWaterRef != null)
                foreach (int r in g.ShoreWaterRef)
                {
                    Color32 px = st.SnowPx[r >> RefShift][r & RefMask];
                    if (px.a >= 128) waterLike++;
                    else landLike++;
                    if (px.r > 0) took++;
                }
            Color32[] ne = st.SnowPx[RealisticRainRules.NorthEast];
            var open = new Seam();
            var shut = new Seam();
            for (int j = 0; j < g.EdgeTexel.Length && open.Pairs < 400; j++)
            {
                Color32 rr = ne[g.EdgeTexel[j]];
                if (rr.a < 128) continue;
                int x = g.EdgeMap[j] % g.W, z = g.EdgeMap[j] / g.W;
                foreach ((int dx, int dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int ox = x + dx, oz = z + dz;
                    if (ox < -g.West || ox >= g.East || oz < -g.South || oz >= g.North) continue;
                    int cell = g.Index(ox, oz);
                    byte kind = g.SnowKind[cell];
                    if (g.Kind[cell] == RainGrid.Inside || kind == RainGrid.SnowClosed) continue;
                    int q = RealisticRainRules.QuadrantOf(ox, oz);
                    RealisticRainRules.TextureSize(q, g.West, g.South, g.East, g.North, out int tw, out int _);
                    Color32 eh = st.SnowPx[q][RealisticRainRules.TexelOf(ox, oz, tw)];
                    (RainGrid.Open(kind) ? open : shut).Add(rr, eh, $"({x},{z})a{rr.a}r{rr.r}{HorizonWorld.TerrainAt(map, new IntVec3(x, 0, z))?.defName}"
                        + $"->({ox},{oz})a{eh.a}r{eh.r}{HorizonWorld.TerrainAt(map, new IntVec3(ox, 0, oz))?.defName}");
                    break;
                }
            }
            return $"waterTexels={waterLike + landLike} waterLike={waterLike} landLike(ice)={landLike} waterTookSnow={took} closedTexels={g.ShoreClosedRef?.Length ?? 0}"
                + $" seamWater={open} seamClosed={shut}";
        }

        private sealed class Seam
        {
            internal int Pairs;
            private double diff, rrSum, ehSum;
            private readonly List<string> sample = new List<string>();

            internal void Add(Color32 rr, Color32 eh, string text)
            {
                Pairs++;
                diff += Math.Abs(rr.a - eh.a);
                rrSum += rr.a;
                ehSum += eh.a;
                if (sample.Count < 24) sample.Add(text + "d" + Math.Abs(rr.a - eh.a));
            }

            public override string ToString() => Pairs == 0 ? "none"
                : $"{Pairs} meanAlphaRR={rrSum / Pairs:0} meanAlphaOutside={ehSum / Pairs:0} meanDiff={diff / Pairs:0.0} [{string.Join(" ", sample)}]";
        }
#endif

        private static string ShoreSummary(Map map, RainGrid g, RainMap st)
        {
            bool on = g != null && st != null && ShoreOn(map, st, g);
            return $" shore={ShoreDetail} rwShoreNow={on} shoreWritten={st?.ShoreWritten ?? false} shoreLand={g?.ShoreLand?.Length ?? 0}"
                + $" shoreWater={g?.ShoreWater?.Length ?? 0} shoreClosed={g?.ShoreClosed?.Length ?? 0} shoreTakers={g?.ShoreTarget?.Length ?? 0}"
                + $" shoreTaking={st?.ShoreCells ?? 0} shoreModeChanges={st?.ShoreModeChanges ?? 0}"
                + $" shoreStitch={st?.ShoreStitched ?? 0}/{g?.StitchRef?.Length ?? 0} edgeRead={st?.EdgeRead ?? false}"
                + $" shoreBuild={g?.ShoreWorkMs ?? 0:0.0}ms/{g?.ShorePieces ?? 0} pieces longest={g?.ShoreLongestMs ?? 0:0.00}ms";
        }
    }
}
