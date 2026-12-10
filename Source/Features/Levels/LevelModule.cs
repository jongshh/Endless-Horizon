using System;
using System.Collections.Generic;
using Verse;

namespace EndlessHorizon
{
    internal sealed class LevelModule
    {
        private readonly Map map;
        private readonly HorizonDomain domain;
        private readonly RoofModule roof;
        private readonly Func<MountainMask> mountains;
        private readonly StackedLevels rules;
        private readonly LevelCells[] levels;
        private readonly CellRect levelBox;

        internal LevelModule(Map map, HorizonDomain domain, RoofModule roof, Func<MountainMask> mountains)
        {
            this.map = map;
            this.domain = domain;
            this.roof = roof;
            this.mountains = mountains;
            try
            {
                rules = StackedLevels.For(map, domain);
            }
            catch (Exception ex)
            {
                rules = null;
                Log.ErrorOnce(HorizonLog.Prefix + "Reading the levels stacked above the map failed; only its playable level has an outside. " + ex, 0x45484C4D);
            }
            levels = new LevelCells[rules?.Count ?? 0];
            if (rules != null) levelBox = rules.Box(domain.R);
        }

        internal StackedLevels Rules => rules;

        internal int Count => failed ? 0 : levels.Length;

        private bool failed;

        internal void Fail()
        {
            failed = true;
            Array.Clear(levels, 0, levels.Length);
        }

        internal int Shift(int level) => rules == null ? 0 : rules.Shift(level);

        internal bool Judged(int level) => !failed && level >= 1 && level <= levels.Length && levels[level - 1] != null;

        internal bool SeeThrough(IntVec3 mapCell) => rules != null && rules.SeeThrough(map, mapCell);

        internal LevelCells Cells(int level) => Judged(level) ? levels[level - 1] : null;

#if EH_DEV
        internal void Forget() => Array.Clear(levels, 0, levels.Length);
#endif

        internal IEnumerable<bool> JudgeSteps(int level)
        {
            if (failed) yield break;
            for (int n = 1; n <= Math.Min(level, levels.Length); n++)
            {
                if (levels[n - 1] != null) continue;
                var cells = new LevelCells(n, levelBox);
                foreach (bool step in Prepare(cells)) yield return step;
                foreach (bool step in rules.Judge(cells, domain, rules.Shift(n))) yield return step;
                levels[n - 1] = cells;
            }
        }

        private IEnumerable<bool> Prepare(LevelCells cells)
        {
            int level = cells.Level;
            LevelCells below = level > 1 ? levels[level - 2] : null;
            MountainMask rock = mountains();
            int shift = rules.Shift(level);
            CellRect band = rules.Band(level);
            bool[] own = rules.BandSolid(map, level);
            yield return false;
            for (int z = levelBox.minZ; z <= levelBox.maxZ; z++)
            {
                if ((z - levelBox.minZ) % 16 == 15) yield return false;
                for (int x = levelBox.minX; x <= levelBox.maxX; x++)
                {
                    int i = cells.Index(x, z);
                    if (domain.Inside(x, z))
                    {
                        if (!domain.InMap(x, z + shift) || !band.Contains(new IntVec3(x, 0, z + shift))) continue;
                        var c = new IntVec3(x, 0, z + shift);
                        byte kind = rules.KindOf(map, c, own[(c.z - band.minZ) * band.Width + c.x - band.minX]);
                        if (kind == StackedLevels.Wall)
                        {
                            ThingDef def = c.GetEdifice(map)?.def;
                            if (def != null && def.IsNonResourceNaturalRock) cells.KnownRock[i] = def;
                        }
                        if (map.fogGrid.IsFogged(c)) kind |= StackedLevels.FogBit;
                        cells.Kind[i] = kind;
                        cells.Known[i] = true;
                    }
                    else if (domain.Drawn(x, z))
                    {
                        cells.Judged[i] = true;
                        if (below == null)
                        {
                            byte natural = roof.OutsideRoofAt(new IntVec3(x, 0, z));
                            bool stone = rock != null && rock.IsRock(x, z);
                            cells.Seed[i] = natural == 2;
                            cells.Candidate[i] = natural == 2 || stone;
                            cells.Open[i] = natural == 1 ? StackedLevels.Capped : stone ? StackedLevels.WallTop : StackedLevels.Outside;
                        }
                        else
                        {
                            cells.Seed[i] = cells.Candidate[i] = below.KindAt(x, z) == StackedLevels.Wall;
                        }
                    }
                }
            }
        }
    }
}
