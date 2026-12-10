using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Noise;

namespace EndlessHorizon
{
    internal sealed class StackedLevels
    {
        internal const byte Outside = 0, Ledge = 1, Wall = 2, Plateau = 3, Capped = 4, WallTop = 5;
        internal const byte KindMask = 7, FogBit = 8;
        private const int FogDepth = 3, FogGroup = 24, RockScan = 16, RockBlock = 4, RowsPerStep = 16;

        internal readonly int Count;
        internal readonly int Slot;
        internal readonly CellRect Surface;
        internal readonly bool Natural;
        internal readonly float Cutoff, Scale, SoilFraction;
        internal readonly int TerraceMax;
        private readonly int seed;
        private readonly BiomeDef biome;
        private readonly List<ThingDef> palette;
        private readonly TerrainDef gravel, arable, mountainTop, openAir, roofSurface, wallTop;

        private StackedLevels(GenerationStacked stacked, int seed, BiomeDef biome, List<ThingDef> rocks,
            bool natural, float cutoff, float scale, int terraceMax, float soilFraction)
        {
            Count = stacked.LevelsAbove;
            Slot = stacked.Slot;
            Surface = stacked.Surface;
            this.seed = seed;
            this.biome = biome;
            palette = rocks;
            Natural = natural;
            Cutoff = Mathf.Clamp(cutoff, 0.45f, 0.75f);
            Scale = Mathf.Clamp(scale, 0.012f, 0.048f);
            TerraceMax = Mathf.Clamp(terraceMax, 1, 6);
            SoilFraction = Mathf.Clamp(soilFraction, 0f, 0.5f);
            gravel = biome?.gravelTerrain ?? TerrainDefOf.Gravel;
            arable = Arable(biome);
            mountainTop = AasbTerrain("AB_MountainTop");
            openAir = AasbTerrain("AB_OpenAir");
            roofSurface = AasbTerrain("AB_RoofSurface");
            wallTop = AasbTerrain("AB_WallTop");
        }

        private static TerrainDef AasbTerrain(string defName) => DefDatabase<TerrainDef>.GetNamedSilentFail(defName);

        internal static StackedLevels ForTest(GenerationStacked stacked, int seed, List<ThingDef> rocks, bool natural = true,
            float cutoff = 0.62f, float scale = 0.024f, int terraceMax = 4, float soilFraction = 0.15f) =>
            new StackedLevels(stacked, seed, null, rocks, natural, cutoff, scale, terraceMax, soilFraction);

        internal static StackedLevels For(Map map, HorizonDomain domain)
        {
            if (map == null || domain == null || domain.Rectangle) return null;
            GenerationStacked stacked = GenerationStacked.For(map, domain.W, domain.H, new List<string>());
            if (stacked == null || stacked.LevelsAbove <= 0) return null;
            CellRect s = stacked.Surface;
            if (!domain.Inside(s.minX, s.minZ) || !domain.Inside(s.maxX, s.maxZ) || !domain.Inside(s.minX, s.maxZ)
                || domain.Inside(s.minX, s.minZ - 1) || domain.Inside(s.maxX, s.maxZ + 1)) return null;
            bool natural = true;
            float cutoff = 0.62f, scale = 0.024f, soil = 0.15f;
            int terraces = 4;
            try
            {
                object settings = AccessTools.PropertyGetter(AccessTools.TypeByName("AsAboveSoBelow.ABMod"), "Settings")?.Invoke(null, null);
                if (settings != null)
                {
                    Type t = settings.GetType();
                    if (AccessTools.Field(t, "naturalPeaks")?.GetValue(settings) is bool n) natural = n;
                    if (AccessTools.Field(t, "peakMeadowCutoff")?.GetValue(settings) is float c) cutoff = c;
                    if (AccessTools.Field(t, "peakMeadowScale")?.GetValue(settings) is float f) scale = f;
                    if (AccessTools.Field(t, "peakTerraceMax")?.GetValue(settings) is int m) terraces = m;
                    if (AccessTools.Field(t, "peakSoilFraction")?.GetValue(settings) is float p) soil = p;
                }
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(HorizonLog.Prefix + "Reading As above, So below II's peak settings failed; its defaults are used. " + ex, 0x45484C56);
            }
            return new StackedLevels(stacked, Gen.HashCombineInt(map.Tile.tileId, 0x4C56), map.Biome, Rocks(map), natural, cutoff, scale, terraces, soil);
        }

