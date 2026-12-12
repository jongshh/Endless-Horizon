using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using Verse;
using Verse.Noise;

namespace EndlessHorizon
{
    internal static class GenerationStreamSearch
    {
        internal const int MaxDraws = 1 << 21;
        internal const int Noises = 1 << 16;
        private const int CoarseCells = 24, Block = 12;
        private const int VerifyCells = 4000;
        private const float VerifyMisses = 0.03f;
        private const int MinPositives = 8;
        private const double SliceMs = 1.0;

        internal sealed class Result
        {
            internal long Draws = -1;
            internal int Candidates, Tried, Positives, Negatives;
            internal float Agreement;
            internal double Ms;
            internal string Reason;
            internal bool Found => Draws >= 0;
            public override string ToString() => Found
                ? $"draws={Draws} candidates={Candidates} noises={Tried} agreement={Agreement:P1} evidence={Positives}+{Negatives} ms={Ms:F1}"
                : $"not found ({Reason}) candidates={Candidates} noises={Tried} evidence={Positives}+{Negatives} ms={Ms:F1}";
        }

        private readonly struct Evidence
        {
            internal readonly IntVec3 Cell;
            internal readonly TerrainDef Expected;
            internal Evidence(IntVec3 cell, TerrainDef expected) { Cell = cell; Expected = expected; }
        }

