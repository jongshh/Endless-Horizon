using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using EndlessHorizon.Api;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class RealisticWaterSheets
    {
        private const string Owner = RealisticWaterBank.Owner;
        internal const int Block = 32, MaxVerts = 4096;
        private const double StepMs = 0.75;
        private const double NewMaterialMs = 0.1;

        private static readonly int[] FanIndices = Indices(9, new[] { 0, 1, 8, 1, 2, 8, 2, 3, 8, 3, 4, 8, 4, 5, 8, 5, 6, 8, 6, 7, 8, 7, 0, 8 });
        private static readonly int[] QuadIndices = Indices(4, new[] { 0, 1, 2, 0, 2, 3 });

        private static int[] Indices(int per, int[] shape)
        {
            int shapes = MaxVerts / per;
            var all = new int[shapes * shape.Length];
            for (int k = 0, i = 0; k < shapes; k++)
                foreach (int v in shape) all[i++] = k * per + v;
            return all;
        }

        internal static (int[] indices, int count) IndicesOf(Part p) => p.Per == 9
            ? (FanIndices, p.Verts.Count / 9 * 24)
            : (QuadIndices, p.Verts.Count / 4 * 6);

        internal static string Detail { get; private set; } = "off: not set up";
        private static bool on, broken;

        internal const int Water = 1, Temporary = 2, Natural = 4, Bridge = 8, Ours = 16, Puddle = 32, WetSand = 64,
            HotSpring = 128, Fresh = 256, Soft = 512, SoftParts = 1024, PoolBlock = 2048, Blended = 4096, SpringFlood = 8192;
        internal const int PairIce = 1, PairFloor = 2;
        private const int MaxLooks = 254;

        private delegate Material GroundMatFn(Material look, bool over, out int id);

        private static Func<TerrainDef, bool> oursFn, puddleFn, wetSandFn, hotSpringFn, softFn;
        private static Func<bool> hotSpringsOursFn;
        private static GroundMatFn groundMatFn;
        private static Action<float[], int, int> distanceFn;
        private static Action<float[], int, int, int, float[]> blurFn;
        private static Func<MapComponent, float> mistLevelFn, flyLevelFn;
        private static Func<bool> shoreShapingFn, firefliesFn;
        private static FieldInfo mistMatField, flyMatField, poolMatField, steamMatField;
        private static int fieldId, toxId, tintId, hotId, sizeId, bandId;

        internal static string Enable(Type compType)
        {
            on = false;
            try
            {
                string problem = Shape(compType);
                if (problem != null)
                {
                    Detail = "off: " + problem;
                    return problem;
                }
                fieldId = Shader.PropertyToID("_RRiv_Field");
                toxId = Shader.PropertyToID("_RRiv_Tox");
                tintId = Shader.PropertyToID("_RRiv_StoneTint");
                hotId = Shader.PropertyToID("_RRiv_Hot");
                sizeId = Shader.PropertyToID("_RRiv_MapSize");
                bandId = Shader.PropertyToID("_RRiv_BandInfo");
            }
            catch (Exception ex)
            {
                Log.Error(IntegrationLog.Prefix + "Realistic Water's sheets outside the map could not be set up and stay off. " + ex);
                Detail = "off: setup failed";
                return "setup failed: " + ex.GetType().Name;
            }
            on = true;
            Detail = "on: its ground blends, marsh mist, fireflies and hot springs continue outside";
            return null;
        }

        internal static string Shape(Type compType)
        {
            if (compType == null) return "Realistic Water's map component not found";
            Assembly rw = compType.Assembly;
            Type bankLayer = rw.GetType("RealisticRivers.SectionLayer_RiverBank"), mist = rw.GetType("RealisticRivers.SectionLayer_MarshMist"),
                flies = rw.GetType("RealisticRivers.SectionLayer_Fireflies"), hot = rw.GetType("RealisticRivers.SectionLayer_HotSpring"),
                mod = rw.GetType("RealisticRivers.RealisticRiversMod");
            if (bankLayer == null || mist == null || flies == null || hot == null || mod == null) return "its sheet layers not found";
            oursFn = Static<Func<TerrainDef, bool>>(compType, "Ours", typeof(TerrainDef));
            puddleFn = Static<Func<TerrainDef, bool>>(compType, "Puddle", typeof(TerrainDef));
            wetSandFn = Static<Func<TerrainDef, bool>>(compType, "WetSand", typeof(TerrainDef));
            hotSpringFn = Static<Func<TerrainDef, bool>>(compType, "IsHotSpring", typeof(TerrainDef));
            if (oursFn == null || puddleFn == null || wetSandFn == null || hotSpringFn == null) return "its terrain sets (Ours, Puddle, WetSand, IsHotSpring) not as read";
            softFn = Static<Func<TerrainDef, bool>>(bankLayer, "IsSoftGround", typeof(TerrainDef));
            if (softFn == null) return "its soft ground rule (IsSoftGround) not as read";
            MethodInfo ground = AccessTools.Method(bankLayer, "GroundMat", new[] { typeof(Material), typeof(bool), typeof(int).MakeByRefType() });
            if (ground == null || !ground.IsStatic || ground.ReturnType != typeof(Material)) return "its ground blend materials (GroundMat) not as read";
            groundMatFn = (GroundMatFn)Delegate.CreateDelegate(typeof(GroundMatFn), ground);
            MethodInfo hotOurs = AccessTools.PropertyGetter(compType, "HotSpringsOurs");
            if (hotOurs == null || !hotOurs.IsStatic || hotOurs.ReturnType != typeof(bool)) return "its hot spring flag (HotSpringsOurs) not as read";
            hotSpringsOursFn = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), hotOurs);
            distanceFn = Static<Action<float[], int, int>>(compType, "Distance", typeof(float[]), typeof(int), typeof(int));
            blurFn = Static<Action<float[], int, int, int, float[]>>(compType, "Blur", typeof(float[]), typeof(int), typeof(int), typeof(int), typeof(float[]));
            if (distanceFn == null || blurFn == null) return "its distance and blur (Distance, Blur) not as read";
            mistLevelFn = Getter(compType, "MarshMistLevel");
            flyLevelFn = Getter(compType, "FireflyLevel");
            if (mistLevelFn == null || flyLevelFn == null) return "its mist and firefly levels not as read";
            FieldInfo settingsField = AccessTools.Field(mod, "Settings");
            if (settingsField == null || !settingsField.IsStatic || settingsField.FieldType.IsValueType) return "its settings not found";
            FieldInfo shoreShaping = AccessTools.Field(settingsField.FieldType, "shoreShaping"), fireflies = AccessTools.Field(settingsField.FieldType, "fireflies");
            if (shoreShaping?.FieldType != typeof(bool) || fireflies?.FieldType != typeof(bool) || shoreShaping.IsStatic || fireflies.IsStatic)
                return "its settings (shoreShaping, fireflies) not as read";
            shoreShapingFn = Setting(settingsField, shoreShaping);
            firefliesFn = Setting(settingsField, fireflies);
            FieldInfo Mat(Type t, string name)
            {
                FieldInfo f = AccessTools.Field(t, name);
                return f != null && f.IsStatic && f.FieldType == typeof(Material) ? f : null;
            }
            mistMatField = Mat(mist, "Mat");
            flyMatField = Mat(flies, "Mat");
            poolMatField = Mat(hot, "Pool");
            steamMatField = Mat(hot, "Steam");
            if (mistMatField == null || flyMatField == null || poolMatField == null || steamMatField == null) return "its sheet materials not found";
            return null;
        }

        private static T Static<T>(Type type, string name, params Type[] args) where T : Delegate
        {
            MethodInfo m = AccessTools.Method(type, name, args);
            if (m == null || !m.IsStatic) return null;
            return Delegate.CreateDelegate(typeof(T), m, false) as T;
        }

        private static Func<bool> Setting(FieldInfo settings, FieldInfo flag)
        {
            var at = System.Linq.Expressions.Expression.Field(null, settings);
            var body = System.Linq.Expressions.Expression.AndAlso(
                System.Linq.Expressions.Expression.NotEqual(at, System.Linq.Expressions.Expression.Constant(null, settings.FieldType)),
                System.Linq.Expressions.Expression.Field(at, flag));
            return System.Linq.Expressions.Expression.Lambda<Func<bool>>(body).Compile();
        }

        private static Func<MapComponent, float> Getter(Type compType, string name)
        {
            PropertyInfo p = AccessTools.Property(compType, name);
            if (p == null || p.PropertyType != typeof(float) || p.GetGetMethod(true) == null || p.GetGetMethod(true).IsStatic) return null;
            var arg = System.Linq.Expressions.Expression.Parameter(typeof(MapComponent), "comp");
            var body = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Convert(arg, compType), p);
            return System.Linq.Expressions.Expression.Lambda<Func<MapComponent, float>>(body, arg).Compile();
        }

        internal static bool On => on && !broken;

        internal sealed class Input
        {
            internal bool Ground, Flies, Hot, Failed;
            internal bool[] Outside, Roofed, Fogged;
            internal float[] RowOutside, RowRoof, RowFogged;
            internal float LowY, HighY, PoolY;
            internal double ReadMs, ReadLongestMs;
            internal readonly Dictionary<TerrainDef, int> Index = new Dictionary<TerrainDef, int>(ReferenceEqualityComparer.Instance);
            internal readonly List<TerrainDef> Defs = new List<TerrainDef>();
            internal readonly List<int> Flags = new List<int>(), Look = new List<int>(), BlendA = new List<int>(), BlendB = new List<int>();
            internal readonly List<bool> Noted = new List<bool>();
            internal readonly List<Material> Looks = new List<Material>();
            internal readonly Dictionary<int, int> Pairs = new Dictionary<int, int>();
            internal int Soil = -1;

            internal int IndexOf(TerrainDef t)
            {
                if (Index.TryGetValue(t, out int i)) return i;
                i = Defs.Count;
                Index[t] = i;
                Defs.Add(t);
                Flags.Add(0);
                Look.Add(-1);
                BlendA.Add(-1);
                BlendB.Add(-1);
                Noted.Add(false);
                return i;
            }
        }

        internal static Input Begin(int sx, int cells)
        {
            if (!On) return null;
            try
            {
                var input = new Input
                {
                    Ground = shoreShapingFn(),
                    Flies = firefliesFn(),
                    Hot = hotSpringsOursFn(),
                    Outside = new bool[cells],
                    RowOutside = new float[sx],
                    LowY = Altitudes.AltitudeFor((AltitudeLayer)2) + 0.01f,
                    HighY = Altitudes.AltitudeFor((AltitudeLayer)28),
                    PoolY = Altitudes.AltitudeFor((AltitudeLayer)2) + 0.012f,
                };
                if (input.Flies)
                {
                    input.Roofed = new bool[cells];
                    input.Fogged = new bool[cells];
                    input.RowRoof = new float[sx];
                    input.RowFogged = new float[sx];
                }
                return input;
            }
            catch (Exception ex)
            {
                Fail("reading Realistic Water's settings for its sheets", ex);
                return null;
            }
        }

        internal static bool ReadRow(Map map, Input input, CellRect row, int start)
        {
            if (input == null || input.Failed) return false;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                if (!HorizonWorld.Copy(map, "space.outside", row, input.RowOutside)
                    || input.Roofed != null && (!HorizonWorld.Copy(map, "surface.roof", row, input.RowRoof) || !HorizonWorld.Copy(map, "surface.fogged", row, input.RowFogged)))
                    throw new InvalidOperationException("the ring's outside, roofs or fog could not be read");
                int count = row.Width;
                for (int x = 0; x < count; x++)
                {
                    input.Outside[start + x] = input.RowOutside[x] >= 0.5f;
                    if (input.Roofed != null)
                    {
                        input.Roofed[start + x] = input.RowRoof[x] >= 0.5f;
                        input.Fogged[start + x] = input.RowFogged[x] >= 0.5f;
                    }
                }
            }
            catch (Exception ex)
            {
                input.Failed = true;
                Fail("reading the ring for its sheets", ex);
                return false;
            }
            Spent(input, t0);
            return true;
        }

        private static void Spent(Input input, long t0)
        {
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            input.ReadMs += ms;
            input.ReadLongestMs = Math.Max(input.ReadLongestMs, ms);
        }

        internal static void Note(Input input, TerrainDef t, bool blended, TerrainDef a, TerrainDef b)
        {
            if (input == null || input.Failed || t == null) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                NoteOne(input, t, blended, a, b);
            }
            catch (Exception ex)
            {
                input.Failed = true;
                Fail("reading Realistic Water's terrain rules for its sheets", ex);
            }
            Spent(input, t0);
        }

        private static void NoteOne(Input input, TerrainDef t, bool blended, TerrainDef a, TerrainDef b)
        {
            int i = input.IndexOf(t);
            if (input.Noted[i]) return;
            input.Noted[i] = true;
            int f = 0;
            if (t.IsWater) f |= Water;
            if (t.temporary) f |= Temporary;
            if (t.natural) f |= Natural;
            if (t.bridge) f |= Bridge;
            if (oursFn(t)) f |= Ours;
            if (puddleFn(t)) f |= Puddle;
            if (wetSandFn(t)) f |= WetSand;
            bool spring = hotSpringFn(t);
            if (spring) f |= HotSpring;
            if (t.defName == "SpringFlood") f |= SpringFlood;
            if (t.IsWater && !t.IsOcean && !t.temporary && !spring && !t.defName.Contains("Toxic")) f |= Fresh;
            bool soft = softFn(t);
            if (blended) f |= Blended;
            if (soft) f |= Soft;
            if (soft && (!blended || softFn(a) && softFn(b))) f |= SoftParts;
            if ((int)t.edgeType == 0 && !t.natural && !t.temporary && !t.IsWater && !blended) f |= PoolBlock;
            input.Flags[i] = f;
            if (soft && input.Looks.Count < MaxLooks)
            {
                Material look = t.DrawMatSingle;
                if (look != null)
                {
                    int k = input.Looks.IndexOf(look);
                    if (k < 0)
                    {
                        k = input.Looks.Count;
                        input.Looks.Add(look);
                    }
                    input.Look[i] = k;
                }
            }
            if (blended)
            {
                if (a != null) input.BlendA[i] = input.IndexOf(a);
                if (b != null) input.BlendB[i] = input.IndexOf(b);
            }
        }

        internal static void Close(Input input, Func<TerrainDef, TerrainDef, bool> iceOver, Func<TerrainDef, TerrainDef, bool> waterFloor,
            Func<TerrainDef, (bool blended, TerrainDef a, TerrainDef b)> blend, IEnumerable<(TerrainDef top, TerrainDef bas)> waterPairs)
        {
            if (input == null || input.Failed) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                input.Soil = input.IndexOf(TerrainDefOf.Soil);
                for (int i = 0; i < input.Defs.Count; i++)
                {
                    if (input.Noted[i]) continue;
                    (bool blended, TerrainDef a, TerrainDef b) = blend(input.Defs[i]);
                    NoteOne(input, input.Defs[i], blended, a, b);
                }
                foreach ((TerrainDef top, TerrainDef bas) in waterPairs)
                {
                    if (top == bas || top == null || bas == null) continue;
                    int p = (iceOver(top, bas) ? PairIce : 0) | (waterFloor(top, bas) ? PairFloor : 0);
                    if (p != 0) input.Pairs[input.IndexOf(top) << 16 | input.IndexOf(bas)] = p;
                }
            }
            catch (Exception ex)
            {
                input.Failed = true;
                Fail("reading Realistic Water's terrain rules for its sheets", ex);
            }
            Spent(input, t0);
        }

        internal sealed class Grid
        {
            internal int Sx, Sz, MinX, MinZ;
            internal int Lift;
            internal int[] Top, Base;
            internal bool[] Foundation, Found, Polluted, Outside, Roofed, Fogged;
            internal byte[] Marsh;
            internal int[] Flags, Look, BlendA, BlendB;
            internal Dictionary<int, int> Pairs = new Dictionary<int, int>();
            internal int Soil;
            internal bool Ground, Flies, Hot;
            internal float LowY, HighY, PoolY;
            internal Action<float[], int, int> Distance;
            internal Action<float[], int, int, int, float[]> Blur;

            internal bool Has(int t, int flag) => (Flags[t] & flag) != 0;

            internal bool IceOver(int t, int b) => t != b && Pairs.TryGetValue(t << 16 | b, out int p) && (p & PairIce) != 0;

            internal bool WaterFloor(int t, int b) => t != b && Pairs.TryGetValue(t << 16 | b, out int p) && (p & PairFloor) != 0;

            internal int Laid(int i) => WaterFloor(Top[i], Base[i]) ? Top[i] : Base[i];
        }

        internal sealed class Part
        {
            internal int MinX = int.MaxValue, MinZ = int.MaxValue, MaxX = int.MinValue, MaxZ = int.MinValue;
            internal int Key;
            internal readonly List<Vector3> Verts = new List<Vector3>();
            internal List<Color32> Colors;
            internal int Per;

            internal void Cover(int x0, int z0, int x1, int z1)
            {
                MinX = Math.Min(MinX, x0);
                MinZ = Math.Min(MinZ, z0);
                MaxX = Math.Max(MaxX, x1);
                MaxZ = Math.Max(MaxZ, z1);
            }

            internal CellRect Rect => CellRect.FromLimits(MinX, MinZ, MaxX, MaxZ);
        }

        internal sealed class Output
        {
            internal readonly List<Part> Ground = new List<Part>(), Mist = new List<Part>(), Flies = new List<Part>(), Pool = new List<Part>(), Steam = new List<Part>();
            internal readonly HashSet<int> UsedLooks = new HashSet<int>();
            internal Material[] Looks;
            internal Color32[] Hot;
            internal int Sx, Sz, W, H, GroundFans, MistCells, FlyQuads, PoolCells, SteamCells;
            internal int Lift, PlayMinZ;
            internal bool WithGround, WithFlies;
            internal double GroundMs, MistMs, FlyMs, HotMs, ConvertMs;
        }

        internal static Output Work(Input input, TerrainDef[] top, TerrainDef[] bas, bool[] foundation, bool[] polluted, byte[] marsh,
            int sx, int sz, int minX, int minZ, int w, int h, int lift, int playMinZ)
        {
            var clock = Stopwatch.StartNew();
            int n = sx * sz;
            var g = new Grid
            {
                Sx = sx, Sz = sz, MinX = minX, MinZ = minZ, Lift = lift, Top = new int[n], Base = new int[n], Foundation = foundation,
                Found = new bool[n], Polluted = polluted, Outside = input.Outside, Roofed = input.Roofed, Fogged = input.Fogged, Marsh = marsh,
                Flags = input.Flags.ToArray(), Look = input.Look.ToArray(), BlendA = input.BlendA.ToArray(), BlendB = input.BlendB.ToArray(),
                Pairs = input.Pairs, Soil = input.Soil, Ground = input.Ground, Flies = input.Flies, Hot = input.Hot,
                LowY = input.LowY, HighY = input.HighY, PoolY = input.PoolY, Distance = distanceFn, Blur = blurFn,
            };
            TerrainDef lastT = null, lastB = null;
            int lastTi = -1, lastBi = -1;
            for (int i = 0; i < n; i++)
            {
                TerrainDef t = top[i], b = bas[i];
                if (t != lastT)
                {
                    lastT = t;
                    lastTi = input.Index[t];
                }
                if (b != lastB)
                {
                    lastB = b;
                    lastBi = input.Index[b];
                }
                g.Top[i] = lastTi;
                g.Base[i] = lastBi;
                g.Found[i] = foundation[i] || g.Has(lastTi, Bridge);
            }
            double convert = clock.Elapsed.TotalMilliseconds;
            Output o = Make(g);
            o.ConvertMs = convert;
            o.W = w;
            o.H = h;
            o.Lift = lift;
            o.PlayMinZ = playMinZ;
            o.Looks = input.Looks.ToArray();
            return o;
        }

        internal static Output Make(Grid g)
        {
            var o = new Output { Sx = g.Sx, Sz = g.Sz, WithGround = g.Ground, WithFlies = g.Flies };
            var clock = Stopwatch.StartNew();
            if (g.Ground) Ground(g, o);
            o.GroundMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            Mist(g, o);
            o.MistMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            if (g.Flies) Flies(g, o);
            o.FlyMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            if (g.Hot && g.Distance != null && g.Blur != null) Hot(g, o);
            o.HotMs = clock.Elapsed.TotalMilliseconds;
            return o;
        }

        private static Part PartFor(Dictionary<long, Part> parts, List<Part> list, int x, int z, int key, int adding, bool colours)
        {
            long id = ((long)(z / Block) << 40) ^ ((long)(x / Block) << 20) ^ key;
            if (!parts.TryGetValue(id, out Part p) || p.Verts.Count + adding > MaxVerts)
            {
                p = new Part { Key = key, Per = adding, Colors = colours ? new List<Color32>() : null };
                parts[id] = p;
                list.Add(p);
            }
            return p;
        }

        private static readonly float[] FanX = { 0.5f, 0f, 0f, 0f, 0.5f, 1f, 1f, 1f, 0.5f };
        private static readonly float[] FanZ = { 0f, 0f, 0.5f, 1f, 1f, 1f, 0.5f, 0f, 0.5f };
        private static readonly int[][] Touch = { new[] { -1, 0 }, new[] { 0 }, new[] { 0, 1 } };

        private sealed class Shares
        {
            internal readonly int[] Look = new int[32];
            internal readonly float[] Val = new float[32];
            internal int Count;

            internal void Clear() => Count = 0;

            internal void Add(int look, float delta)
            {
                for (int j = 0; j < Count; j++)
                    if (Look[j] == look)
                    {
                        Val[j] += delta;
                        return;
                    }
                if (Count == Look.Length) return;
                Look[Count] = look;
                Val[Count] = delta;
                Count++;
            }

            internal float Get(int look)
            {
                for (int j = 0; j < Count; j++) if (Look[j] == look) return Val[j];
                return 0f;
            }
        }

        private static void Ground(Grid g, Output o)
        {
            int sx = g.Sx, sz = g.Sz, n = sx * sz;
            var ground = new int[n];
            var isW = new bool[n];
            bool any = false;
            for (int z = 0, i = 0; z < sz; z++)
                for (int x = 0; x < sx; x++, i++)
                {
                    int t = g.Top[i], b = g.Base[i];
                    bool covered = g.Has(t, Water) ? (g.Has(t, Temporary) || g.Has(t, Puddle)) && g.Has(t, Ours) : g.IceOver(t, b);
                    int gi = covered ? (g.Has(b, Puddle) ? UnderPuddle(g, x, z) : b) : t;
                    ground[i] = gi;
                    bool w = g.Has(gi, Water) && g.Has(gi, Ours) || g.Has(gi, WetSand) || g.Has(t, Water) && g.Has(t, Ours);
                    isW[i] = w;
                    any |= w;
                }
            if (!any) return;
            var ha = new int[n];
            var hb = new int[n];
            for (int i = 0; i < n; i++)
            {
                ha[i] = hb[i] = -1;
                int gi = ground[i];
                if (g.Has(gi, Water) || g.Found[i] || g.Polluted[i]) continue;
                if (g.Has(gi, Blended))
                {
                    int a = g.BlendA[gi] >= 0 ? g.Look[g.BlendA[gi]] : -1, b = g.BlendB[gi] >= 0 ? g.Look[g.BlendB[gi]] : -1;
                    if (a >= 0 && b >= 0)
                    {
                        ha[i] = a;
                        hb[i] = b;
                    }
                }
                else ha[i] = hb[i] = g.Look[gi];
            }
            var rowStart = new int[sz + 1];
            var edgeX = new List<int>();
            var edge = new bool[n];
            for (int z = 0; z < sz; z++)
            {
                rowStart[z] = edgeX.Count;
                for (int x = 0; x < sx; x++)
                {
                    int i = z * sx + x;
                    if (isW[i] && (x == 0 || !isW[i - 1] || x == sx - 1 || !isW[i + 1] || z == 0 || !isW[i - sx] || z == sz - 1 || !isW[i + sx]))
                    {
                        edgeX.Add(x);
                        edge[i] = true;
                    }
                }
            }
            rowStart[sz] = edgeX.Count;
            bool[] edgeNear = Spread(edge, sx, sz, 5, 5, 5);

            var parts = new Dictionary<long, Part>();
            var nearX = new int[11 * 11];
            var nearZ = new int[11 * 11];
            var fade = new float[9];
            var vs = new Shares[9];
            for (int k = 0; k < 9; k++) vs[k] = new Shares();
            var memo = new Memo(n);
            var looks = new List<int>(32);
            var lookMax = new List<float>(32);
            var order = new List<int>(32);
            var maxOf = new float[MaxLooks + 2];
            var stamp = new int[MaxLooks + 2];
            int cellStamp = 0;
            for (int z = 0; z < sz; z++)
                for (int x = 0; x < sx; x++)
                {
                    int i = z * sx + x;
                    if (!g.Outside[i]) continue;
                    bool lays = ha[i] < 0 && LaysUnder(g, x, z);
                    if (ha[i] < 0 && !lays) continue;
                    bool full = lays || isW[i];
                    if (!full && !edgeNear[i]) continue;
                    bool meet = lays;
                    for (int dz = -2; dz <= 2 && !meet; dz++)
                    {
                        int zz = z + dz;
                        if (zz < 0 || zz >= sz) continue;
                        for (int xx = Math.Max(0, x - 2), xEnd = Math.Min(sx - 1, x + 2); xx <= xEnd; xx++)
                        {
                            int j = zz * sx + xx;
                            if (ha[j] >= 0 && (ha[j] != ha[i] || hb[j] != hb[i]))
                            {
                                meet = true;
                                break;
                            }
                        }
                    }
                    if (!meet) continue;
                    int near = 0;
                    if (!full)
                    {
                        for (int zz = Math.Max(0, z - 5), zEnd = Math.Min(sz - 1, z + 5); zz <= zEnd; zz++)
                        {
                            int dz = zz - z, reach = 30 - dz * dz;
                            int lo = rowStart[zz], hi = rowStart[zz + 1];
                            while (lo < hi)
                            {
                                int mid = (lo + hi) >> 1;
                                if (edgeX[mid] < x - 5) lo = mid + 1;
                                else hi = mid;
                            }
                            for (int e = lo, end = rowStart[zz + 1]; e < end && edgeX[e] <= x + 5; e++)
                            {
                                int dx = edgeX[e] - x;
                                if (dx * dx > reach) continue;
                                nearX[near] = edgeX[e];
                                nearZ[near] = zz;
                                near++;
                            }
                        }
                        if (near == 0) continue;
                    }
                    if (full)
                    {
                        for (int k = 0; k < 9; k++) fade[k] = 1f;
                    }
                    else
                    {
                        float best = 1e8f;
                        for (int k = 0; k < 9; k++)
                        {
                            float px = x + FanX[k], pz = z + FanZ[k], d = 25f;
                            for (int e = 0; e < near; e++)
                            {
                                float ax = Math.Abs(px - nearX[e] - 0.5f) - 0.5f, az = Math.Abs(pz - nearZ[e] - 0.5f) - 0.5f;
                                float dd = (ax > 0f ? ax * ax : 0f) + (az > 0f ? az * az : 0f);
                                if (dd < d)
                                {
                                    d = dd;
                                    if (d == 0f) break;
                                }
                            }
                            fade[k] = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.5f, 3.8f, Mathf.Sqrt(d)));
                            if (d < best) best = d;
                        }
                        if (best >= 14.44f) continue;
                    }
                    for (int k = 0; k < 9; k++)
                    {
                        Shares list = vs[k];
                        list.Clear();
                        int count = 0;
                        foreach (int ox in Touch[(int)(FanX[k] * 2f)])
                            foreach (int oz in Touch[(int)(FanZ[k] * 2f)])
                            {
                                int cx = x + ox, cz = z + oz;
                                if (cx < 0 || cz < 0 || cx >= sx || cz >= sz) continue;
                                count++;
                                int at = memo.Of(g, ha, hb, cx, cz), len = memo.Len[cz * sx + cx];
                                for (int e = 0; e < len; e++) list.Add(memo.Looks[at + e], memo.Vals[at + e]);
                            }
                        int div = Math.Max(count, 1);
                        for (int e = 0; e < list.Count; e++) list.Val[e] /= div;
                    }
                    cellStamp++;
                    order.Clear();
                    for (int k = 0; k < 9; k++)
                    {
                        Shares list = vs[k];
                        for (int e = 0; e < list.Count; e++)
                        {
                            int look = list.Look[e];
                            if (stamp[look] != cellStamp)
                            {
                                stamp[look] = cellStamp;
                                maxOf[look] = 0f;
                                order.Add(look);
                            }
                            if (list.Val[e] > maxOf[look]) maxOf[look] = list.Val[e];
                        }
                    }
                    looks.Clear();
                    lookMax.Clear();
                    foreach (int look in order)
                        if (maxOf[look] > 0.02f)
                        {
                            looks.Add(look);
                            lookMax.Add(maxOf[look]);
                        }
                    if (looks.Count == 0) continue;
                    int main = looks[0];
                    float mainShare = vs[8].Get(main);
                    for (int j = 1; j < looks.Count; j++)
                    {
                        float s = vs[8].Get(looks[j]);
                        if (s > mainShare)
                        {
                            mainShare = s;
                            main = looks[j];
                        }
                    }
                    int mx = x + g.MinX, mz = z + g.MinZ;
                    for (int li = 0; li < looks.Count; li++)
                    {
                        int look = looks[li], rival = -1;
                        if (look != main)
                        {
                            float most = float.NegativeInfinity;
                            for (int j = 0; j < looks.Count; j++)
                                if (j != li && lookMax[j] > most)
                                {
                                    most = lookMax[j];
                                    rival = looks[j];
                                }
                        }
                        Part p = PartFor(parts, o.Ground, x, z, look * 2 + (look != main ? 1 : 0), 9, true);
                        for (int k = 0; k < 9; k++)
                        {
                            p.Verts.Add(new Vector3(mx + FanX[k], g.LowY, mz + FanZ[k]));
                            p.Colors.Add(rival < 0
                                ? new Color32(255, 0, 255, A(fade[k]))
                                : new Color32(A(vs[k].Get(look)), A(vs[k].Get(rival)), (byte)rival, A(fade[k])));
                        }
                        p.Cover(mx, mz, mx, mz);
                        o.UsedLooks.Add(look);
                        if (rival >= 0) o.UsedLooks.Add(rival);
                    }
                    o.GroundFans++;
                }
        }

        private static byte A(float v) => (byte)(v * 255f + 0.5f);

        private sealed class Memo
        {
            internal readonly int[] Start;
            internal readonly byte[] Len;
            internal readonly List<int> Looks = new List<int>();
            internal readonly List<float> Vals = new List<float>();
            private readonly Shares scratch = new Shares();

            internal Memo(int n)
            {
                Start = new int[n];
                Len = new byte[n];
            }

            internal int Of(Grid g, int[] ha, int[] hb, int x, int z)
            {
                int i = z * g.Sx + x;
                if (Start[i] > 0) return Start[i] - 1;
                Shares into = scratch;
                into.Clear();
                float num = 0f;
                foreach (IntVec3 off in GenAdj.AdjacentCellsAndInside)
                {
                    int cx = x + off.x, cz = z + off.z;
                    if (cx < 0 || cz < 0 || cx >= g.Sx || cz >= g.Sz) continue;
                    int j = cz * g.Sx + cx;
                    if (ha[j] < 0) continue;
                    into.Add(ha[j], 0.5f);
                    into.Add(hb[j], 0.5f);
                    num++;
                }
                int start = Looks.Count;
                for (int e = 0; e < into.Count; e++)
                {
                    Looks.Add(into.Look[e]);
                    Vals.Add(num > 0f ? into.Val[e] / num : into.Val[e]);
                }
                Start[i] = start + 1;
                Len[i] = (byte)into.Count;
                return start;
            }
        }

        private static bool LaysUnder(Grid g, int x, int z)
        {
            int i = z * g.Sx + x, t = g.Top[i], b = g.Base[i];
            if (g.IceOver(t, b)) t = b;
            if (!g.Has(t, Water) || g.Has(t, Temporary) || !g.Has(t, Ours)) return false;
            foreach (IntVec3 off in GenAdj.AdjacentCells)
            {
                int cx = x + off.x, cz = z + off.z;
                if (cx < 0 || cz < 0 || cx >= g.Sx || cz >= g.Sz) continue;
                int j = cz * g.Sx + cx;
                if (g.Found[j] || g.Polluted[j]) continue;
                int nt = g.Top[j], nb = g.Base[j];
                if (g.Has(nt, Water) && g.Has(nt, Temporary) || g.IceOver(nt, nb)) nt = nb;
                if (g.Has(nt, SoftParts)) return true;
            }
            return false;
        }

        private static int UnderPuddle(Grid g, int x, int z)
        {
            foreach (IntVec3 off in GenAdj.AdjacentCellsAround)
            {
                int cx = x + off.x, cz = z + off.z;
                if (cx < 0 || cz < 0 || cx >= g.Sx || cz >= g.Sz) continue;
                int b = g.Base[cz * g.Sx + cx];
                if (g.Has(b, Natural) && !g.Has(b, Water)) return b;
            }
            return g.Soil;
        }

        private static int Runs(Grid g, bool[] want, List<Part> into, float y)
        {
            int sx = g.Sx, sz = g.Sz, cells = 0;
            var parts = new Dictionary<long, Part>();
            for (int z = 0; z < sz; z++)
                for (int bx = 0; bx < sx; bx += Block)
                {
                    int xEnd = Math.Min(bx + Block, sx), run = -1;
                    for (int x = bx; x <= xEnd; x++)
                    {
                        if (x < xEnd && want[z * sx + x])
                        {
                            if (run < 0) run = x;
                            cells++;
                            continue;
                        }
                        if (run < 0) continue;
                        Part p = PartFor(parts, into, run, z, 0, 4, false);
                        float x0 = run + g.MinX, x1 = x + g.MinX, z0 = z + g.MinZ + g.Lift;
                        p.Verts.Add(new Vector3(x0, y, z0));
                        p.Verts.Add(new Vector3(x0, y, z0 + 1));
                        p.Verts.Add(new Vector3(x1, y, z0 + 1));
                        p.Verts.Add(new Vector3(x1, y, z0));
                        p.Cover(run + g.MinX, z + g.MinZ, x - 1 + g.MinX, z + g.MinZ);
                        run = -1;
                    }
                }
            return cells;
        }

        internal static bool[] Spread(bool[] marked, int sx, int sz, int rx, int below, int above)
        {
            var across = new bool[marked.Length];
            const int Far = 1 << 28;
            for (int z = 0; z < sz; z++)
            {
                int row = z * sx;
                int next = Far;
                for (int x = sx - 1; x >= 0; x--)
                {
                    if (marked[row + x]) next = x;
                    across[row + x] = next - x <= rx;
                }
                int last = -Far;
                for (int x = 0; x < sx; x++)
                {
                    if (marked[row + x]) last = x;
                    across[row + x] |= x - last <= rx;
                }
            }
            var result = new bool[marked.Length];
            for (int x = 0; x < sx; x++)
            {
                int next = Far, last = -Far;
                for (int z = sz - 1; z >= 0; z--)
                {
                    if (across[z * sx + x]) next = z;
                    result[z * sx + x] = next - z <= below;
                }
                for (int z = 0; z < sz; z++)
                {
                    if (across[z * sx + x]) last = z;
                    result[z * sx + x] |= z - last <= above;
                }
            }
            return result;
        }

        private static void Mist(Grid g, Output o)
        {
            if (g.Marsh == null) return;
            int n = g.Sx * g.Sz;
            var marsh = new bool[n];
            bool any = false;
            for (int i = 0; i < n; i++) any |= marsh[i] = g.Marsh[i] > 16;
            if (!any) return;
            bool[] want = Spread(marsh, g.Sx, g.Sz, 4, 4, 4);
            for (int i = 0; i < n; i++) want[i] &= g.Outside[i];
            o.MistCells = Runs(g, want, o.Mist, g.HighY);
        }

        private static void Flies(Grid g, Output o)
        {
            int sx = g.Sx, sz = g.Sz;
            var parts = new Dictionary<long, Part>();
            for (int z = 0; z < sz; z++)
                for (int x = 0; x < sx; x++)
                {
                    int i = z * sx + x;
                    if (!g.Outside[i]) continue;
                    int mx = x + g.MinX, mz = z + g.MinZ;
                    uint h = (uint)Gen.HashCombineInt(new IntVec3(mx, 0, mz).GetHashCode(), 7331);
                    if ((h & 0x3FF) > 62 || g.Roofed != null && g.Roofed[i] || g.Fogged != null && g.Fogged[i]) continue;
                    int t = g.Laid(i);
                    bool fresh = g.Has(t, Fresh);
                    for (int dx = -2; dx <= 2 && !fresh && !g.Has(t, Water); dx++)
                        for (int dz = -2; dz <= 2 && !fresh; dz++)
                        {
                            int cx = x + dx, cz = z + dz;
                            if (cx < 0 || cz < 0 || cx >= sx || cz >= sz) continue;
                            fresh = g.Has(g.Laid(cz * sx + cx), Fresh);
                        }
                    if (!fresh) continue;
                    float fx = mx + ((h >> 10) & 0xFF) / 255f, fz = mz + ((h >> 18) & 0xFF) / 255f;
                    int seed = Gen.HashCombineInt((int)h, 17);
                    byte s1 = (byte)seed, s2 = (byte)(seed >> 8);
                    Part p = PartFor(parts, o.Flies, x, z, 0, 4, true);
                    for (int k = 0; k < 4; k++)
                    {
                        int a = k >> 1, b = ((k + 1) >> 1) & 1;
                        p.Verts.Add(new Vector3(fx + (a - 0.5f) * 6.4f, g.HighY, fz + (b - 0.5f) * 6.4f));
                        p.Colors.Add(new Color32((byte)(a * 255), (byte)(b * 255), s1, s2));
                    }
                    p.Cover(mx - 4, mz - 4, mx + 4, mz + 4);
                    o.FlyQuads++;
                }
        }

        private static void Hot(Grid g, Output o)
        {
            int sx = g.Sx, sz = g.Sz, n = sx * sz;
            var spring = new bool[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                int t = g.Laid(i);
                any |= spring[i] = g.Has(t, HotSpring) && g.Has(t, Ours);
            }
            if (!any) return;
            bool[] pool = Spread(spring, sx, sz, 5, 5, 5), steam = Spread(spring, sx, sz, 6, 6, 7);
            bool anyOut = false;
            for (int i = 0; i < n; i++)
            {
                pool[i] &= g.Outside[i] && !g.Foundation[i] && !g.Has(g.Top[i], PoolBlock);
                steam[i] &= g.Outside[i];
                anyOut |= pool[i] || steam[i];
            }
            if (!anyOut) return;
            var inside = new float[n];
            var outside = new float[n];
            for (int i = 0; i < n; i++)
            {
                inside[i] = spring[i] ? 10000f : 0f;
                outside[i] = spring[i] ? 0f : 10000f;
            }
            g.Distance(inside, sx, sz);
            g.Distance(outside, sx, sz);
            for (int i = 0; i < n; i++) inside[i] = inside[i] > 0f ? inside[i] - 0.5f : 0.5f - outside[i];
            var tmp = new float[n];
            for (int k = 0; k < 2; k++) g.Blur(inside, sx, sz, 1, tmp);
            var hot = new Color32[n];
            for (int i = 0; i < n; i++)
            {
                int t = g.Top[i];
                hot[i] = new Color32(B(0.5f + inside[i] / 16f), (byte)(g.Has(t, Natural) && !g.Has(t, Water) && !g.Foundation[i] ? 255 : 0),
                    (byte)(g.Has(t, SpringFlood) ? 255 : 0), 255);
            }
            o.Hot = RealisticWaterBank.Turn(hot, sx, sz, RealisticWaterBank.TurnOf(g.MinX, sx), RealisticWaterBank.TurnOf(g.MinZ, sz));
            o.PoolCells = Runs(g, pool, o.Pool, g.PoolY);
            o.SteamCells = Runs(g, steam, o.Steam, g.HighY);
        }

        private static byte B(float v) => (byte)(Mathf.Clamp01(v) * 255f + 0.5f);

        internal sealed class Sheets
        {
            internal sealed class Piece
            {
                internal CellRect Rect;
                internal Mesh Mesh;
                internal Material Material;
            }

            internal readonly List<Piece> Ground = new List<Piece>(), Mist = new List<Piece>(), Flies = new List<Piece>(), Pool = new List<Piece>(), Steam = new List<Piece>();
            internal Material MistMat, FlyMat, PoolMat, SteamMat;
            internal Texture2D Hot;
            internal RealisticWaterRiver.Rivers Bound;
            internal bool BoundOnce, MistReady, PoolReady;
            internal bool WithGround, WithFlies, Asked;
            internal float MistLevel = -1f, FlyLevel = -1f;
            internal int Sx, Sz, W, H, GroundFans, MistCells, FlyQuads, PoolCells, SteamCells, HotTexels, Looks;
            internal int Lift, PlayMinZ;
            internal Vector4 Band = new Vector4(float.NaN, 0f, 0f, 0f);
            internal double ReadMs, WorkerMs, GroundMs, MistMs, FlyMs, HotMs, MakeMs, MakeLongestMs, UploadMs;
            internal int ReadSteps, MakeSteps, MakeLongestGc, MatNew;
            internal double ReadLongestMs, OwnReadLongestMs, MatMs, MatLongestMs;
#if EH_DEV
            internal int DrawsGround, DrawsMist, DrawsFlies, DrawsPool, DrawsSteam;
#endif

            internal void Destroy()
            {
                foreach (List<Piece> list in new[] { Ground, Mist, Flies, Pool, Steam })
                {
                    foreach (Piece p in list) if (p.Mesh != null) UnityEngine.Object.Destroy(p.Mesh);
                    list.Clear();
                }
                foreach (Material m in new[] { MistMat, FlyMat, PoolMat, SteamMat }) if (m != null) UnityEngine.Object.Destroy(m);
                MistMat = FlyMat = PoolMat = SteamMat = null;
                if (Hot != null) UnityEngine.Object.Destroy(Hot);
                Hot = null;
            }
        }

        internal static readonly StepResult<Sheets> Results = new StepResult<Sheets>(s => s.Destroy());

        internal static IEnumerable<bool> Make(Map map, Output o, Input read, double workerMs, int readSteps, double readLongestMs, Sheets[] made)
        {
            made[0] = null;
            var sheets = new Sheets { Sx = o.Sx, Sz = o.Sz, W = o.W, H = o.H, Lift = o.Lift, PlayMinZ = o.PlayMinZ, GroundFans = o.GroundFans, MistCells = o.MistCells, FlyQuads = o.FlyQuads,
                PoolCells = o.PoolCells, SteamCells = o.SteamCells, ReadMs = read?.ReadMs ?? 0, OwnReadLongestMs = read?.ReadLongestMs ?? 0,
                ReadSteps = readSteps, ReadLongestMs = readLongestMs, WorkerMs = workerMs, GroundMs = o.GroundMs, MistMs = o.MistMs,
                FlyMs = o.FlyMs, HotMs = o.HotMs, WithGround = o.WithGround, WithFlies = o.WithFlies };
            bool handed = false;
            try
            {
                using (IEnumerator<bool> steps = Making(o, sheets).GetEnumerator())
                {
                    var clock = new Stopwatch();
                    while (true)
                    {
                        int gcBefore = GC.CollectionCount(0);
                        clock.Restart();
                        bool more;
                        try
                        {
                            more = steps.MoveNext();
                        }
                        catch (Exception ex)
                        {
                            Fail("making its sheets outside for map " + map.uniqueID, ex);
                            yield break;
                        }
                        double ms = clock.Elapsed.TotalMilliseconds;
                        sheets.MakeMs += ms;
                        sheets.MakeSteps++;
                        if (ms > sheets.MakeLongestMs)
                        {
                            sheets.MakeLongestMs = ms;
                            sheets.MakeLongestGc = GC.CollectionCount(0) - gcBefore;
                        }
                        if (!more) break;
                        yield return false;
                    }
                }
                handed = true;
                made[0] = sheets;
            }
            finally
            {
                if (!handed) sheets.Destroy();
            }
            Report(map, sheets);
        }

        private static IEnumerable<bool> Making(Output o, Sheets s)
        {
            var since = Stopwatch.StartNew();
            bool Due() => since.Elapsed.TotalMilliseconds >= StepMs;
            bool Begun() => since.Elapsed.TotalMilliseconds >= NewMaterialMs;
            double Made(long t0)
            {
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                s.MatMs += ms;
                s.MatLongestMs = Math.Max(s.MatLongestMs, ms);
                if (ms > NewMaterialMs) s.MatNew++;
                return ms;
            }
            if (o.Ground.Count > 0)
            {
                var whole = new Material[o.Looks.Length];
                var over = new Material[o.Looks.Length];
                var ids = new byte[o.Looks.Length];
                var used = new List<int>(o.UsedLooks);
                used.Sort();
                foreach (int look in used)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    long t0 = Stopwatch.GetTimestamp();
                    whole[look] = groundMatFn(o.Looks[look], false, out int id);
                    over[look] = groundMatFn(o.Looks[look], true, out _);
                    ids[look] = (byte)id;
                    if (Made(t0) > NewMaterialMs)
                    {
                        yield return false;
                        since.Restart();
                    }
                }
                s.Looks = used.Count;
                foreach (Part p in o.Ground)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    List<Color32> colours = p.Colors;
                    for (int v = 0; v < colours.Count; v++)
                    {
                        Color32 c = colours[v];
                        if (c.b == 255) continue;
                        c.b = ids[c.b];
                        colours[v] = c;
                    }
                    Material m = (p.Key & 1) == 0 ? whole[p.Key >> 1] : over[p.Key >> 1];
                    if (m != null) s.Ground.Add(new Sheets.Piece { Rect = p.Rect, Mesh = MeshOf("EndlessHorizon_RW_Ground", p), Material = m });
                }
            }
            var size = new Vector4(o.W, o.H, 1f / o.Sx, 1f / o.Sz);
            if (o.Mist.Count > 0)
            {
                if (Begun())
                {
                    yield return false;
                    since.Restart();
                }
                long t0 = Stopwatch.GetTimestamp();
                Material template = (Material)mistMatField.GetValue(null);
                s.MistMat = new Material(template) { name = "EndlessHorizon_RW_MarshMist", renderQueue = template.renderQueue };
                s.MistMat.SetVector(sizeId, size);
                Made(t0);
                yield return false;
                since.Restart();
                foreach (Part p in o.Mist)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    s.Mist.Add(new Sheets.Piece { Rect = p.Rect, Mesh = MeshOf("EndlessHorizon_RW_MarshMist", p), Material = s.MistMat });
                }
            }
            if (o.Flies.Count > 0)
            {
                if (Begun())
                {
                    yield return false;
                    since.Restart();
                }
                long t0 = Stopwatch.GetTimestamp();
                Material template = (Material)flyMatField.GetValue(null);
                s.FlyMat = new Material(template) { name = "EndlessHorizon_RW_Fireflies", renderQueue = template.renderQueue };
                Made(t0);
                yield return false;
                since.Restart();
                foreach (Part p in o.Flies)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    s.Flies.Add(new Sheets.Piece { Rect = p.Rect, Mesh = MeshOf("EndlessHorizon_RW_Fireflies", p), Material = s.FlyMat });
                }
            }
            if (o.Hot != null && (o.Pool.Count > 0 || o.Steam.Count > 0))
            {
                if (Begun()) yield return false;
                var upload = Stopwatch.StartNew();
                s.Hot = new Texture2D(o.Sx, o.Sz, TextureFormat.RGBA32, false, true)
                {
                    name = "EndlessHorizon_RW_Hot",
                    hideFlags = HideFlags.DontSave,
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear,
                };
                s.Hot.SetPixels32(o.Hot);
                s.Hot.Apply(false, true);
                s.UploadMs = upload.Elapsed.TotalMilliseconds;
                s.HotTexels = o.Sx * o.Sz;
                yield return false;
                long t0 = Stopwatch.GetTimestamp();
                Material poolTemplate = (Material)poolMatField.GetValue(null);
                s.PoolMat = new Material(poolTemplate) { name = "EndlessHorizon_RW_HotSpring", renderQueue = poolTemplate.renderQueue };
                s.PoolMat.SetTexture(hotId, s.Hot);
                s.PoolMat.SetVector(sizeId, size);
                Made(t0);
                yield return false;
                t0 = Stopwatch.GetTimestamp();
                Material steamTemplate = (Material)steamMatField.GetValue(null);
                s.SteamMat = new Material(steamTemplate) { name = "EndlessHorizon_RW_Steam", renderQueue = steamTemplate.renderQueue };
                s.SteamMat.SetTexture(hotId, s.Hot);
                s.SteamMat.SetVector(sizeId, size);
                Made(t0);
                yield return false;
                since.Restart();
                foreach (Part p in o.Pool)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    s.Pool.Add(new Sheets.Piece { Rect = p.Rect, Mesh = MeshOf("EndlessHorizon_RW_HotSpring", p), Material = s.PoolMat });
                }
                foreach (Part p in o.Steam)
                {
                    if (Due())
                    {
                        yield return false;
                        since.Restart();
                    }
                    s.Steam.Add(new Sheets.Piece { Rect = p.Rect, Mesh = MeshOf("EndlessHorizon_RW_Steam", p), Material = s.SteamMat });
                }
            }
        }

        private static Mesh MeshOf(string name, Part p)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(p.Verts);
            if (p.Colors != null) mesh.SetColors(p.Colors);
            (int[] indices, int count) = IndicesOf(p);
            mesh.SetTriangles(indices, 0, count, 0, true, 0);
            return mesh;
        }

        internal static void Shown(Map map) => Results.Shown(map);

        internal static void Disposed(Map map) => Results.Disposed(map);

        internal static bool Showing(Map map) => On && Results.Current(map) != null;

        internal static void Draw(Map map, CellRect view, MapComponent comp)
        {
            if (!On) return;
            Sheets s = Results.Current(map);
            if (s == null) return;
            try
            {
                if ((Time.frameCount & 127) == 0 && !s.Asked && (shoreShapingFn() != s.WithGround || firefliesFn() != s.WithFlies))
                {
                    s.Asked = true;
                    HorizonInfo.RequestRefresh(map, Owner, HorizonSpace.Bounds(map));
                }
                CellRect seen = view.ExpandedBy(2);
                IntVec3 shift = HorizonView.DrawingShift;
                Matrix4x4 at = Matrix4x4.Translate(new Vector3(shift.x, 0f, shift.z));
                Matrix4x4 lifted = at;
                if (s.Lift > 0)
                {
                    lifted = Matrix4x4.Translate(new Vector3(shift.x, 0f, shift.z - s.Lift));
                    Vector4 band = Compat_RealisticWater.LiftedBand(comp, s.PlayMinZ + shift.z);
                    if (band != s.Band)
                    {
                        foreach (Material m in new[] { s.MistMat, s.PoolMat, s.SteamMat }) if (m != null) m.SetVector(bandId, band);
                        s.Band = band;
                    }
                }
#if EH_DEV
                s.DrawsGround = s.DrawsMist = s.DrawsFlies = s.DrawsPool = s.DrawsSteam = 0;
                if (!HiddenGround) s.DrawsGround = Pieces(s.Ground, seen, at);
#else
                Pieces(s.Ground, seen, at);
#endif
                if (s.MistMat != null || s.PoolMat != null)
                {
                    RealisticWaterRiver.Rivers rivers = RealisticWaterRiver.Results.Current(map);
                    if (!s.BoundOnce || s.Bound != rivers) Bind(s, rivers);
                }
                if (s.Mist.Count > 0 && s.MistReady)
                {
                    float level = mistLevelFn(comp);
#if EH_DEV
                    if (ForceLevels) level = 1f;
                    if (HiddenMist) level = 0f;
#endif
                    if (level > 0.005f)
                    {
                        if (level != s.MistLevel)
                        {
                            s.MistLevel = level;
                            s.MistMat.color = new Color(1f, 1f, 1f, level);
                        }
#if EH_DEV
                        s.DrawsMist =
#endif
                        Pieces(s.Mist, seen, lifted);
                    }
                }
                if (s.Flies.Count > 0)
                {
                    float level = flyLevelFn(comp);
#if EH_DEV
                    if (ForceLevels) level = 1f;
                    if (HiddenFlies) level = 0f;
#endif
                    if (level > 0.005f)
                    {
                        if (level != s.FlyLevel)
                        {
                            s.FlyLevel = level;
                            s.FlyMat.color = new Color(1f, 1f, 1f, level);
                        }
#if EH_DEV
                        s.DrawsFlies =
#endif
                        Pieces(s.Flies, seen, at);
                    }
                }
#if EH_DEV
                if (!HiddenHot)
#endif
                {
                    if (s.PoolReady)
                    {
#if EH_DEV
                        s.DrawsPool =
#endif
                        Pieces(s.Pool, seen, lifted);
                    }
#if EH_DEV
                    s.DrawsSteam =
#endif
                    Pieces(s.Steam, seen, lifted);
                }
            }
            catch (Exception ex)
            {
                Fail("drawing its sheets outside", ex);
            }
        }

        private static int Pieces(List<Sheets.Piece> pieces, CellRect seen, Matrix4x4 at)
        {
            int drawn = 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                Sheets.Piece p = pieces[i];
                if (!p.Rect.Overlaps(seen)) continue;
                Graphics.DrawMesh(p.Mesh, at, p.Material, 0);
                drawn++;
            }
            return drawn;
        }

        private static void Bind(Sheets s, RealisticWaterRiver.Rivers rivers)
        {
            s.BoundOnce = true;
            s.Bound = rivers;
            s.MistReady = s.PoolReady = false;
            if (rivers == null || rivers.Sx != s.Sx || rivers.Sz != s.Sz || rivers.W != s.W || rivers.H != s.H) return;
            Texture2D field = rivers.Textures[0], tint = rivers.Textures[4], tox = rivers.Textures[6];
            if (field == null || tox == null) return;
            if (s.MistMat != null)
            {
                s.MistMat.SetTexture(toxId, tox);
                s.MistMat.SetTexture(fieldId, field);
                s.MistReady = true;
            }
            if (s.PoolMat != null)
            {
                s.PoolMat.SetTexture(fieldId, field);
                s.PoolMat.SetTexture(toxId, tox);
                s.PoolMat.SetTexture(tintId, tint != null ? (Texture)tint : Texture2D.whiteTexture);
                s.PoolReady = true;
            }
        }

        private static void Report(Map map, Sheets s)
        {
            string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
            HorizonInfo.Report(Owner, "sheets outside, map " + map.uniqueID,
                $"ground blends {s.GroundFans} cells ({s.Ground.Count} pieces, {s.Looks} grounds), marsh mist {s.MistCells} cells, "
                + $"fireflies {s.FlyQuads}, hot spring pool {s.PoolCells} / steam {s.SteamCells} cells; read {N(s.ReadMs)} ms (inside the bank's read of "
                + $"{s.ReadSteps} steps, longest {N(s.ReadLongestMs)}), worker {N(s.WorkerMs)} ms, meshes and materials {N(s.MakeMs)} ms in {s.MakeSteps} steps "
                + $"(longest {N(s.MakeLongestMs)}; {s.MatNew} new materials, longest {N(s.MatLongestMs)}), upload {N(s.UploadMs)} ms ({s.HotTexels} texels)");
#if EH_DEV
            Log.Message($"{IntegrationLog.Prefix}EH_RWSHEETS made map={map.uniqueID} groundFans={s.GroundFans} groundPieces={s.Ground.Count} "
                + $"looks={s.Looks} mistCells={s.MistCells} mistPieces={s.Mist.Count} flies={s.FlyQuads} flyPieces={s.Flies.Count} "
                + $"poolCells={s.PoolCells} steamCells={s.SteamCells} hotTexels={s.HotTexels} readMs={N(s.ReadMs)} workerMs={N(s.WorkerMs)} "
                + $"groundMs={N(s.GroundMs)} mistMs={N(s.MistMs)} flyMs={N(s.FlyMs)} hotMs={N(s.HotMs)} makeMs={N(s.MakeMs)} "
                + $"makeLongestMs={N(s.MakeLongestMs)} uploadMs={N(s.UploadMs)} readSteps={s.ReadSteps} readLongestMs={N(s.ReadLongestMs)} "
                + $"ownReadLongestMs={N(s.OwnReadLongestMs)} makeSteps={s.MakeSteps} makeLongestGc={s.MakeLongestGc} matNew={s.MatNew} "
                + $"matMs={N(s.MatMs)} matLongestMs={N(s.MatLongestMs)}");
#endif
        }

        internal static void Fail(string step, Exception error)
        {
            if (broken) return;
            broken = true;
            Detail = "off: failed (" + step + ")";
            Log.Error(IntegrationLog.Prefix + "Realistic Water: " + step + " failed; its sheets (ground blends, marsh mist, fireflies, hot springs) stay off outside the map for this session. " + error);
            HorizonInfo.Report(Owner, "sheets outside", Detail);
        }

