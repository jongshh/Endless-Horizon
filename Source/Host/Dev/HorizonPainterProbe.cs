#if EH_DEV
using System.Collections.Generic;
using System.Linq;
using EndlessHorizon.Api;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class HorizonPainterProbe
    {
        [DebugAction("Endless Horizon", "Painter: on for this session (rebuild)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void On()
        {
            EndlessHorizonMod.Settings.horizonPainter = true;
            HorizonRegistry.Peek(Find.CurrentMap)?.RequestPainterRebuild("probe: painter on");
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER on");
        }

        [DebugAction("Endless Horizon", "Painter: test road east", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TestRoad() => TestRoadToward(IntVec3.East);

        [DebugAction("Endless Horizon", "Painter: test road north", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TestRoadNorth() => TestRoadToward(IntVec3.North);

        [DebugAction("Endless Horizon", "Painter: test road floor up to the edge (HP-04)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void PaveBand()
        {
            Map map = Find.CurrentMap;
            IntVec3 outward = IntVec3.East, edge = EdgeMiddle(map, outward), across = new IntVec3(-outward.z, 0, outward.x);
            IntVec3 start = edge - outward * (Designator_HorizonPainter.StartReach - 1);
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? TerrainDefOf.Concrete;
            int paved = 0;
            for (int a = -1; a <= 1; a++)
                for (int k = 1; k < Designator_HorizonPainter.StartReach; k++)
                {
                    IntVec3 c = start + outward * k + across * a;
                    Clear(map, c);
                    map.terrainGrid.SetTerrain(c, floor);
                    paved++;
                }
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER band paved={paved} floor={floor.defName} from={start.x + 1},{start.z} to={edge.x},{edge.z}");
        }

        private static IntVec3 EdgeMiddle(Map map, IntVec3 outward)
        {
            IReadOnlyList<IntVec3> edge = HorizonSpace.BoundaryCells(map);
            int minX = edge.Min(c => c.x), maxX = edge.Max(c => c.x), minZ = edge.Min(c => c.z), maxZ = edge.Max(c => c.z);
            int midX = (minX + maxX) / 2, midZ = (minZ + maxZ) / 2;
            if (outward == IntVec3.East) return new IntVec3(maxX, 0, midZ);
            if (outward == IntVec3.West) return new IntVec3(minX, 0, midZ);
            if (outward == IntVec3.North) return new IntVec3(midX, 0, maxZ);
            return new IntVec3(midX, 0, minZ);
        }

        private static void Clear(Map map, IntVec3 c)
        {
            Building rock = c.GetEdifice(map);
            if (rock != null && rock.def.mineable) rock.Destroy(DestroyMode.Vanish);
        }

        private static void TestRoadToward(IntVec3 outward)
        {
            Map map = Find.CurrentMap;
            if (!HorizonPainter.Usable(map, out string reason))
            {
                Log.Message($"{HorizonLog.Prefix}EH_PAINTER added none: not usable here: {reason}");
                return;
            }
            IntVec3 edge = EdgeMiddle(map, outward), across = new IntVec3(-outward.z, 0, outward.x);
            IntVec3 start = edge - outward * (Designator_HorizonPainter.StartReach - 1);
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? TerrainDefOf.Concrete;
            var opened = new List<IntVec3>();
            for (int a = -1; a <= 1; a++)
            {
                for (int k = 0; k < 8; k++)
                {
                    IntVec3 c = start - outward * k + across * a;
                    Clear(map, c);
                    map.terrainGrid.SetTerrain(c, floor);
                    opened.Add(c);
                }
                for (int k = 1; k < Designator_HorizonPainter.StartReach; k++)
                {
                    IntVec3 c = start + outward * k + across * a;
                    Clear(map, c);
                    opened.Add(c);
                }
            }
            foreach (IntVec3 c in opened)
                if (map.fogGrid.IsFogged(c)) FloodFillerFog.FloodUnfog(c, map);
            var tool = new Designator_HorizonPainter(map);
            AcceptanceReport ok = tool.CanDesignateCell(start);
            if (!ok.Accepted)
            {
                Log.Message($"{HorizonLog.Prefix}EH_PAINTER added none: start refused: {ok.Reason}");
                return;
            }
            tool.DesignateSingleCell(start);
            var refused = new List<string>();
            foreach ((int o, int a) in new[] { (7, 0), (15, 22), (19, 50), (27, 64) })
            {
                IntVec3 p = edge + outward * o + across * a;
                AcceptanceReport point = tool.CanDesignateCell(p);
                if (point.Accepted) tool.DesignateSingleCell(p);
                else refused.Add($"{p.x},{p.z}:{point.Reason}");
            }
            int points = tool.PointCount, width = tool.Width;
            bool done = tool.Finish();
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER added {(done ? "yes" : "no")} floor={floor.defName} width={width} points={points} " +
                        $"start={start.x},{start.z} buildable={!start.InNoBuildEdgeArea(map)} saved={HorizonPainter.Count(map)} refused=[{string.Join(" ", refused)}]");
        }

        [DebugAction("Endless Horizon", "Painter: start rule check", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void StartRule()
        {
            Map map = Find.CurrentMap;
            IntVec3 edge = EdgeMiddle(map, IntVec3.East);
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? TerrainDefOf.Concrete;
            var tool = new Designator_HorizonPainter(map);
            string Try(int zOffset, int stepsIn)
            {
                IntVec3 c = edge + new IntVec3(-(stepsIn - 1), 0, zOffset);
                Clear(map, c);
                map.terrainGrid.SetTerrain(c, floor);
                if (map.fogGrid.IsFogged(c)) FloodFillerFog.FloodUnfog(c, map);
                bool accepted = tool.CanDesignateCell(c).Accepted;
                return $"{accepted}({c.x},{c.z},buildable={!c.InNoBuildEdgeArea(map)})";
            }
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER start edge={Try(-30, 1)} limit={Try(-34, Designator_HorizonPainter.StartReach)} " +
                        $"far={Try(-38, Designator_HorizonPainter.StartReach + 1)}");
        }

        [DebugAction("Endless Horizon", "Painter: edge build check", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void EdgeBuild()
        {
            Map map = Find.CurrentMap;
            IntVec3 c = EdgeMiddle(map, IntVec3.East) + new IntVec3(-3, 0, -44);
            foreach (Thing t in c.GetThingList(map).ToList())
                if (!(t is Pawn)) t.Destroy(DestroyMode.Vanish);
            if (map.fogGrid.IsFogged(c)) FloodFillerFog.FloodUnfog(c, map);
            TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("PavedTile") ?? TerrainDefOf.Concrete;
            string Ask(BuildableDef def)
            {
                AcceptanceReport r = new Designator_Build(def).CanDesignateCell(c);
                return r.Accepted ? "True" : "False:" + (r.Reason ?? "").Replace(' ', '_');
            }
            bool was = EndlessHorizonMod.Settings.horizonPainter;
            string floorOn, wallOn, floorOff;
            try
            {
                EndlessHorizonMod.Settings.horizonPainter = true;
                floorOn = Ask(floor);
                wallOn = Ask(ThingDefOf.Wall);
                EndlessHorizonMod.Settings.horizonPainter = false;
                floorOff = Ask(floor);
            }
            finally
            {
                EndlessHorizonMod.Settings.horizonPainter = was;
            }
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER edgebuild cell={c.x},{c.z} band={c.InNoBuildEdgeArea(map)} terrain={c.GetTerrain(map).defName} " +
                        $"floorOn={floorOn} wallOn={wallOn} floorOff={floorOff}");
        }

        [DebugAction("Endless Horizon", "Painter: usable here", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void UsableHere()
        {
            bool usable = HorizonPainter.Usable(Find.CurrentMap, out string reason);
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER usable={usable} reason={reason ?? "-"}");
        }

        [DebugAction("Endless Horizon", "Painter: report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            Map map = Find.CurrentMap;
            HorizonState s = HorizonRegistry.Peek(map);
            RoadExtension roads = s?.Field?.Roads;
            int floor = 0, bridge = 0, other = 0, rock = 0, walled = 0, roof = 0, plants = 0, cells = 0, fogged = 0;
            var others = new Dictionary<string, int>();
            var rockCells = new List<string>();
            foreach (PlayerRoad road in HorizonPainter.All(map))
            {
                TerrainDef want = road.Floor;
                foreach (IntVec3 c in road.Cells().Keys)
                {
                    if (!HorizonSpace.IsOutside(map, c)) continue;
                    cells++;
                    TerrainDef top = HorizonWorld.TerrainAt(map, c);
                    if (top == want) floor++;
                    else if (top != null && top.bridge) bridge++;
                    else
                    {
                        other++;
                        string name = top?.defName ?? "null";
                        others[name] = others.TryGetValue(name, out int n) ? n + 1 : 1;
                    }
                    if (HorizonWorld.RockAt(map, c) != null)
                    {
                        if (GenAdj.AdjacentCellsAndInside.Any(d => HorizonSpace.IsPlayable(map, c + d) && map.fogGrid.IsFogged(c + d))) walled++;
                        else if (rock++ < 6)
                            rockCells.Add($"{c.x},{c.z}:{HorizonWorld.RockAt(map, c).defName}:d{road.Cells()[c]:0.0}:top={HorizonWorld.TerrainAt(map, c)?.defName}");
                    }
                    if (HorizonWorld.RoofAt(map, c) != null) roof++;
                    if (HorizonWorld.PlantAt(map, c) != null) plants++;
                    if (HorizonWorld.FoggedAt(map, c)) fogged++;
                }
            }
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER report on={EndlessHorizonMod.Settings.horizonPainter} saved={HorizonPainter.Count(map)} " +
                        $"built={roads?.Player.Count ?? -1} builtCells={roads?.PlayerCells ?? -1} builtBridge={roads?.PlayerBridgeCells ?? -1} " +
                        $"skipped={roads?.PlayerSkipped ?? -1} cells={cells} floor={floor} bridge={bridge} other={other} rock={rock} walled={walled} roof={roof} plants={plants} fogged={fogged} " +
                        $"otherKinds=[{string.Join(",", others.Select(o => o.Key + ":" + o.Value))}] rockAt=[{string.Join(" ", rockCells)}] value={PlayerRoad.Write(HorizonPainter.All(map))}");
        }

        [DebugAction("Endless Horizon", "Painter: open the tool with a road started", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void OpenPending()
        {
            Map map = Find.CurrentMap;
            IntVec3 edge = EdgeMiddle(map, IntVec3.East);
            int w = edge.x + 1, mid = edge.z;
            Designator_HorizonPainter.Open(map);
            Designator_HorizonPainter tool = Designator_HorizonPainter.Current;
            if (tool == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_PAINTER tool none");
                return;
            }
            tool.DesignateSingleCell(new IntVec3(w - Designator_HorizonPainter.StartReach, 0, mid));
            foreach (IntVec3 p in new[] { new IntVec3(w + 5, 0, mid - 2), new IntVec3(w + 12, 0, mid - 14) })
                if (tool.CanDesignateCell(p).Accepted) tool.DesignateSingleCell(p);
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER tool open points={tool.PointCount} window={Find.WindowStack.IsOpen<HorizonPainterWindow>()}");
        }

        [DebugAction("Endless Horizon", "Painter: close the tool", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Close()
        {
            Find.DesignatorManager.Deselect();
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER tool closed window={Find.WindowStack.IsOpen<HorizonPainterWindow>()}");
        }

        [DebugAction("Endless Horizon", "Painter: off for this session (rebuild)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Off()
        {
            EndlessHorizonMod.Settings.horizonPainter = false;
            HorizonRegistry.Peek(Find.CurrentMap)?.RequestPainterRebuild("probe: painter off");
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER off");
        }

        [DebugAction("Endless Horizon", "Painter: remove all", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void RemoveAll()
        {
            HorizonPainter.Clear(Find.CurrentMap);
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER removed saved={HorizonPainter.Count(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "Painter: undo", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Undo()
        {
            bool done = HorizonPainter.Undo(Find.CurrentMap);
            Log.Message($"{HorizonLog.Prefix}EH_PAINTER undo={done} saved={HorizonPainter.Count(Find.CurrentMap)}");
        }
    }
}
#endif
