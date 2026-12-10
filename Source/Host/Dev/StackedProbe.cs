#if EH_DEV
using System;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class StackedProbe
    {
        private const string Tag = "EH_STACK ";

        private static void Step(int delta)
        {
            Map map = Find.CurrentMap;
            Type view = AccessTools.TypeByName("AsAboveSoBelow.ABBandView");
            object done = view == null ? null : AccessTools.Method(view, "TryStep")?.Invoke(null, new object[] { map, delta });
            Log.Message(HorizonLog.Prefix + Tag + "step " + delta + " -> " + done);
        }

        [DebugAction("Endless Horizon", "Stacked map: view level up", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Up() => Step(1);

        [DebugAction("Endless Horizon", "Stacked map: view level down", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Down() => Step(-1);

        [DebugAction("Endless Horizon", "Stacked map: log", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogState()
        {
            try
            {
                Map map = Find.CurrentMap;
                Type bands = AccessTools.TypeByName("AsAboveSoBelow.ABBands"), view = AccessTools.TypeByName("AsAboveSoBelow.ABBandView");
                if (map == null || bands == null || view == null || !(bool)AccessTools.Method(bands, "Banded").Invoke(null, new object[] { map }))
                {
                    Log.Message(HorizonLog.Prefix + Tag + "banded=False");
                    return;
                }
                int count = (int)AccessTools.Method(bands, "BandCount").Invoke(null, new object[] { map });
                int surface = (int)AccessTools.Method(bands, "SurfaceBand").Invoke(null, new object[] { map });
                int render = (int)AccessTools.Method(view, "RenderBand").Invoke(null, new object[] { map });
                var b = new System.Text.StringBuilder(Tag + "banded=True count=" + count + " surface=" + surface + " render=" + render + " bands=");
                for (int i = 0; i < count; i++)
                {
                    var r = (CellRect)AccessTools.Method(bands, "RectOfBand").Invoke(null, new object[] { map, i });
                    b.Append(i + ":" + r.minZ + "-" + r.maxZ + ";");
                }
                HorizonState state = HorizonRegistry.Peek(map);
                b.Append(" region=" + HorizonDomain.RegionOwner(map) + " external=" + ExtensionMaps.ExternalOwner(map)
                    + " built=" + (state?.Built ?? false) + " chunks=" + (state?.ChunkCount ?? -1) + " coveredSections=" + MapCover.SectionsLastFrame
                    + " seamRebuilds=" + (state?.SeamRebuilds ?? -1) + " compat=" + Compat_AsAboveSoBelow.Detail + " " + (state?.LevelReport() ?? "levels=none"));
                Log.Message(HorizonLog.Prefix + b);
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        private static bool Band(Map map, int offset, out CellRect rect)
        {
            rect = CellRect.Empty;
            Type bands = AccessTools.TypeByName("AsAboveSoBelow.ABBands");
            if (bands == null || !(bool)AccessTools.Method(bands, "Banded").Invoke(null, new object[] { map })) return false;
            int count = (int)AccessTools.Method(bands, "BandCount").Invoke(null, new object[] { map });
            int band = (int)AccessTools.Method(bands, "SurfaceBand").Invoke(null, new object[] { map }) + offset;
            if (band < 0 || band >= count) return false;
            rect = (CellRect)AccessTools.Method(bands, "RectOfBand").Invoke(null, new object[] { map, band });
            return true;
        }

        private static string Edit(Map map, IntVec3 c)
        {
            TerrainDef before = map.terrainGrid.TerrainAt(c);
            map.terrainGrid.SetTerrain(c, before == TerrainDefOf.Concrete ? TerrainDefOf.Soil : TerrainDefOf.Concrete);
            return c + ":" + (before?.defName ?? "-") + "->" + map.terrainGrid.TerrainAt(c)?.defName;
        }

        [DebugAction("Endless Horizon", "Stacked map: edit other levels (PF-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void EditOtherLevels()
        {
            try
            {
                Map map = Find.CurrentMap;
                HorizonState state = HorizonRegistry.Peek(map);
                if (state?.Domain == null) return;
                var b = new System.Text.StringBuilder("EH_EDIT other seamBefore=" + state.SeamRebuilds);
                int x = state.Domain.W / 2;
                if (Band(map, -1, out CellRect below)) b.Append(" below " + Edit(map, new IntVec3(x, 0, below.maxZ)));
                if (Band(map, 1, out CellRect above))
                {
                    b.Append(" above " + Edit(map, new IntVec3(x, 0, above.minZ + 1)));
                    b.Append(" " + Edit(map, new IntVec3(x + 7, 0, above.maxZ - 1)));
                }
                Log.Message(HorizonLog.Prefix + b);
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + "EH_EDIT failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Stacked map: edit the surface edge (control)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void EditSurfaceEdge()
        {
            try
            {
                Map map = Find.CurrentMap;
                HorizonState state = HorizonRegistry.Peek(map);
                if (state?.Domain == null || !Band(map, 0, out CellRect surface)) return;
                Log.Message(HorizonLog.Prefix + "EH_EDIT surface seamBefore=" + state.SeamRebuilds + " "
                    + Edit(map, new IntVec3(state.Domain.W / 2, 0, surface.maxZ)));
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + "EH_EDIT failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Stacked map: log edge columns", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LogEdges()
        {
            try
            {
                Map map = Find.CurrentMap;
                HorizonState state = HorizonRegistry.Peek(map);
                HorizonSurface s = state?.Surface;
                if (s == null)
                {
                    Log.Message(HorizonLog.Prefix + "EH_EDGE no surface");
                    return;
                }
                int minZ = int.MaxValue, maxZ = int.MinValue;
                foreach (IntVec3 c in s.Domain.BoundaryList)
                {
                    minZ = Math.Min(minZ, c.z);
                    maxZ = Math.Max(maxZ, c.z);
                }
                string Name(TerrainDef t) => t?.defName ?? "-";
                foreach ((string edge, int from, int to) in new[] { ("north", maxZ - 3, maxZ + 8), ("south", minZ - 8, minZ + 3) })
                {
                    var b = new System.Text.StringBuilder("EH_EDGE " + edge + " playable z " + minZ + "-" + maxZ);
                    foreach (int x in new[] { 20, s.Domain.W / 2, s.Domain.W - 20 })
                    {
                        b.Append(" | x=" + x + ":");
                        for (int z = from; z <= to; z++)
                        {
                            var c = new IntVec3(x, 0, z);
                            string own = s.Domain.InMap(x, z) ? Name(map.terrainGrid.TerrainAt(c)) : "off";
                            b.Append(" z" + z + (s.Domain.Inside(c) ? "[in]" : "") + "=" + own + "/" + Name(s.Top(c)));
                        }
                    }
                    Log.Message(HorizonLog.Prefix + b);
                }
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + "EH_EDGE failed. " + ex);
            }
        }
    }
}
#endif