#if EH_DEV
        internal static bool HiddenGround, HiddenMist, HiddenFlies, HiddenHot, ForceLevels;

        internal static string Summary(Map map)
        {
            string N(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            string head = $"on={on} broken={broken} detail=\"{Detail}\"";
            Sheets s = map == null ? null : Results.Current(map);
            if (s == null) return head + " sheets=none";
            MapComponent comp = Compat_RealisticWater.CompOf(map);
            float mist = comp != null ? mistLevelFn(comp) : -1f, flies = comp != null ? flyLevelFn(comp) : -1f;
            CellRect view = HorizonView.ViewOf(map);
            int InView(List<Sheets.Piece> list)
            {
                int k = 0;
                foreach (Sheets.Piece p in list) if (p.Rect.Overlaps(view)) k++;
                return k;
            }
            int Verts(List<Sheets.Piece> list)
            {
                int k = 0;
                foreach (Sheets.Piece p in list) k += p.Mesh != null ? p.Mesh.vertexCount : 0;
                return k;
            }
            return head + $" ring={s.Sx}x{s.Sz} readMs={N(s.ReadMs)} readSteps={s.ReadSteps} readLongestMs={N(s.ReadLongestMs)} ownReadLongestMs={N(s.OwnReadLongestMs)}"
                + $" workerMs={N(s.WorkerMs)} makeMs={N(s.MakeMs)} makeSteps={s.MakeSteps} makeLongestMs={N(s.MakeLongestMs)} makeLongestGc={s.MakeLongestGc}"
                + $" matNew={s.MatNew} matLongestMs={N(s.MatLongestMs)} uploadMs={N(s.UploadMs)}"
                + $" | ground on={!HiddenGround} fans={s.GroundFans} looks={s.Looks} pieces={s.Ground.Count} verts={Verts(s.Ground)} inView={InView(s.Ground)} draws={s.DrawsGround} texels=0 buildMs={N(s.GroundMs)}"
                + $" | mist on={!HiddenMist} cells={s.MistCells} pieces={s.Mist.Count} inView={InView(s.Mist)} draws={s.DrawsMist} level={N(mist)} ringData={s.MistReady} texels=0(RW-02's) buildMs={N(s.MistMs)}"
                + $" | fireflies on={!HiddenFlies} quads={s.FlyQuads} pieces={s.Flies.Count} inView={InView(s.Flies)} draws={s.DrawsFlies} level={N(flies)} texels=0 buildMs={N(s.FlyMs)}"
                + $" | hot on={!HiddenHot} poolCells={s.PoolCells} steamCells={s.SteamCells} pieces={s.Pool.Count}+{s.Steam.Count} draws={s.DrawsPool}+{s.DrawsSteam} ringData={s.PoolReady} texels={s.HotTexels} buildMs={N(s.HotMs)} uploadMs={N(s.UploadMs)}"
                + $" force={ForceLevels}";
        }
#endif
    }
}