        private static List<ThingDef> Rocks(Map map)
        {
            var rocks = new List<ThingDef>();
            BiomeDef biome = map.Biome;
            if (biome?.forceRockTypes != null && biome.forceRockTypes.Count > 0) rocks.AddRange(biome.forceRockTypes);
            else rocks.AddRange(Find.World.NaturalRockTypesIn(map.Tile));
            if (biome?.extraRockTypes != null)
                foreach (ThingDef extra in biome.extraRockTypes)
                    if (extra != null && extra.IsNonResourceNaturalRock && !rocks.Contains(extra)) rocks.Add(extra);
            if (rocks.Count == 0) rocks.Add(ThingDefOf.Sandstone);
            return rocks;
        }

        internal CellRect Box(int ring) => new CellRect(Surface.minX - ring, Surface.minZ - ring, Surface.Width + 2 * ring, Surface.Height + 2 * ring);

        internal int Shift(int level) => level * Slot;

        internal CellRect Band(int level) => Surface.MovedBy(new IntVec2(0, Shift(level)));

        internal bool[] BandSolid(Map map, int level)
        {
            CellRect band = Band(level);
            int w = band.Width, h = band.Height;
            var candidate = new bool[w * h];
            var solid = new bool[w * h];
            var queue = new Queue<int>();
            for (int z = 0; z < h; z++)
                for (int x = 0; x < w; x++)
                {
                    var below = new IntVec3(band.minX + x, 0, band.minZ + z - Slot);
                    RoofDef roof = map.roofGrid.RoofAt(below);
                    int i = z * w + x;
                    bool seed = roof != null && roof.isNatural && roof.isThickRoof;
                    candidate[i] = seed || below.GetEdifice(map)?.def.mineable == true;
                    if (!seed) continue;
                    solid[i] = true;
                    queue.Enqueue(i);
                }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                Around(i % w, i / w, w, h, out int x0, out int x1, out int z0, out int z1);
                for (int row = z0; row <= z1; row++)
                    for (int j = row * w + x0, last = row * w + x1; j <= last; j++)
                    {
                        if (solid[j] || !candidate[j]) continue;
                        solid[j] = true;
                        queue.Enqueue(j);
                    }
            }
            return solid;
        }

        internal byte KindOf(Map map, IntVec3 c, bool solid)
        {
            Building b = c.GetEdifice(map);
            if (b != null && b.def.mineable) return Wall;
            TerrainDef t = map.terrainGrid.BaseTerrainAt(c);
            if (t == null || t == openAir || t == roofSurface) return Outside;
            if (t == wallTop) return WallTop;
            if (t != mountainTop) return Plateau;
            return solid ? Ledge : Capped;
        }

        internal bool SeeThrough(Map map, IntVec3 c)
        {
            if (c.GetEdifice(map) != null) return false;
            TerrainDef t = map.terrainGrid.BaseTerrainAt(c);
            return t == null || t == openAir;
        }

        internal static byte OpenOver(RoofDef roof, Building edifice)
        {
            if (roof != null) return roof.isNatural ? Capped : Outside;
            ThingDef def = edifice?.def;
            return def != null && (def.passability == Traversability.Impassable || def.holdsRoof) ? WallTop : Outside;
        }

        internal static int ShownLevel(LevelCells[] levels, int level, int x, int z)
        {
            for (int j = level; j >= 1; j--)
                if (levels[j - 1].KindAt(x, z) != Outside) return j;
            return 0;
        }

        internal static bool Solid(byte kind)
        {
            kind &= KindMask;
            return kind == Ledge || kind == Wall || kind == Plateau;
        }

