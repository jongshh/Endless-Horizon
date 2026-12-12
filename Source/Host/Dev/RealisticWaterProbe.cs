#if EH_DEV
using System.Collections.Generic;
using System.Text;
using LudeonTK;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    internal static class RealisticWaterProbe
    {
        [DebugAction("Endless Horizon", "RW: report (RW-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            Log.Message($"{HorizonLog.Prefix}EH_RW report {Compat_RealisticWater.Report(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "RW: as a map without water on/off (RW-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Dry()
        {
            Log.Message($"{HorizonLog.Prefix}EH_RW {Compat_RealisticWater.SimulateDry(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "RW: EH binding on/off (RW-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Toggle()
        {
            Compat_RealisticWater.Off = !Compat_RealisticWater.Off;
            Log.Message($"{HorizonLog.Prefix}EH_RW off={Compat_RealisticWater.Off}");
        }

        [DebugAction("Endless Horizon", "RW: white water at the map edge (streaks)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void EdgeWhiteWater()
        {
            Map map = Find.CurrentMap;
            object comp = Compat_RealisticWater.CompOf(map);
            Texture2D Tex(string name) => comp == null ? null : HarmonyLib.AccessTools.Field(comp.GetType(), name)?.GetValue(comp) as Texture2D;
            Texture2D flow = Tex("flow"), field = Tex("field");
            if (flow == null || field == null || !flow.isReadable || !field.isReadable)
            {
                Log.Message($"{HorizonLog.Prefix}EH_RWFLOW none (flow {(flow == null ? "missing" : flow.isReadable ? "ok" : "not readable")}, field {(field == null ? "missing" : field.isReadable ? "ok" : "not readable")})");
                return;
            }
            int w = flow.width, h = flow.height;
            var line = new StringBuilder($"{HorizonLog.Prefix}EH_RWFLOW tex={w}x{h}");
            void Side(string name, List<IntVec3> cells)
            {
                var water = new bool[cells.Count];
                for (int k = 0; k < cells.Count; k++) water[k] = map.terrainGrid.TerrainAt(cells[k])?.IsWater == true;
                var at = new List<string>();
                for (int k = 0; k < cells.Count; k++)
                {
                    bool near = false;
                    for (int j = Mathf.Max(0, k - 2); j <= Mathf.Min(cells.Count - 1, k + 2); j++) near |= water[j];
                    if (!near) continue;
                    IntVec3 c = cells[k];
                    Color f = field.GetPixel(c.x, c.z), v = flow.GetPixel(c.x, c.z);
                    float sd = f.r * 16f - 4f;
                    at.Add($"{(name == "East" || name == "West" ? c.z : c.x)}{(water[k] ? "w" : "l")} sd={sd:0.0} riv={f.g:0.00} spd={v.b:0.00} white={v.a:0.00}");
                }
                line.Append($" | {name}: " + (at.Count == 0 ? "no water" : string.Join("; ", at)));
            }
            var east = new List<IntVec3>(); var west = new List<IntVec3>(); var north = new List<IntVec3>(); var south = new List<IntVec3>();
            for (int z = 0; z < h; z++) { west.Add(new IntVec3(0, 0, z)); east.Add(new IntVec3(w - 1, 0, z)); }
            for (int x = 0; x < w; x++) { south.Add(new IntVec3(x, 0, 0)); north.Add(new IntVec3(x, 0, h - 1)); }
            Side("East", east); Side("West", west); Side("North", north); Side("South", south);
            Log.Message(line.ToString());
        }

        [DebugAction("Endless Horizon", "RW: bank outside report (LR-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void BankReport()
        {
            Log.Message($"{HorizonLog.Prefix}EH_RWBANK report {RealisticWaterBank.Summary(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "RW: bank outside on/off (LR-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void BankToggle()
        {
            RealisticWaterBank.Hidden = !RealisticWaterBank.Hidden;
            Log.Message($"{HorizonLog.Prefix}EH_RWBANK hidden={RealisticWaterBank.Hidden}");
        }

        [DebugAction("Endless Horizon", "RW: river data outside on/off (RW-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void RiverToggle()
        {
            RealisticWaterRiver.Hidden = !RealisticWaterRiver.Hidden;
            Log.Message($"{HorizonLog.Prefix}EH_RWRIVER hidden={RealisticWaterRiver.Hidden}");
        }

        [DebugAction("Endless Horizon", "RW: river data outside report (RW-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void RiverReport()
        {
            Log.Message($"{HorizonLog.Prefix}EH_RWRIVER report {RealisticWaterRiver.Summary(Find.CurrentMap)}");
        }

        [DebugAction("Endless Horizon", "RW: sheets outside report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SheetsReport()
        {
            Map map = Find.CurrentMap;
            object comp = Compat_RealisticWater.CompOf(map);
            string Has(string name)
            {
                object v = comp == null ? null : HarmonyLib.AccessTools.Property(comp.GetType(), name)?.GetValue(comp);
                return v?.ToString() ?? "?";
            }
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS report {RealisticWaterSheets.Summary(map)} | rw anyMarsh={Has("AnyMarsh")} "
                + $"anyRiver={Has("AnyRiver")} anyStill={Has("AnyStill")} anyHotSpring={Has("AnyHotSpring")}");
        }

        [DebugAction("Endless Horizon", "RW: ground blends outside on/off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void GroundToggle()
        {
            RealisticWaterSheets.HiddenGround = !RealisticWaterSheets.HiddenGround;
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS groundHidden={RealisticWaterSheets.HiddenGround}");
        }

        [DebugAction("Endless Horizon", "RW: marsh mist outside on/off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void MistToggle()
        {
            RealisticWaterSheets.HiddenMist = !RealisticWaterSheets.HiddenMist;
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS mistHidden={RealisticWaterSheets.HiddenMist}");
        }

        [DebugAction("Endless Horizon", "RW: fireflies outside on/off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void FliesToggle()
        {
            RealisticWaterSheets.HiddenFlies = !RealisticWaterSheets.HiddenFlies;
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS fliesHidden={RealisticWaterSheets.HiddenFlies}");
        }

        [DebugAction("Endless Horizon", "RW: hot springs outside on/off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void HotToggle()
        {
            RealisticWaterSheets.HiddenHot = !RealisticWaterSheets.HiddenHot;
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS hotHidden={RealisticWaterSheets.HiddenHot}");
        }

        [DebugAction("Endless Horizon", "RW: force mist and fireflies outside on/off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ForceLevels()
        {
            RealisticWaterSheets.ForceLevels = !RealisticWaterSheets.ForceLevels;
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS force={RealisticWaterSheets.ForceLevels}");
        }

        [DebugAction("Endless Horizon", "RW: rebuild bank and sheets outside", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Rebuild()
        {
            Map map = Find.CurrentMap;
            EndlessHorizon.Api.HorizonInfo.RequestRefresh(map, RealisticWaterBank.Owner, EndlessHorizon.Api.HorizonSpace.Bounds(map));
            Log.Message($"{HorizonLog.Prefix}EH_RWSHEETS rebuild requested map={map.uniqueID}");
        }
    }
}
#endif
