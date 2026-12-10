using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal enum LevelKind : byte
    {
        Open = 0,
        Ledge = 1,
        Wall = 2,
        Plateau = 3,
        Capped = 4,
        WallTop = 5,
    }

    internal sealed partial class HorizonSurface
    {
        internal readonly int Level;
        private readonly HorizonSurface under;
        private readonly LevelCells[] seen;
        private readonly byte[] shown;
        private HorizonSurface[] views;

        private HorizonSurface(HorizonSurface playable, int level, LevelCells[] cells)
        {
            Map = playable.Map;
            land = playable.land;
            Domain = playable.Domain;
            FogStart = playable.FogStart;
            under = playable;
            Level = level;
            seen = cells;
            LevelCells top = cells[level - 1];
            shown = new byte[top.W * top.H];
            for (int z = top.Box.minZ; z <= top.Box.maxZ; z++)
                for (int x = top.Box.minX; x <= top.Box.maxX; x++)
                    shown[top.Index(x, z)] = (byte)StackedLevels.ShownLevel(cells, level, x, z);
        }

        internal int LevelCount => land?.UpperLevels.Count ?? 0;

        internal bool LevelJudged(int level) => land?.UpperLevels.Judged(level) == true;

        internal int LevelShift(int level) => land?.UpperLevels.Shift(level) ?? 0;

        internal HorizonSurface OnLevel(int level)
        {
            if (under != null) return under.OnLevel(level);
            if (level == 0) return this;
            if (level < 0 || level > LevelCount) return null;
            views ??= new HorizonSurface[LevelCount];
            if (views[level - 1] != null) return views[level - 1];
            var cells = new LevelCells[level];
            for (int j = 1; j <= level; j++)
            {
                cells[j - 1] = land.UpperLevels.Cells(j);
                if (cells[j - 1] == null) return null;
            }
            return views[level - 1] = new HorizonSurface(this, level, cells);
        }

        internal IntVec3 MapCell(IntVec3 c)
        {
            if (Level == 0) return c;
            LevelModule levels = land.UpperLevels;
            for (int j = Level; j >= 1; j--)
            {
                var p = new IntVec3(c.x, 0, c.z + levels.Shift(j));
                if (!levels.SeeThrough(p)) return p;
            }
            return c;
        }

        internal int ShownLevel(IntVec3 c) => Level == 0 ? 0 : Domain.Inside(c) ? Level : Shown(c.x, c.z);

        private int Shown(int x, int z)
        {
            int i = seen[Level - 1].Index(x, z);
            return i < 0 ? 0 : shown[i];
        }

        private LevelCells CellsOf(int level, IntVec3 c) => Domain.Inside(c) ? null : land?.UpperLevels.Cells(level);

        internal LevelKind KindOnLevel(int level, IntVec3 c) => (LevelKind)(CellsOf(level, c)?.KindAt(c.x, c.z) ?? StackedLevels.Outside);

        internal bool FoggedOnLevel(int level, IntVec3 c) => CellsOf(level, c)?.FoggedAt(c.x, c.z) == true;

        internal ThingDef RockOnLevel(int level, IntVec3 c) => CellsOf(level, c)?.RockAt(c.x, c.z);

        internal TerrainDef GroundOnLevel(int level, IntVec3 c) => CellsOf(level, c)?.GroundAt(c.x, c.z);

        internal RoofDef RoofOnLevel(int level, IntVec3 c) => KindOnLevel(level, c) == LevelKind.Wall ? RoofDefOf.RoofRockThick : null;

        internal int LevelOfMapCell(IntVec3 p)
        {
            LevelModule levels = land?.UpperLevels;
            if (levels == null || levels.Count == 0) return 0;
            for (int j = 1; j <= levels.Count; j++)
            {
                int z = p.z - levels.Shift(j);
                if (Domain.Inside(p.x, z) && levels.Judged(j)) return j;
            }
            return 0;
        }

        internal bool RockOnLevelAt(int level, int x, int z) => level == 0 ? IsRock(x, z) : OnLevel(level)?.IsRock(x, z) == true;

        private LevelCells SeenAt(int j) => seen[j - 1];

        private bool WallSeen(int x, int z) => SeenAt(Level).KindAt(x, z) == StackedLevels.Wall;

        private TerrainDef LevelTop(IntVec3 c, bool baseTerrain)
        {
            if (Domain.Inside(c))
            {
                IntVec3 p = MapCell(c);
                return baseTerrain ? Map.terrainGrid.BaseTerrainAt(p) : Map.terrainGrid.TerrainAt(p);
            }
            int j = Shown(c.x, c.z);
            if (j > 0) return SeenAt(j).GroundAt(c.x, c.z);
            return baseTerrain ? under.Ground(c) : under.Top(c);
        }

        private TerrainDef LevelFloor(IntVec3 c) =>
            Domain.Inside(c) ? Map.terrainGrid.FoundationAt(MapCell(c)) : Shown(c.x, c.z) > 0 ? null : under.Floor(c);

        private bool LevelHasFoundation(IntVec3 c) =>
            Domain.Inside(c) ? Map.terrainGrid.FoundationAt(MapCell(c)) != null : Shown(c.x, c.z) == 0 && under.HasFoundation(c);

        private bool LevelPolluted(IntVec3 c) =>
            Domain.Inside(c) ? MapCell(c).IsPolluted(Map) : Shown(c.x, c.z) == 0 && under.Polluted(c);

        private bool LevelFrozen(IntVec3 c) => Domain.Inside(c)
            ? TerrainDefOf.ThinIce != null && Map.terrainGrid.TempTerrainAt(MapCell(c)) == TerrainDefOf.ThinIce
            : Shown(c.x, c.z) == 0 && under.Frozen(c);

        private TerrainDef LevelFlooded(IntVec3 c)
        {
            if (Domain.Inside(c))
            {
                TerrainDef t = Map.terrainGrid.TempTerrainAt(MapCell(c));
                return t != null && t.IsFlood ? t : null;
            }
            return Shown(c.x, c.z) > 0 ? null : under.Flooded(c);
        }

        private bool LevelIsRock(int x, int z)
        {
            if (Domain.Inside(x, z))
            {
                var p = new IntVec3(x, 0, z + land.UpperLevels.Shift(Level));
                return Map.edificeGrid.InnerArray[Map.cellIndices.CellToIndex(p)]?.def.mineable == true;
            }
            return WallSeen(x, z);
        }

        private ThingDef LevelRock(IntVec3 c)
        {
            if (Domain.Inside(c))
            {
                ThingDef def = MapCell(c).GetEdifice(Map)?.def;
                return def?.mineable == true && def.building != null && (def.building.isNaturalRock || def.building.isResourceRock) ? def : null;
            }
            if (!WallSeen(c.x, c.z)) return null;
            return SeenAt(Level).RockAt(c.x, c.z) ?? under.LocalRock();
        }

        private RoofDef LevelRoof(IntVec3 c)
        {
            if (Domain.Inside(c)) return Map.roofGrid.RoofAt(MapCell(c));
            int j = Shown(c.x, c.z);
            if (j == 0) return under.Roof(c);
            return SeenAt(j).KindAt(c.x, c.z) == StackedLevels.Wall ? RoofDefOf.RoofRockThick : null;
        }

        private bool LevelFogged(IntVec3 c)
        {
            if (Domain.Inside(c)) return Map.fogGrid.IsFogged(MapCell(c));
            int j = Shown(c.x, c.z);
            return j > 0 ? SeenAt(j).FoggedAt(c.x, c.z) : under.Fogged(c);
        }

        private bool LevelExposed(IntVec3 c)
        {
            if (Domain.Inside(c))
            {
                IntVec3 p = MapCell(c);
                return Map.roofGrid.RoofAt(p) == null && !Map.fogGrid.IsFogged(p) && p.GetEdifice(Map)?.def.mineable != true;
            }
            int j = Shown(c.x, c.z);
            if (j == 0) return under.Exposed(c);
            return SeenAt(j).KindAt(c.x, c.z) != StackedLevels.Wall && !SeenAt(j).FoggedAt(c.x, c.z);
        }

        private WeatherCover LevelCover(IntVec3 c, out float overage)
        {
            overage = 0f;
            int j = Domain.Inside(c) ? 0 : Shown(c.x, c.z);
            if (j == 0) return under.Cover(c, out overage);
            return SeenAt(j).KindAt(c.x, c.z) == StackedLevels.Wall ? WeatherCover.Indoors : WeatherCover.Open;
        }

        private float LevelSnow(int x, int z)
        {
            var c = new IntVec3(x, 0, z);
            if (Domain.Inside(c)) return Map.snowGrid.GetDepth(MapCell(c));
            if (!Domain.InGrid(c)) c = Domain.ClampToGrid(c);
            int j = Shown(c.x, c.z);
            if (j == 0) return under.Snow(c.x, c.z);
            return SeenAt(j).KindAt(c.x, c.z) == StackedLevels.Wall ? 0f : OpenSnow();
        }

        private int openSnowFrame = -1;
        private float openSnowDepth;

        private float OpenSnow()
        {
            if (Time.frameCount == openSnowFrame) return openSnowDepth;
            openSnowFrame = Time.frameCount;
            LevelModule levels = land.UpperLevels;
            int shift = levels.Shift(Level);
            float sum = 0f;
            int n = 0;
            for (int z = 1; z < Domain.H; z += 3)
            {
                for (int x = 1; x < Domain.W; x += 3)
                {
                    if (!Domain.Inside(x, z)) continue;
                    var p = new IntVec3(x, 0, z + shift);
                    if (levels.SeeThrough(p) || p.Roofed(Map) || Map.terrainGrid.TerrainAt(p).IsWater) continue;
                    sum += Map.snowGrid.GetDepth(p);
                    n++;
                }
            }
            openSnowDepth = n > 0 ? sum / n : 0f;
            return openSnowDepth;
        }

        private bool LevelThingSource(IntVec3 c, out IntVec3 source)
        {
            if (Domain.Inside(c) || Shown(c.x, c.z) > 0)
            {
                source = IntVec3.Invalid;
                return false;
            }
            return under.TryThingSource(c, out source);
        }

        private Plant LevelPlantAt(IntVec3 c)
        {
            if (Domain.Inside(c)) return MapCell(c).GetPlant(Map);
            return Shown(c.x, c.z) > 0 ? null : under.PlantAt(c);
        }

        private Color32 LevelGlow(int x, int z) => !Domain.Inside(x, z) && Shown(x, z) > 0 ? new Color32(0, 0, 0, 0) : under.Glow(x, z);

        private float LevelGroundGlow(IntVec3 c)
        {
            if (Domain.Inside(c)) return Map.glowGrid.GroundGlowAt(MapCell(c));
            int j = Shown(c.x, c.z);
            if (j == 0) return under.GroundGlow(c);
            return SeenAt(j).KindAt(c.x, c.z) == StackedLevels.Wall ? 0f : Map.skyManager.CurSkyGlow;
        }
    }
}
