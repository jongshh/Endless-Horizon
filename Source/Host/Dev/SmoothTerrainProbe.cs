#if EH_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LudeonTK;
using Verse;

namespace EndlessHorizon
{
    internal static class SmoothTerrainProbe
    {
        private const string Tag = "EH_STCOST ";

        [DebugAction("Endless Horizon", "Smooth Terrain: time map sections", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TimeSections()
        {
            try
            {
                Map map = Find.CurrentMap;
                Section[,] sections = map == null ? null : ExtensionSections.SectionsOf(map);
                if (sections == null)
                {
                    Log.Message(HorizonLog.Prefix + Tag + "failed=no sections");
                    return;
                }
                CellRect whole = CellRect.WholeMap(map);
                var interior = new List<double>();
                var edge = new List<double>();
                foreach (Section section in sections)
                {
                    if (section == null) continue;
                    SectionLayer layer = section.GetLayer(typeof(SectionLayer_Terrain));
                    if (layer == null) continue;
                    CellRect window = section.CellRect.ExpandedBy(Compat_SmoothTerrain.Reach);
                    bool inside = whole.Contains(window.Min) && whole.Contains(window.Max);
                    bool onEdge = section.CellRect.minX == 0 || section.CellRect.minZ == 0
                        || section.CellRect.maxX >= whole.maxX || section.CellRect.maxZ >= whole.maxZ;
                    if (!inside && !onEdge) continue;
                    List<double> into = inside ? interior : edge;
                    if (into.Count >= 30) continue;
                    long started = Stopwatch.GetTimestamp();
                    layer.Regenerate();
                    into.Add((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency);
                }
                Log.Message(HorizonLog.Prefix + Tag + "interior " + Stats(interior) + " | edge " + Stats(edge)
                    + " | smoothterrain=" + Compat_SmoothTerrain.Detail);
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + Tag + "failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Smooth Terrain: shoreline snow at the edge", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ShoreSnow()
        {
            const string snowTag = "EH_STSNOW ";
            try
            {
                Map map = Find.CurrentMap;
                Section[,] sections = map == null ? null : ExtensionSections.SectionsOf(map);
                if (sections == null)
                {
                    Log.Message(HorizonLog.Prefix + snowTag + "failed=no sections");
                    return;
                }
                int ago = Compat_SmoothTerrain.ShoreFrameMostAt < 0 ? -1 : UnityEngine.Time.frameCount - Compat_SmoothTerrain.ShoreFrameMostAt;
                string play = $"playFrameMostMs={Compat_SmoothTerrain.ShoreFrameMostMs:0.000} playFrameRedraws={Compat_SmoothTerrain.ShoreFrameMostRedraws}"
                    + $" playFrameFed={Compat_SmoothTerrain.ShoreFrameMostFed} framesAgo={ago} edgeMarked={Compat_SmoothTerrain.ShoreEdgeMarked}"
                    + $" edgePending={Compat_SmoothTerrain.ShoreEdgePending} edgeMostMarksInFrame={Compat_SmoothTerrain.ShoreEdgeMostMarks}"
                    + $" marksPerFrame={Compat_SmoothTerrain.MarksInView}inView/{Compat_SmoothTerrain.MarksElsewhere}elsewhere"
                    + $" redrawMostMs={Compat_SmoothTerrain.ShoreRedrawMostMs:0.000} redrawMostAt=({Compat_SmoothTerrain.ShoreRedrawMostAt.x},{Compat_SmoothTerrain.ShoreRedrawMostAt.z})"
                    + $" redrawMostFed={Compat_SmoothTerrain.ShoreRedrawMostFed} redrawMostAsked={Compat_SmoothTerrain.ShoreRedrawMostAsked} redrawMostGc={Compat_SmoothTerrain.ShoreRedrawMostGc}";
                CellRect whole = CellRect.WholeMap(map);
                int redrawsBefore = Compat_SmoothTerrain.ShoreRedraws, cellsBefore = Compat_SmoothTerrain.ShoreCellsFed, edge = 0;
                long started = Stopwatch.GetTimestamp();
                Compat_SmoothTerrain.ShoreFramePaused = true;
                try
                {
                    foreach (Section section in sections)
                    {
                        if (section == null) continue;
                        CellRect r = section.CellRect;
                        if (r.minX > 0 && r.minZ > 0 && r.maxX < whole.maxX && r.maxZ < whole.maxZ) continue;
                        SectionLayer layer = section.GetLayer(typeof(SectionLayer_Snow));
                        if (layer == null) continue;
                        layer.Regenerate();
                        edge++;
                    }
                }
                finally
                {
                    Compat_SmoothTerrain.ShoreFramePaused = false;
                }
                double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                IntVec3 last = Compat_SmoothTerrain.ShoreLastCell;
                string sample = "none";
                if (last.IsValid)
                {
                    IntVec3 inside = Api.HorizonSpace.NearestPlayable(map, last);
                    sample = $"({last.x},{last.z}) ehSnow={Compat_SmoothTerrain.ShoreLastDepth:0.00} mapSnowAt({inside.x},{inside.z})={map.snowGrid.GetDepth(inside):0.00}";
                }
                Log.Message(HorizonLog.Prefix + snowTag + $"shoreSnow={Compat_SmoothTerrain.ShoreSnowDetail} {play} | all at once: edgeSections={edge}"
                    + $" redrawsFed={Compat_SmoothTerrain.ShoreRedraws - redrawsBefore} cellsFed={Compat_SmoothTerrain.ShoreCellsFed - cellsBefore}"
                    + $" totalRedrawsFed={Compat_SmoothTerrain.ShoreRedraws} last={sample} redrawMs={ms:0.00}"
                    + $" edgeRedrawsAsked={Compat_SmoothTerrain.ShoreEdgeRedraws} lastAskedSections={Compat_SmoothTerrain.ShoreEdgeSections}"
                    + $" rrSnowPatches={Compat_RealisticRainOutside.Snow} smoothterrain=\"{Compat_SmoothTerrain.Detail}\"");
            }
            catch (Exception ex)
            {
                Log.Error(HorizonLog.Prefix + snowTag + "failed. " + ex);
            }
        }

        [DebugAction("Endless Horizon", "Smooth Terrain: reset the shoreline snow frame counter", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ShoreSnowReset()
        {
            Compat_SmoothTerrain.ShoreFrameReset();
            Log.Message(HorizonLog.Prefix + "EH_STSNOW reset=done");
        }

        [DebugAction("Endless Horizon", "Extensions: toggle own budget per owner (before decision 033)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleOwnBudgets()
        {
            ExtensionRing.OwnBudgets = !ExtensionRing.OwnBudgets;
            Log.Message(HorizonLog.Prefix + "EH_BUDGET own=" + ExtensionRing.OwnBudgets);
        }

        private static string Stats(List<double> ms)
        {
            if (ms.Count == 0) return "n=0";
            List<double> sorted = ms.OrderBy(v => v).ToList();
            return $"n={ms.Count} avg={ms.Average():0.00}ms median={sorted[sorted.Count / 2]:0.00}ms max={sorted[sorted.Count - 1]:0.00}ms";
        }
    }
}
#endif
