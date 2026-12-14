using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace EndlessHorizon
{
    [HarmonyPatch(typeof(MapEdgeClipDrawer), nameof(MapEdgeClipDrawer.DrawClippers))]
    internal static class Patch_DrawClippers
    {
        public static bool Prefix(Map map)
        {
            if (!HorizonRegistry.IsActive(map))
            {
                HorizonFog.UnbindGlobals(true);
                return true;
            }
            if (ExtensionMaps.ExternalOwner(map) != null) return false;
            try
            {
                DrawCost.Begin();
                HorizonState state = HorizonRegistry.Get(map);
                HorizonProbe.OnFrame(map, state);
                DrawCost.Lap(DrawCost.Get);
                if (HorizonDebug.HideRing)
                {
                    HorizonFog.UnbindGlobals(true);
                    PerfMeter.Frame(0);
                    return true;
                }
                PerfMeter.Watch.Restart();
                bool drawn = state.Draw(Find.CameraDriver.CurrentViewRect);
                PerfMeter.Watch.Stop();
                PerfMeter.Frame(PerfMeter.Watch.Elapsed.TotalMilliseconds);
                if (!drawn)
                {
                    HorizonFog.UnbindGlobals(true);
                    DrawCost.End();
                    return true;
                }
                if (!(EndlessHorizonMod.Settings.fog && !HorizonDebug.HideFog))
                {
                    ShiftedClippers.Draw(map, state.Domain);
                }
                DrawCost.End();
                return false;
            }
            catch (Exception ex)
            {
                Fail(map, ex);
                return true;
            }
        }

        private static void Fail(Map map, Exception ex)
        {
            HorizonActivity.Failed(map, ex.GetType().Name);
            Log.Error(EndlessHorizonMod.LogPrefix + $"Drawing failed on map {map.uniqueID}; its ring is off for this session.\n" + ex);
        }

        internal static bool DrawExternallyLevel(Map map, CellRect view, int level, int shiftZ)
        {
            if (!HorizonActivity.Shows(map) || level < 0 || level > Levels.Count(map)) return false;
            try
            {
                DrawCost.Begin();
                HorizonState state = HorizonRegistry.Get(map);
                HorizonProbe.OnFrame(map, state);
                DrawCost.Lap(DrawCost.Get);
                state.EnsureBuilt();
                if (state.Draw(view, level, shiftZ) && state.Domain != null) MapCover.Ask(map, state.Domain, shiftZ);
                DrawCost.End();
                return true;
            }
            catch (Exception ex)
            {
                Fail(map, ex);
                return false;
            }
        }

        internal static bool DrawExternally(Map map, CellRect view)
        {
            if (!HorizonActivity.Shows(map)) return false;
            try
            {
                HorizonState state = HorizonRegistry.Get(map);
                HorizonProbe.OnFrame(map, state);
                state.EnsureBuilt();
                state.Draw(view);
                return true;
            }
            catch (Exception ex)
            {
                Fail(map, ex);
                return false;
            }
        }
    }
}