        internal static IEnumerable<bool> Find(GenReconstruction generator, GenerationSnapshot snapshot, TileMutatorWorker worker,
            GenerationRandom stream, Result result, Func<IntVec3, TerrainDef> actualAt = null, int maxDraws = MaxDraws)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                GenerationContext context = generator.Context;
                TerrainPatchMaker maker = worker.def.terrainPatchMakers.First(p => !(p.isPond && context.PreventPonds));
                var laid = new HashSet<TerrainDef>(maker.thresholds.Select(t => t.terrain).Where(t => t != null));
                var positives = new List<Evidence>();
                var negatives = new List<Evidence>();
                Map map = context.Map;
                actualAt ??= c => GenReconstruction.Developed(map, c) ? null : map.terrainGrid.BaseTerrainAt(c);
                CellRect kept = context.Kept;
                long slice = Stopwatch.GetTimestamp();
                for (int z = kept.minZ; z <= kept.maxZ; z++)
                {
                    for (int x = kept.minX; x <= kept.maxX; x++)
                    {
                        var c = new IntVec3(x, 0, z);
                        int i = snapshot.Index(x, z);
                        TerrainDef before = snapshot.Terrain[i];
                        if (!generator.Mutators.PatchesApply(c, before) || laid.Contains(before)) continue;
                        bool rock = snapshot.Solid[i] && snapshot.BaseTerrain[i]?.supportsRock == true;
                        float fertility = rock ? 0f : before.fertility;
                        if (fertility < maker.minFertility || fertility > maker.maxFertility) continue;
                        TerrainDef actual = actualAt(c);
                        if (actual == null) continue;
                        if (laid.Contains(actual)) positives.Add(new Evidence(c, actual));
                        else if (actual == before && maker.minSize <= 0) negatives.Add(new Evidence(c, null));
                    }
                    if (Since(slice) < SliceMs) continue;
                    clock.Stop(); yield return false; clock.Start();
                    slice = Stopwatch.GetTimestamp();
                }
                result.Positives = positives.Count;
                result.Negatives = negatives.Count;
                if (positives.Count < MinPositives)
                {
                    result.Reason = "too few patch cells on the map";
                    yield break;
                }
                Evidence[] coarse = Coarse(positives);
                if (coarse.Length < MinPositives)
                {
                    result.Reason = "too few cells inside patches on the map";
                    yield break;
                }
                Evidence[] verify = Every(positives, VerifyCells / 2).Concat(Every(negatives, VerifyCells / 2)).ToArray();
                int allowed = (int)(verify.Length * VerifyMisses);
                var noise = new Perlin(maker.perlinFrequency, maker.perlinLacunarity, maker.perlinPersistence, maker.perlinOctaves, 0, QualityMode.Medium);
                bool[] tried = SameModulo(noise, coarse) ? new bool[Noises] : null;
                GenerationRandom candidates = stream.Copy();
                int n = 0;
                while (n < maxDraws)
                {
                    slice = Stopwatch.GetTimestamp();
                    using (candidates.Enter())
                    {
                        do
                        {
                            for (int k = 0; k < 1024 && n < maxDraws; k++, n++)
                            {
                                int seed = Rand.Range(0, int.MaxValue);
                                if (tried != null)
                                {
                                    if (tried[seed & (Noises - 1)]) continue;
                                    tried[seed & (Noises - 1)] = true;
                                }
                                result.Tried++;
                                noise.Seed = seed;
                                int misses = Passes(noise, maker, coarse, 0) ? Misses(noise, maker, verify, allowed) : int.MaxValue;
                                if (misses <= allowed)
                                {
                                    result.Draws = n;
                                    result.Candidates = n + 1;
                                    result.Agreement = 1f - misses / (float)verify.Length;
                                    yield break;
                                }
                                if (tried != null && result.Tried == Noises)
                                {
                                    result.Candidates = n + 1;
                                    result.Reason = "no noise of this patch maker lays the map's patch";
                                    yield break;
                                }
                            }
                        } while (n < maxDraws && Since(slice) < SliceMs);
                    }
                    clock.Stop(); yield return false; clock.Start();
                }
                result.Candidates = n;
                result.Reason = "no seed within " + maxDraws + " draws";
            }
            finally
            {
                result.Ms = clock.Elapsed.TotalMilliseconds;
                HorizonPerf.Record("generation: PostTerrain draw search", result.Ms);
            }
        }

        private static bool SameModulo(Perlin noise, Evidence[] cells)
        {
            foreach (int seed in new[] { 12345, 1987654321 - Noises })
                foreach (Evidence e in cells)
                {
                    noise.Seed = seed;
                    float a = noise.GetValue(e.Cell);
                    noise.Seed = seed + Noises;
                    if (a != noise.GetValue(e.Cell)) return false;
                }
            return true;
        }

        private static double Since(long timestamp) => (Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency;

        private static bool Passes(Perlin noise, TerrainPatchMaker maker, Evidence[] cells, int allowed) =>
            Misses(noise, maker, cells, allowed) <= allowed;

        private static int Misses(Perlin noise, TerrainPatchMaker maker, Evidence[] cells, int allowed)
        {
            int misses = 0;
            foreach (Evidence e in cells)
            {
                if (TerrainThreshold.TerrainAtValue(maker.thresholds, noise.GetValue(e.Cell)) == e.Expected) continue;
                if (++misses > allowed) break;
            }
            return misses;
        }

        private static Evidence[] Coarse(List<Evidence> positives)
        {
            var at = new HashSet<(int, int)>(positives.Select(e => (e.Cell.x, e.Cell.z)));
            bool Inside(IntVec3 c) => at.Contains((c.x + 1, c.z)) && at.Contains((c.x - 1, c.z)) && at.Contains((c.x, c.z + 1)) && at.Contains((c.x, c.z - 1));
            var chosen = new Dictionary<(int, int), Evidence>();
            foreach (Evidence e in positives)
            {
                var block = (e.Cell.x / Block, e.Cell.z / Block);
                if (!chosen.ContainsKey(block) && Inside(e.Cell)) chosen.Add(block, e);
            }
            return chosen.Values.OrderBy(e => unchecked(e.Cell.x * 73856093 ^ e.Cell.z * 19349663)).Take(CoarseCells).ToArray();
        }

        private static IEnumerable<Evidence> Every(List<Evidence> cells, int most)
        {
            int step = Math.Max(1, cells.Count / Math.Max(1, most));
            for (int i = 0; i < cells.Count; i += step) yield return cells[i];
        }
    }
}