        internal IEnumerable<bool> Judge(LevelCells cells, HorizonDomain domain, int shift)
        {
            var clock = Stopwatch.StartNew();
            int w = cells.W, h = cells.H, n = w * h;
            byte[] kind = cells.Kind;
            bool[] judged = cells.Judged, known = cells.Known;
            var valid = new bool[n];
            var solid = new bool[n];
            var queue = new Queue<int>();
            for (int i = 0; i < n; i++)
            {
                if (known[i])
                {
                    valid[i] = true;
                    if (Solid(kind[i]))
                    {
                        solid[i] = true;
                        queue.Enqueue(i);
                    }
                }
                else if (judged[i])
                {
                    valid[i] = true;
                    if (cells.Seed[i])
                    {
                        solid[i] = true;
                        queue.Enqueue(i);
                    }
                }
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                Around(i % w, i / w, w, h, out int x0, out int x1, out int z0, out int z1);
                for (int row = z0; row <= z1; row++)
                    for (int j = row * w + x0, last = row * w + x1; j <= last; j++)
                    {
                        if (solid[j] || !judged[j] || !cells.Candidate[j]) continue;
                        solid[j] = true;
                        queue.Enqueue(j);
                    }
            }
            clock.Stop();
            yield return false;
            clock.Start();

            var open = new bool[n];
            for (int i = 0; i < n; i++) open[i] = valid[i] && !solid[i];
            byte[] dist = Distance(open, valid, w, h, Natural ? TerraceMax + 1 : 2, queue);
            clock.Stop();
            yield return false;
            clock.Start();

            var meadow = new Perlin(Scale, 2.0, 0.5, 5, Gen.HashCombineInt(seed, 0x4D45 + cells.Level), QualityMode.Medium);
            var terrace = new Perlin(0.035, 2.0, 0.5, 4, Gen.HashCombineInt(seed, 0x5445 + cells.Level), QualityMode.Medium);
            var reach = new Perlin(0.07, 2.0, 0.5, 3, Gen.HashCombineInt(seed, 0x4D52 + cells.Level), QualityMode.Medium);
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = z * w + x;
                    if (!judged[i]) continue;
                    if (!solid[i])
                    {
                        kind[i] = cells.Open[i];
                        continue;
                    }
                    int d = dist[i], cx = cells.Box.minX + x, cz = cells.Box.minZ + z + shift;
                    if (d <= 1) kind[i] = Ledge;
                    else if (SeamKind(cells, domain, dist, reach, cells.Box.minX + x, cells.Box.minZ + z, shift, out byte mirrored)) kind[i] = mirrored;
                    else if (!Natural) kind[i] = Wall;
                    else if (Noise01(meadow, cx, cz) > Cutoff) kind[i] = Plateau;
                    else kind[i] = d > TerraceWidth(Noise01(terrace, cx, cz), TerraceMax) ? Wall : Ledge;
                }
                if (z % RowsPerStep == RowsPerStep - 1)
                {
                    clock.Stop();
                    yield return false;
                    clock.Start();
                }
            }
            if (Natural)
            {
                Despeckle(kind, judged, valid, solid, w, h, 2);
                clock.Stop();
                yield return false;
                clock.Start();
            }

            for (int i = 0; i < n; i++) open[i] = valid[i] && (kind[i] & KindMask) != Wall;
            byte[] deep = Distance(open, valid, w, h, FogDepth, queue);
            FogGroups(kind, deep, judged, valid, w, h, queue);
            clock.Stop();
            yield return false;
            clock.Start();

            var scanned = new Dictionary<int, ThingDef>();
            var blocks = new Dictionary<long, ThingDef>();
            var rockNoise = new List<Perlin>(palette.Count);
            for (int r = 0; r < palette.Count; r++)
                rockNoise.Add(new Perlin(0.005, 2.0, 0.5, 6, Gen.HashCombineInt(seed, 0x524B + r), QualityMode.Medium));
            var soilA = new Perlin(0.05, 2.0, 0.5, 5, Gen.HashCombineInt(seed, 0x534F + cells.Level), QualityMode.Medium);
            var soilB = new Perlin(0.06, 2.0, 0.5, 4, Gen.HashCombineInt(seed, 0x5350 + cells.Level), QualityMode.Medium);
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = z * w + x;
                    if (!judged[i]) continue;
                    byte k = (byte)(kind[i] & KindMask);
                    if (k == Outside) continue;
                    int cx = cells.Box.minX + x, cz = cells.Box.minZ + z;
                    if (k == Capped || k == Ledge)
                    {
                        cells.Ground[i] = cells.GroundIndex(mountainTop ?? gravel);
                        continue;
                    }
                    if (k == WallTop)
                    {
                        cells.Ground[i] = cells.GroundIndex(wallTop ?? mountainTop ?? gravel);
                        continue;
                    }
                    ThingDef rock = WallRock(cells, domain, cx, cz, shift, scanned, blocks, rockNoise);
                    if (k == Wall)
                    {
                        cells.Rock[i] = cells.RockIndex(rock);
                        cells.Ground[i] = cells.GroundIndex(mountainTop ?? rock?.building?.naturalTerrain ?? gravel);
                        continue;
                    }
                    cells.Ground[i] = cells.GroundIndex(PlateauGround(Noise01(soilA, cx, cz + shift), Noise01(soilB, cx, cz + shift), rock));
                }
                if (z % RowsPerStep == RowsPerStep - 1)
                {
                    clock.Stop();
                    yield return false;
                    clock.Start();
                }
            }
            clock.Stop();
            cells.Milliseconds += clock.Elapsed.TotalMilliseconds;
            cells.DropInputs();
        }

        internal const int SeamNear = 8, SeamFar = 18;

        internal static bool SeamKind(LevelCells cells, HorizonDomain domain, byte[] dist, ModuleBase reach, int x, int z, int shift, out byte kind)
        {
            kind = Outside;
            int steps = domain.Steps(x, z);
            if (steps > SeamFar) return false;
            if (steps > SeamNear && steps > SeamNear + (SeamFar - SeamNear) * Noise01(reach, x, z + shift)) return false;
            domain.Reflect(x, z, out int sx, out int sz);
            int j = cells.Index(sx, sz);
            if (j < 0 || !cells.Known[j]) return false;
            byte own = (byte)(cells.Kind[j] & KindMask);
            if (own == Wall || own == Plateau || own == Ledge && dist[j] >= 2)
            {
                kind = own;
                return true;
            }
            return false;
        }

        internal static float Noise01(ModuleBase noise, int x, int z) => (float)(noise.GetValue(x, 0.0, z) + 1.0) * 0.5f;

        internal static int TerraceWidth(float v, int max)
        {
            if (max <= 1 || v < 0.5f) return 1;
            float share = Mathf.InverseLerp(0.5f, 1f, v);
            int width = 1 + Mathf.FloorToInt(Mathf.Pow(share, 1.6f) * max);
            return width < 1 ? 1 : width > max ? max : width;
        }

        private const byte Unreached = byte.MaxValue;

        internal static byte[] Distance(bool[] from, bool[] valid, int w, int h, int limit, Queue<int> queue)
        {
            int n = from.Length;
            var steps = new byte[n];
            for (int i = 0; i < n; i++) steps[i] = from[i] ? (byte)0 : Unreached;
            queue.Clear();
            for (int i = 0; i < n; i++)
            {
                if (from[i] || !valid[i] || !NextTo(from, i % w, i / w, w, h)) continue;
                steps[i] = 1;
                queue.Enqueue(i);
            }
            for (int wave = 1; wave < limit && queue.Count > 0; wave++)
            {
                byte reached = (byte)(wave + 1);
                for (int left = queue.Count; left > 0; left--)
                {
                    int i = queue.Dequeue();
                    Around(i % w, i / w, w, h, out int x0, out int x1, out int z0, out int z1);
                    for (int row = z0; row <= z1; row++)
                        for (int j = row * w + x0, last = row * w + x1; j <= last; j++)
                        {
                            if (steps[j] != Unreached || !valid[j]) continue;
                            steps[j] = reached;
                            queue.Enqueue(j);
                        }
                }
            }
            queue.Clear();
            return steps;
        }

        private static bool NextTo(bool[] mask, int x, int z, int w, int h)
        {
            Around(x, z, w, h, out int x0, out int x1, out int z0, out int z1);
            for (int row = z0; row <= z1; row++)
                for (int j = row * w + x0, last = row * w + x1; j <= last; j++)
                    if (mask[j]) return true;
            return false;
        }

        private static void Around(int x, int z, int w, int h, out int x0, out int x1, out int z0, out int z1)
        {
            x0 = x > 0 ? x - 1 : 0;
            x1 = x < w - 1 ? x + 1 : x;
            z0 = z > 0 ? z - 1 : 0;
            z1 = z < h - 1 ? z + 1 : z;
        }

        internal static void Despeckle(byte[] kind, bool[] judged, bool[] valid, bool[] solid, int w, int h, int passes)
        {
            int[] ring = { -w - 1, -w, -w + 1, -1, 1, w - 1, w, w + 1 };
            var before = new byte[kind.Length];
            for (int round = 0; round < passes; round++)
            {
                Array.Copy(kind, before, kind.Length);
                for (int z = 1; z < h - 1; z++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = z * w + x;
                        if (!judged[i] || !solid[i]) continue;
                        int walls = 0;
                        bool enclosed = true;
                        foreach (int step in ring)
                        {
                            int j = i + step;
                            if (!valid[j] || !solid[j])
                            {
                                enclosed = false;
                                break;
                            }
                            if ((before[j] & KindMask) == Wall) walls++;
                        }
                        if (!enclosed) continue;
                        bool isWall = (before[i] & KindMask) == Wall;
                        if (isWall && 8 - walls >= 7) kind[i] = Ledge;
                        else if (!isWall && walls >= 6) kind[i] = Wall;
                    }
            }
        }

        internal static void FogGroups(byte[] kind, byte[] deep, bool[] judged, bool[] valid, int w, int h, Queue<int> queue)
        {
            var seen = new bool[kind.Length];
            var group = new List<int>();
            for (int s = 0; s < kind.Length; s++)
            {
                if (seen[s] || !valid[s] || (kind[s] & KindMask) != Wall || deep[s] < FogDepth) continue;
                group.Clear();
                queue.Clear();
                seen[s] = true;
                queue.Enqueue(s);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    group.Add(i);
                    Around(i % w, i / w, w, h, out int x0, out int x1, out int z0, out int z1);
                    for (int row = z0; row <= z1; row++)
                        for (int j = row * w + x0, last = row * w + x1; j <= last; j++)
                        {
                            if (seen[j] || !valid[j] || (kind[j] & KindMask) != Wall || deep[j] < FogDepth) continue;
                            seen[j] = true;
                            queue.Enqueue(j);
                        }
                }
                if (group.Count < FogGroup) continue;
                foreach (int i in group)
                    if (judged[i]) kind[i] |= FogBit;
            }
        }

        private ThingDef WallRock(LevelCells cells, HorizonDomain domain, int x, int z, int shift,
            Dictionary<int, ThingDef> scanned, Dictionary<long, ThingDef> blocks, List<Perlin> noises)
        {
            domain.Nearest(x, z, out int px, out int pz);
            int sx = Math.Sign(px - x), sz = Math.Sign(pz - z);
            int key = ((pz - cells.Box.minZ) * cells.W + px - cells.Box.minX) * 9 + (sx + 1) * 3 + sz + 1;
            if (!scanned.TryGetValue(key, out ThingDef rock))
            {
                for (int k = 0; k < RockScan && (sx != 0 || sz != 0); k++)
                {
                    int j = cells.Index(px + k * sx, pz + k * sz);
                    if (j < 0 || !cells.Known[j]) break;
                    if (cells.KnownRock[j] != null)
                    {
                        rock = cells.KnownRock[j];
                        break;
                    }
                }
                scanned[key] = rock;
            }
            if (rock != null) return rock;
            int bx = DivFloor(x, RockBlock) * RockBlock, bz = DivFloor(z + shift, RockBlock) * RockBlock;
            long block = ((long)bx << 32) ^ (uint)bz;
            if (blocks.TryGetValue(block, out rock)) return rock;
            rock = PickRock(noises, bx, bz);
            blocks[block] = rock;
            return rock;
        }

        private ThingDef PickRock(List<Perlin> noises, int x, int z)
        {
            int best = 0;
            double top = double.MinValue;
            for (int r = 0; r < noises.Count; r++)
            {
                double v = noises[r].GetValue(x, 0.0, z);
                if (v > top)
                {
                    top = v;
                    best = r;
                }
            }
            return palette.Count == 0 ? null : palette[best];
        }

        private static int DivFloor(int v, int d) => v >= 0 ? v / d : -((-v + d - 1) / d);

        internal TerrainDef PlateauGround(float a, float b, ThingDef rock)
        {
            TerrainDef t;
            if (a < 0.22f) t = rock?.building?.naturalTerrain ?? gravel;
            else if (a < 0.4f) t = gravel;
            else if (a > 1f - SoilFraction) t = b > 0.8f ? GroundAt(0.95f) ?? TerrainDefOf.SoilRich ?? arable : arable;
            else t = b > 0.9f ? TerrainDefOf.Mud ?? TerrainDefOf.Soil : GroundAt(0.6f) ?? TerrainDefOf.Soil;
            return t ?? gravel;
        }

        private TerrainDef GroundAt(float fertility)
        {
            if (biome?.terrainsByFertility == null || biome.terrainsByFertility.Count == 0) return null;
            try { return TerrainThreshold.TerrainAtValue(biome.terrainsByFertility, fertility); }
            catch (Exception) { return null; }
        }

        private static TerrainDef Arable(BiomeDef biome)
        {
            if (biome?.terrainsByFertility != null)
                foreach (TerrainThreshold threshold in biome.terrainsByFertility)
                    if (threshold.terrain != null && threshold.terrain.fertility >= 0.7f) return threshold.terrain;
            return TerrainDefOf.Soil;
        }
    }

    internal sealed class LevelCells
    {
        internal readonly int Level;
        internal readonly CellRect Box;
        internal readonly int W, H;
        internal readonly byte[] Kind;
        internal readonly byte[] Rock;
        internal readonly byte[] Ground;
        internal readonly List<ThingDef> Rocks = new List<ThingDef>();
        internal readonly List<TerrainDef> Grounds = new List<TerrainDef>();
        internal double Milliseconds;

        internal bool[] Judged;
        internal bool[] Known;
        internal ThingDef[] KnownRock;
        internal bool[] Seed, Candidate;
        internal byte[] Open;

        internal LevelCells(int level, CellRect box)
        {
            Level = level;
            Box = box;
            W = box.Width;
            H = box.Height;
            int n = W * H;
            Kind = new byte[n];
            Rock = new byte[n];
            Ground = new byte[n];
            Judged = new bool[n];
            Known = new bool[n];
            KnownRock = new ThingDef[n];
            Seed = new bool[n];
            Candidate = new bool[n];
            Open = new byte[n];
        }

        internal int Index(int x, int z) =>
            x < Box.minX || z < Box.minZ || x > Box.maxX || z > Box.maxZ ? -1 : (z - Box.minZ) * W + x - Box.minX;

        internal byte KindAt(int x, int z) => KindOf(Index(x, z));

        private byte KindOf(int i) => i < 0 ? StackedLevels.Outside : (byte)(Kind[i] & StackedLevels.KindMask);

        internal bool FoggedAt(int x, int z)
        {
            int i = Index(x, z);
            return i >= 0 && (Kind[i] & StackedLevels.FogBit) != 0;
        }

        internal ThingDef RockAt(int x, int z) => RockOf(Index(x, z));

        private ThingDef RockOf(int i) => i < 0 || Rock[i] == 0 ? null : Rocks[Rock[i] - 1];

        internal TerrainDef GroundAt(int x, int z)
        {
            int i = Index(x, z);
            return i < 0 || Ground[i] == 0 ? null : Grounds[Ground[i] - 1];
        }

        internal byte RockIndex(ThingDef def) => Slot(Rocks, def);

        internal byte GroundIndex(TerrainDef def) => Slot(Grounds, def);

        private static byte Slot<T>(List<T> list, T def) where T : class
        {
            if (def == null) return 0;
            int at = list.IndexOf(def);
            if (at < 0)
            {
                if (list.Count >= byte.MaxValue) return 0;
                list.Add(def);
                at = list.Count - 1;
            }
            return (byte)(at + 1);
        }

        internal void DropInputs()
        {
            Judged = Known = Seed = Candidate = null;
            KnownRock = null;
            Open = null;
        }
    }
}
