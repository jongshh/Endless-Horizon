#if EH_DEV
using System;
using System.Linq;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class BetterMountainsProbe
    {
        [DebugAction("Endless Horizon", "BM: refresh as its settings do (BM-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Refresh()
        {
            var refresh = AccessTools.Method(AccessTools.TypeByName("BetterMountains.LiveMapRefresh"), "RefreshAll");
            if (refresh == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_BM no Better Mountains");
                return;
            }
            refresh.Invoke(null, null);
            HorizonRegistry.InvalidateAll();
            Log.Message($"{HorizonLog.Prefix}EH_BM refreshed {Graphics()}");
        }

        [DebugAction("Endless Horizon", "BM: report (BM-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            Map map = Find.CurrentMap;
            HorizonState s = HorizonRegistry.Peek(map);
            var mountains = s?.Mountains;
            Log.Message($"{HorizonLog.Prefix}EH_BM report rockCells={mountains?.RockCells ?? -1} rockNoDef={mountains?.RockCellsWithoutDef ?? -1} "
                + $"rockPrint={RockPrint.Printed}/{RockPrint.Fallbacks} spot={Spot(map)} {Graphics()}");
        }

        private static string Spot(Map map)
        {
            IntVec3 best = IntVec3.Invalid;
            int bestScore = -1, fogged = 0, open = 0;
            var boundary = EndlessHorizon.Api.HorizonSpace.BoundaryCells(map);
            for (int i = 0; i < boundary.Count; i += 4)
            {
                IntVec3 b = boundary[i];
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    if (!EndlessHorizon.Api.HorizonSpace.IsOutside(map, b + dir)) continue;
                    int f = 0, o = 0;
                    for (int k = 1; k <= 24; k++)
                    {
                        IntVec3 c = b + dir * k;
                        if (EndlessHorizon.Api.HorizonWorld.RockAt(map, c) == null) continue;
                        if (EndlessHorizon.Api.HorizonWorld.FoggedAt(map, c)) f++; else o++;
                    }
                    int score = Math.Min(f, 12) + Math.Min(o, 4) * 3;
                    if (score > bestScore) { bestScore = score; best = b; fogged = f; open = o; }
                }
            }
            return best.IsValid ? $"{best.x},{best.z},{fogged},{open}" : "none";
        }

        private static string Graphics()
        {
            Map map = Find.CurrentMap;
            return "graphics=" + string.Join(",", Find.World.NaturalRockTypesIn(map.Tile).Select(d =>
                $"{d.defName}:{d.graphic?.GetType().Name ?? "null"}/{d.graphicData?.Graphic?.GetType().Name ?? "null"}"));
        }
    }
}
#endif
