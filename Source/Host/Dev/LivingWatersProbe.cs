#if EH_DEV
using System;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class LivingWatersProbe
    {
        private const string SunTag = "EH_LWSUN ";

        [DebugAction("Endless Horizon", "LW: check kept fields on/off (PF-11)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Verify()
        {
            Compat_LivingWaters.DevVerify = !Compat_LivingWaters.DevVerify;
            Log.Message($"{HorizonLog.Prefix}EH_LWREUSE verify={Compat_LivingWaters.DevVerify}");
        }

        [DebugAction("Endless Horizon", "LW: outside sun disc report (LW-SUN)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SunReport()
        {
            Map map = Find.CurrentMap;
            try
            {
                foreach (string line in Compat_LivingWaters.DevSunReport(map)) Log.Message(HorizonLog.Prefix + line);
                Type layerType = Compat_LivingWaters.DevLayerType;
                if (layerType == null) return;
                object regens = layerType.GetField("Regens")?.GetValue(null), skips = layerType.GetField("RegenSkips")?.GetValue(null),
                    regenMs = layerType.GetField("RegenMs")?.GetValue(null);
                if (regens is int made && skips is int kept && regenMs is double ms)
                    Log.Message($"{HorizonLog.Prefix}{SunTag}Living Waters' builds since its last bench: {made} made, {kept} kept, {ms:F1} ms, {(made + kept > 0 ? ms / (made + kept) : 0):F3} ms a call (map sections and EH's strips)");
                int lakes = 0;
                for (int z = 0; z < map.Size.z; z += Section.Size)
                    for (int x = 0; x < map.Size.x; x += Section.Size)
                    {
                        string disc = Compat_LivingWaters.DevDisc(map.mapDrawer.SectionAt(new IntVec3(x, 0, z))?.GetLayer(layerType));
                        if (disc == null) continue;
                        lakes++;
                        Log.Message(HorizonLog.Prefix + SunTag + "map " + disc);
                    }
                Log.Message($"{HorizonLog.Prefix}{SunTag}map sections with a disc: {lakes}");
            }
            catch (Exception ex) { Log.Error(HorizonLog.Prefix + SunTag + "report failed. " + ex); }
        }

        [DebugAction("Endless Horizon", "LW: +1 hour, sun moves (LW-SUN)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void SunHour()
        {
            Map map = Find.CurrentMap;
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + GenDate.TicksPerHour);
            Compat_LivingWaters.DevSunLook(map);
            Log.Message($"{HorizonLog.Prefix}{SunTag}+1 hour: hour {GenLocalDate.HourFloat(map):F1}");
        }
    }
}
#endif
